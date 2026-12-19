using System.Text.Json;
using System.Text.RegularExpressions;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Android.Views.InputMethods;

namespace MGRSGDF;

/// <summary>
/// Manages target game discovery, app freeze filtering, hard-protection rules,
/// accessibility state snapshots, package freezing, and clean restoration.
/// </summary>
public sealed partial class FreezeManager
{
    public const string PlayStorePackage = "com.android.vending";
    public const string PlayServicesPackage = "com.google.android.gms";
    private const string StateFileName = "state.json";

    private readonly Context _context;
    private readonly PackageManager _packageManager;
    private readonly IShellRunner _shellRunner;
    private readonly AppSettings _settings;
    private readonly string _stateFilePath;

    public FreezeManager(Context context, IShellRunner shellRunner, AppSettings settings)
    {
        _context = context.ApplicationContext ?? context;
        _packageManager = _context.PackageManager
            ?? throw new InvalidOperationException("Android PackageManager is unavailable.");
        _shellRunner = shellRunner;
        _settings = settings;

        string appDataDirectory = _context.FilesDir?.AbsolutePath
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _stateFilePath = Path.Combine(appDataDirectory, StateFileName);
    }

    public string StateFilePath => _stateFilePath;

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z0-9_]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageNameRegex();

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z0-9_]+)+/[a-zA-Z0-9_.$]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AccessibilityComponentRegex();

    public static bool IsValidPackageName(string? packageName)
        => !string.IsNullOrWhiteSpace(packageName) && PackageNameRegex().IsMatch(packageName);

    public static bool IsValidAccessibilityComponent(string? component)
        => !string.IsNullOrWhiteSpace(component) && AccessibilityComponentRegex().IsMatch(component);

    public HashSet<string> GetProtectedPackages()
    {
        var protectedPackages = new HashSet<string>(StringComparer.Ordinal)
        {
            PlayStorePackage,
            PlayServicesPackage,
            ShizukuShellRunner.ShizukuManagerPackage
        };

        if (!string.IsNullOrWhiteSpace(_context.PackageName))
            protectedPackages.Add(_context.PackageName);

        // Protect all user-selected target games and custom whitelisted packages.
        if (!string.IsNullOrWhiteSpace(_settings.PrimaryTargetGame))
            protectedPackages.Add(_settings.PrimaryTargetGame);

        foreach (string targetGame in _settings.GetTargetGames())
            protectedPackages.Add(targetGame);

        foreach (string whitelisted in _settings.GetWhitelistedPackages())
            protectedPackages.Add(whitelisted);

        // Protect all currently enabled keyboards/IMEs and the default IME.
        if (_context.GetSystemService(Context.InputMethodService) is InputMethodManager imm &&
            imm.EnabledInputMethodList != null)
        {
            foreach (InputMethodInfo inputMethod in imm.EnabledInputMethodList)
            {
                if (!string.IsNullOrWhiteSpace(inputMethod.PackageName))
                    protectedPackages.Add(inputMethod.PackageName);
            }
        }

        string? defaultIme = Settings.Secure.GetString(_context.ContentResolver, Settings.Secure.DefaultInputMethod);
        if (!string.IsNullOrWhiteSpace(defaultIme))
        {
            int slashIndex = defaultIme.IndexOf('/');
            string imePackage = slashIndex > 0 ? defaultIme[..slashIndex] : defaultIme;
            if (!string.IsNullOrWhiteSpace(imePackage))
                protectedPackages.Add(imePackage);
        }

        // Protect current default home launcher.
        string? defaultHomePackage = PackageManagerHelper.ResolveDefaultHomePackage(_context);
        if (!string.IsNullOrWhiteSpace(defaultHomePackage) &&
            !string.Equals(defaultHomePackage, "android", StringComparison.Ordinal))
        {
            protectedPackages.Add(defaultHomePackage);
        }

        return protectedPackages;
    }

    public IReadOnlyList<LaunchableAppInfo> GetLaunchableTargetCandidates()
    {
        IList<ApplicationInfo> installedApps = PackageManagerHelper.GetInstalledApplicationsWithMetaData(_packageManager);
        var candidates = new List<LaunchableAppInfo>();

        foreach (ApplicationInfo app in installedApps)
        {
            string? packageName = app.PackageName;
            if (string.IsNullOrWhiteSpace(packageName) ||
                string.Equals(packageName, _context.PackageName, StringComparison.Ordinal))
                continue;

            if (!app.Enabled || _packageManager.GetLaunchIntentForPackage(packageName) == null)
                continue;

            bool isSystem = (app.Flags & ApplicationInfoFlags.System) != 0;
            bool isGame = IsApplicationGame(app);

            string displayName = app.LoadLabel(_packageManager);
            if (string.IsNullOrWhiteSpace(displayName))
                displayName = packageName;

            candidates.Add(new LaunchableAppInfo(packageName, displayName, isGame, isSystem));
        }

        candidates.Sort((left, right) =>
        {
            int gameCmp = right.IsGame.CompareTo(left.IsGame);
            if (gameCmp != 0) return gameCmp;

            int sysCmp = left.IsSystemApp.CompareTo(right.IsSystemApp);
            if (sysCmp != 0) return sysCmp;

            int nameCmp = string.Compare(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase);
            return nameCmp != 0 ? nameCmp : string.Compare(left.PackageName, right.PackageName, StringComparison.Ordinal);
        });

        return candidates;
    }

    public string GetAppDisplayName(string packageName)
    {
        try
        {
            ApplicationInfo? info = PackageManagerHelper.GetApplicationInfo(_packageManager, packageName);
            if (info != null)
            {
                string label = info.LoadLabel(_packageManager);
                if (!string.IsNullOrWhiteSpace(label))
                    return label;
            }
        }
        catch (PackageManager.NameNotFoundException)
        {
        }

        return packageName;
    }

    public IReadOnlyList<FreezableAppInfo> GetFreezableApps(
        bool includeUpdatedSystemApps = false,
        IReadOnlySet<string>? explicitlySelectedPackages = null)
    {
        IList<ApplicationInfo> installedApps = PackageManagerHelper.GetInstalledApplicationsWithMetaData(_packageManager);
        HashSet<string> protectedPackages = GetProtectedPackages();
        FreezeSessionState? activeSession = LoadState();
        var activeFrozenSet = activeSession != null
            ? new HashSet<string>(activeSession.FrozenPackages, StringComparer.Ordinal)
            : null;

        var results = new List<FreezableAppInfo>();
        foreach (ApplicationInfo app in installedApps)
        {
            string? packageName = app.PackageName;
            if (string.IsNullOrWhiteSpace(packageName) || protectedPackages.Contains(packageName))
                continue;

            bool isSystem = (app.Flags & ApplicationInfoFlags.System) != 0;
            bool isUpdatedSystem = (app.Flags & ApplicationInfoFlags.UpdatedSystemApp) != 0;
            if (isSystem && !(includeUpdatedSystemApps && isUpdatedSystem))
                continue;

            bool hasLaunchIntent = _packageManager.GetLaunchIntentForPackage(packageName) != null;
            bool isExplicitlySelected = explicitlySelectedPackages?.Contains(packageName) == true;
            bool isAlreadyFrozenInSession = activeFrozenSet?.Contains(packageName) == true;

            if (!hasLaunchIntent && !isExplicitlySelected && !isAlreadyFrozenInSession)
                continue;

            string displayName = app.LoadLabel(_packageManager);
            if (string.IsNullOrWhiteSpace(displayName))
                displayName = packageName;

            results.Add(new FreezableAppInfo(
                packageName,
                displayName,
                isUpdatedSystem,
                hasLaunchIntent,
                app.Enabled));
        }

        results.Sort((left, right) =>
        {
            int labelCompare = string.Compare(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase);
            return labelCompare != 0
                ? labelCompare
                : string.Compare(left.PackageName, right.PackageName, StringComparison.Ordinal);
        });

        return results;
    }

    public IReadOnlyList<DrawerAppInfo> GetAllDrawerApps(IReadOnlySet<string>? tempUnfrozenPackages = null)
    {
        var launcherIntent = new Intent(Intent.ActionMain);
        launcherIntent.AddCategory(Intent.CategoryLauncher);

        IList<ResolveInfo> resolved = OperatingSystem.IsAndroidVersionAtLeast(33)
            ? _packageManager.QueryIntentActivities(
                launcherIntent,
                PackageManager.ResolveInfoFlags.Of((long)(PackageInfoFlags.MatchDisabledComponents | PackageInfoFlags.MatchAll)))
            : QueryLauncherActivitiesLegacy(launcherIntent);

        HashSet<string> protectedSet = GetProtectedPackages();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<DrawerAppInfo>();

        foreach (ResolveInfo info in resolved)
        {
            string? pkg = info.ActivityInfo?.PackageName;
            if (string.IsNullOrWhiteSpace(pkg) ||
                string.Equals(pkg, _context.PackageName, StringComparison.Ordinal) ||
                !seen.Add(pkg))
            {
                continue;
            }

            ApplicationInfo? appInfo = info.ActivityInfo?.ApplicationInfo ?? PackageManagerHelper.GetApplicationInfo(_packageManager, pkg);
            if (appInfo == null)
                continue;

            string label = info.LoadLabel(_packageManager);
            if (string.IsNullOrWhiteSpace(label))
                label = appInfo.LoadLabel(_packageManager);
            if (string.IsNullOrWhiteSpace(label))
                label = pkg;

            bool isGame = IsApplicationGame(appInfo);
            bool isEnabled = appInfo.Enabled;
            bool isTemp = tempUnfrozenPackages?.Contains(pkg) == true;
            bool isProtected = protectedSet.Contains(pkg);

            results.Add(new DrawerAppInfo(pkg, label, isGame, isEnabled, isTemp, isProtected));
        }

        results.Sort((left, right) =>
        {
            int nameCmp = string.Compare(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase);
            return nameCmp != 0 ? nameCmp : string.Compare(left.PackageName, right.PackageName, StringComparison.Ordinal);
        });

        return results;
    }

    public async Task<ShellResult> EnablePackageForTempUseAsync(string packageName)
    {
        if (!IsValidPackageName(packageName))
            return new ShellResult(-1, string.Empty, string.Empty, "Invalid package identifier.");

        if (!await _shellRunner.IsAvailableAsync().ConfigureAwait(false))
            return new ShellResult(-1, string.Empty, string.Empty, "Privileged shell engine is offline. Start Engine first.");

        ShellResult res = await _shellRunner.RunCommandAsync($"pm enable {packageName}").ConfigureAwait(false);
        if (res.IsSuccess)
        {
            HashSet<string> protectedSet = GetProtectedPackages();
            if (!protectedSet.Contains(packageName))
            {
                _settings.AddTemporarilyUnfrozenPackage(packageName);
            }
            MgrsgdfEventLog.Log("Launcher", $"Temporarily woke {packageName}", toastIfEnabled: true);
        }
        else
        {
            MgrsgdfEventLog.Log("Launcher", $"Failed to wake {packageName}: {res.GetDiagnosticSummary()}", EventLogLevel.Error);
        }

        return res;
    }

    public async Task<ShellResult> FreezeSinglePackageAsync(string packageName)
    {
        if (!IsValidPackageName(packageName))
            return new ShellResult(-1, string.Empty, string.Empty, "Invalid package identifier.");

        if (GetProtectedPackages().Contains(packageName))
            return new ShellResult(-1, string.Empty, string.Empty, "This package is protected and cannot be frozen.");

        if (!await _shellRunner.IsAvailableAsync().ConfigureAwait(false))
            return new ShellResult(-1, string.Empty, string.Empty, "Privileged shell engine is offline.");

        if (_settings.ForceStopBeforeDisable)
        {
            _ = await _shellRunner.RunCommandAsync($"am force-stop {packageName}").ConfigureAwait(false);
        }

        ShellResult res = await _shellRunner.RunCommandAsync($"pm disable-user --user 0 {packageName}").ConfigureAwait(false);
        if (res.IsSuccess)
        {
            FreezeSessionState state = LoadState() ?? new FreezeSessionState();
            state.FrozenPackages = MergeUniqueStrings(state.FrozenPackages, new[] { packageName });
            SaveStateAtomic(state);
            _settings.RemoveTemporarilyUnfrozenPackage(packageName);
            MgrsgdfEventLog.Log("Freeze", $"Froze {packageName}", toastIfEnabled: true);
        }
        else
        {
            MgrsgdfEventLog.Log("Freeze", $"Failed to freeze {packageName}: {res.GetDiagnosticSummary()}", EventLogLevel.Warn);
        }

        return res;
    }

    public async Task<int> RefreezeTempPackagesAsync(IEnumerable<string> packages)
    {
        HashSet<string> protectedSet = GetProtectedPackages();
        var targets = packages
            .Where(p => !string.IsNullOrWhiteSpace(p) && IsValidPackageName(p) && !protectedSet.Contains(p))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (targets.Count == 0 || !await _shellRunner.IsAvailableAsync().ConfigureAwait(false))
            return 0;

        int refrozen = 0;
        var newlyFrozen = new List<string>();
        foreach (string pkg in targets)
        {
            if (_settings.ForceStopBeforeDisable)
            {
                _ = await _shellRunner.RunCommandAsync($"am force-stop {pkg}").ConfigureAwait(false);
            }

            ShellResult res = await _shellRunner.RunCommandAsync($"pm disable-user --user 0 {pkg}").ConfigureAwait(false);
            if (res.IsSuccess)
            {
                refrozen++;
                newlyFrozen.Add(pkg);
                _settings.RemoveTemporarilyUnfrozenPackage(pkg);
            }
        }

        if (newlyFrozen.Count > 0)
        {
            FreezeSessionState state = LoadState() ?? new FreezeSessionState();
            state.FrozenPackages = MergeUniqueStrings(state.FrozenPackages, newlyFrozen);
            SaveStateAtomic(state);
            MgrsgdfEventLog.Log("Launcher", $"Auto-froze {refrozen} temporary app(s)", toastIfEnabled: true);
        }

        return refrozen;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private IList<ResolveInfo> QueryLauncherActivitiesLegacy(Intent launcherIntent)
    {
#pragma warning disable CS0618
        return _packageManager.QueryIntentActivities(
            launcherIntent,
            PackageInfoFlags.MatchDisabledComponents | PackageInfoFlags.MatchAll);
#pragma warning restore CS0618
    }

    public FreezeSessionState? GetSavedSessionState() => LoadState();

    public async Task<FreezeOperationResult> FreezeSelectedAppsAsync(
        IEnumerable<string> targetPackages,
        CancellationToken cancellationToken = default)
    {
        HashSet<string> protectedPackages = GetProtectedPackages();
        var skippedProtected = new List<string>();
        var sanitizedTargets = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var failures = new List<PackageCommandFailure>();

        foreach (string rawPackage in targetPackages)
        {
            string packageName = rawPackage.Trim();
            if (string.IsNullOrEmpty(packageName) || !seen.Add(packageName))
                continue;

            if (protectedPackages.Contains(packageName))
            {
                skippedProtected.Add(packageName);
                continue;
            }

            if (!IsValidPackageName(packageName))
            {
                failures.Add(new PackageCommandFailure(packageName, "Invalid Android package identifier."));
                continue;
            }

            sanitizedTargets.Add(packageName);
        }

        if (sanitizedTargets.Count == 0)
        {
            string msg = failures.Count > 0 ? "No valid freezable packages selected." : "No freezable apps selected.";
            return new FreezeOperationResult(false, Array.Empty<string>(), skippedProtected, failures, msg);
        }

        if (!await _shellRunner.IsAvailableAsync().ConfigureAwait(false))
        {
            return new FreezeOperationResult(
                false,
                Array.Empty<string>(),
                skippedProtected,
                failures,
                "Privileged shell engine is not running. Pair Wireless Debugging and tap Start Engine.");
        }

        string currentAccessibilityRaw = Settings.Secure.GetString(
            _context.ContentResolver,
            Settings.Secure.EnabledAccessibilityServices) ?? string.Empty;

        FreezeSessionState? priorState = LoadState();
        var mergedSavedServices = MergeUniqueStrings(
            priorState?.SavedAccessibilityServices,
            SplitAccessibilityServices(currentAccessibilityRaw));

        var preFreezePackages = MergeUniqueStrings(priorState?.FrozenPackages, sanitizedTargets);

        var sessionState = new FreezeSessionState
        {
            CreatedAtUtc = priorState?.CreatedAtUtc ?? DateTimeOffset.UtcNow,
            RawEnabledAccessibilityServices = !string.IsNullOrWhiteSpace(priorState?.RawEnabledAccessibilityServices)
                ? priorState.RawEnabledAccessibilityServices
                : currentAccessibilityRaw,
            SavedAccessibilityServices = mergedSavedServices,
            FrozenPackages = preFreezePackages
        };
        SaveStateAtomic(sessionState);

        bool forceStop = _settings.ForceStopBeforeDisable;
        var newlyFrozen = new List<string>();
        foreach (string packageName in sanitizedTargets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (forceStop)
            {
                _ = await _shellRunner.RunCommandAsync($"am force-stop {packageName}").ConfigureAwait(false);
            }

            ShellResult result = await _shellRunner
                .RunCommandAsync($"pm disable-user --user 0 {packageName}")
                .ConfigureAwait(false);

            if (result.IsSuccess)
                newlyFrozen.Add(packageName);
            else
                failures.Add(new PackageCommandFailure(packageName, result.GetDiagnosticSummary()));
        }

        var confirmedFrozen = MergeUniqueStrings(priorState?.FrozenPackages, newlyFrozen);
        if (confirmedFrozen.Count == 0 && priorState == null)
        {
            ClearStateFile();
        }
        else
        {
            sessionState.FrozenPackages = confirmedFrozen;
            SaveStateAtomic(sessionState);
        }

        bool succeeded = newlyFrozen.Count > 0 && failures.Count == 0;
        bool hasOemPermDenial = failures.Any(f =>
            f.Error.Contains("Permission denial", StringComparison.OrdinalIgnoreCase) ||
            f.Error.Contains("SecurityException", StringComparison.OrdinalIgnoreCase));

        string summary = failures.Count == 0
            ? $"Froze {newlyFrozen.Count} app(s) and saved accessibility snapshot."
            : $"Froze {newlyFrozen.Count} app(s); {failures.Count} failed." +
              (hasOemPermDenial ? " Xiaomi/MIUI tip: also enable 'USB debugging (Security settings)' in Developer Options." : string.Empty);

        MgrsgdfEventLog.Log("Freeze", summary, succeeded ? EventLogLevel.Info : EventLogLevel.Warn, toastIfEnabled: true);

        return new FreezeOperationResult(
            succeeded,
            newlyFrozen,
            skippedProtected,
            failures,
            summary);
    }

    public async Task<RestoreOperationResult> UnfreezeAndRestoreAsync(CancellationToken cancellationToken = default)
    {
        FreezeSessionState? state = LoadState();
        if (state == null || (state.FrozenPackages.Count == 0 && state.SavedAccessibilityServices.Count == 0))
        {
            ClearStateFile();
            return new RestoreOperationResult(
                true,
                Array.Empty<string>(),
                Array.Empty<PackageCommandFailure>(),
                false,
                0,
                "No frozen session state found; everything is already active.");
        }

        if (!await _shellRunner.IsAvailableAsync().ConfigureAwait(false))
        {
            return new RestoreOperationResult(
                false,
                Array.Empty<string>(),
                Array.Empty<PackageCommandFailure>(),
                false,
                0,
                "Cannot restore: privileged shell engine is offline. Saved state was preserved.");
        }

        var restoredPackages = new List<string>();
        var remainingPackages = new List<string>();
        var failures = new List<PackageCommandFailure>();

        foreach (string packageName in state.FrozenPackages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsValidPackageName(packageName))
            {
                failures.Add(new PackageCommandFailure(packageName, "Skipped invalid package name in state.json."));
                continue;
            }

            ShellResult enableResult = await _shellRunner
                .RunCommandAsync($"pm enable {packageName}")
                .ConfigureAwait(false);

            if (enableResult.IsSuccess)
                restoredPackages.Add(packageName);
            else
            {
                remainingPackages.Add(packageName);
                failures.Add(new PackageCommandFailure(packageName, enableResult.GetDiagnosticSummary()));
            }
        }

        bool accessibilityRestored = false;
        bool accessibilityAttemptFailed = false;
        int restoredAccCount = 0;

        if (_settings.AutoRestoreAccessibility)
        {
            await Task.Delay(800, cancellationToken).ConfigureAwait(false);

            string currentAccessibilityRaw = Settings.Secure.GetString(
                _context.ContentResolver,
                Settings.Secure.EnabledAccessibilityServices) ?? string.Empty;

            List<string> savedServices = state.SavedAccessibilityServices.Count > 0
                ? state.SavedAccessibilityServices
                : SplitAccessibilityServices(state.RawEnabledAccessibilityServices);

            List<string> validMergedServices = MergeUniqueStrings(
                    SplitAccessibilityServices(currentAccessibilityRaw),
                    savedServices)
                .Where(IsValidAccessibilityComponent)
                .ToList();

            restoredAccCount = validMergedServices.Count;
            if (validMergedServices.Count > 0)
            {
                string joinedServices = string.Join(":", validMergedServices);
                string escapedServices = EscapeDoubleQuotedShellValue(joinedServices);

                ShellResult putServicesResult = await _shellRunner
                    .RunCommandAsync($"settings put secure enabled_accessibility_services \"{escapedServices}\"")
                    .ConfigureAwait(false);

                ShellResult enableAccResult = await _shellRunner
                    .RunCommandAsync("settings put secure accessibility_enabled 1")
                    .ConfigureAwait(false);

                if (putServicesResult.IsSuccess && enableAccResult.IsSuccess)
                {
                    accessibilityRestored = true;
                }
                else
                {
                    accessibilityAttemptFailed = true;
                    if (!putServicesResult.IsSuccess)
                    {
                        failures.Add(new PackageCommandFailure(
                            "settings:enabled_accessibility_services",
                            putServicesResult.GetDiagnosticSummary()));
                    }
                    if (!enableAccResult.IsSuccess)
                    {
                        failures.Add(new PackageCommandFailure(
                            "settings:accessibility_enabled",
                            enableAccResult.GetDiagnosticSummary()));
                    }
                }
            }
        }

        bool allSucceeded = remainingPackages.Count == 0 && !accessibilityAttemptFailed;
        if (allSucceeded)
        {
            ClearStateFile();
        }
        else
        {
            state.FrozenPackages = remainingPackages;
            SaveStateAtomic(state);
        }

        string summary = allSucceeded
            ? $"Restored {restoredPackages.Count} app(s)" +
              (_settings.AutoRestoreAccessibility ? $" and {restoredAccCount} accessibility service(s)." : ".")
            : $"Restored {restoredPackages.Count} app(s); {failures.Count} issue(s) remain (state preserved).";

        MgrsgdfEventLog.Log("Freeze", summary, allSucceeded ? EventLogLevel.Info : EventLogLevel.Warn, toastIfEnabled: true);

        return new RestoreOperationResult(
            allSucceeded,
            restoredPackages,
            failures,
            accessibilityRestored,
            restoredAccCount,
            summary);
    }

    private static bool IsApplicationGame(ApplicationInfo app)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && app.Category == ApplicationCategories.Game)
            return true;

        return HasLegacyGameFlag(app);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private static bool HasLegacyGameFlag(ApplicationInfo app)
    {
#pragma warning disable CS0618
        return (app.Flags & ApplicationInfoFlags.IsGame) != 0;
#pragma warning restore CS0618
    }

    private FreezeSessionState? LoadState()
    {
        if (!File.Exists(_stateFilePath))
            return null;

        try
        {
            string json = File.ReadAllText(_stateFilePath);
            if (string.IsNullOrWhiteSpace(json))
                return null;

            return JsonSerializer.Deserialize(json, FreezeJsonContext.Default.FreezeSessionState);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void SaveStateAtomic(FreezeSessionState state)
    {
        string? directory = Path.GetDirectoryName(_stateFilePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tempPath = _stateFilePath + ".tmp";
        string json = JsonSerializer.Serialize(state, FreezeJsonContext.Default.FreezeSessionState);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _stateFilePath, overwrite: true);
    }

    private void ClearStateFile()
    {
        try
        {
            if (File.Exists(_stateFilePath))
                File.Delete(_stateFilePath);

            string tempPath = _stateFilePath + ".tmp";
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
        catch (IOException)
        {
        }
    }

    private static List<string> SplitAccessibilityServices(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new List<string>();

        return raw.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
    }

    private static List<string> MergeUniqueStrings(
        IEnumerable<string>? first,
        IEnumerable<string>? second)
    {
        var merged = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (first != null)
        {
            foreach (string item in first)
            {
                if (!string.IsNullOrWhiteSpace(item) && seen.Add(item))
                    merged.Add(item);
            }
        }

        if (second != null)
        {
            foreach (string item in second)
            {
                if (!string.IsNullOrWhiteSpace(item) && seen.Add(item))
                    merged.Add(item);
            }
        }

        return merged;
    }

    private static string EscapeDoubleQuotedShellValue(string value)
    {
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("$", "\\$", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal);
    }
}
