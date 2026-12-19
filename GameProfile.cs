using System.Text.Json;
using System.Text.Json.Serialization;
using Android.Content;
using Android.Provider;

namespace MGRSGDF;

public sealed class GameProfile
{
    public string PackageName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool EnableFpsOverlay { get; set; } = true;
    public FpsOverlayCorner FpsCorner { get; set; } = FpsOverlayCorner.TopRight;
    public bool FixedPerformanceMode { get; set; } = true;
    public bool ReduceAnimations { get; set; } = true;
    public bool AudioReactiveBoost { get; set; }
    public bool ForceStopBeforeFreeze { get; set; }
    public int ThermalAlertTempC { get; set; } = 42;
    public bool AutoRestoreOnExit { get; set; } = true;
}

public sealed class GameProfileCollection
{
    public List<GameProfile> Profiles { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GameProfileCollection))]
[JsonSerializable(typeof(GameProfile))]
internal sealed partial class GameProfileJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Persists automated per-game tuning profiles as atomic JSON (trimming-safe source gen)
/// and applies/restores UID 2000 performance mode, animation scales, FPS overlay, and thermal thresholds.
/// </summary>
public sealed class GameProfileManager
{
    private const string FileName = "game_profiles.json";
    private readonly Context _context;
    private readonly AppSettings _settings;
    private readonly string _filePath;

    public GameProfileManager(Context context, AppSettings settings)
    {
        _context = context.ApplicationContext ?? context;
        _settings = settings;
        string dir = _context.FilesDir?.AbsolutePath
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _filePath = Path.Combine(dir, FileName);
    }

    public IReadOnlyList<GameProfile> GetAllProfiles()
    {
        return LoadCollection().Profiles
            .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public GameProfile? GetProfile(string? packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return null;

        return LoadCollection().Profiles.FirstOrDefault(p =>
            string.Equals(p.PackageName, packageName, StringComparison.Ordinal));
    }

    public void SaveProfile(GameProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.PackageName))
            return;

        GameProfileCollection col = LoadCollection();
        int index = col.Profiles.FindIndex(p =>
            string.Equals(p.PackageName, profile.PackageName, StringComparison.Ordinal));
        if (index >= 0)
            col.Profiles[index] = profile;
        else
            col.Profiles.Add(profile);

        SaveCollectionAtomic(col);
        MgrsgdfEventLog.Log("Profile", $"Saved profile for {profile.DisplayName} ({profile.PackageName})");
    }

    public void DeleteProfile(string packageName)
    {
        GameProfileCollection col = LoadCollection();
        int removed = col.Profiles.RemoveAll(p =>
            string.Equals(p.PackageName, packageName, StringComparison.Ordinal));
        if (removed > 0)
        {
            SaveCollectionAtomic(col);
            MgrsgdfEventLog.Log("Profile", $"Removed profile for {packageName}");
        }
    }

    public async Task ApplyProfileAsync(GameProfile profile, IShellRunner shellRunner)
    {
        _settings.ThermalAlertTempC = profile.ThermalAlertTempC;
        _settings.ForceStopBeforeDisable = profile.ForceStopBeforeFreeze;
        _settings.AudioReactiveEnabled = profile.AudioReactiveBoost;

        if (profile.EnableFpsOverlay && Settings.CanDrawOverlays(_context))
        {
            _settings.OverlayCorner = profile.FpsCorner;
            FpsOverlayService.StartIfPermitted(_context);
            FpsOverlayService.RefreshAppearance(_context);
        }

        if (await shellRunner.IsAvailableAsync().ConfigureAwait(false))
        {
            if (profile.FixedPerformanceMode)
            {
                ShellResult perfRes = await shellRunner
                    .RunCommandAsync("cmd power set-fixed-performance-mode-enabled true")
                    .ConfigureAwait(false);
                if (!perfRes.IsSuccess)
                {
                    MgrsgdfEventLog.Log(
                        "Profile",
                        $"Fixed-performance mode skipped: {perfRes.GetDiagnosticSummary()}",
                        EventLogLevel.Warn);
                }
            }

            if (profile.ReduceAnimations)
            {
                if (!_settings.HasSavedAnimationScales)
                {
                    string win = Settings.Global.GetString(_context.ContentResolver, Settings.Global.WindowAnimationScale) ?? "1.0";
                    string tr = Settings.Global.GetString(_context.ContentResolver, Settings.Global.TransitionAnimationScale) ?? "1.0";
                    string dur = Settings.Global.GetString(_context.ContentResolver, Settings.Global.AnimatorDurationScale) ?? "1.0";
                    _settings.SaveAnimationScales(win, tr, dur);
                }

                _ = await shellRunner
                    .RunCommandAsync("settings put global window_animation_scale 0.5; settings put global transition_animation_scale 0.5; settings put global animator_duration_scale 0.5")
                    .ConfigureAwait(false);
            }
        }

        MgrsgdfEventLog.Log(
            "Profile",
            $"Applied tuning profile for {profile.DisplayName}",
            toastIfEnabled: true);
    }

    public async Task RestoreTuningAsync(IShellRunner shellRunner)
    {
        if (!await shellRunner.IsAvailableAsync().ConfigureAwait(false))
            return;

        _ = await shellRunner
            .RunCommandAsync("cmd power set-fixed-performance-mode-enabled false")
            .ConfigureAwait(false);

        if (_settings.HasSavedAnimationScales)
        {
            (string win, string tr, string dur) = _settings.GetSavedAnimationScales();
            string safeWin = SanitizeScale(win);
            string safeTr = SanitizeScale(tr);
            string safeDur = SanitizeScale(dur);
            _ = await shellRunner
                .RunCommandAsync($"settings put global window_animation_scale {safeWin}; settings put global transition_animation_scale {safeTr}; settings put global animator_duration_scale {safeDur}")
                .ConfigureAwait(false);
            _settings.ClearSavedAnimationScales();
        }

        MgrsgdfEventLog.Log("Profile", "Restored default power mode and animation scales");
    }

    private static string SanitizeScale(string raw)
    {
        return float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) &&
               v >= 0f && v <= 10f
            ? v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
            : "1.0";
    }

    private GameProfileCollection LoadCollection()
    {
        if (!File.Exists(_filePath))
            return new GameProfileCollection();

        try
        {
            string json = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(json))
                return new GameProfileCollection();

            return JsonSerializer.Deserialize(json, GameProfileJsonContext.Default.GameProfileCollection)
                   ?? new GameProfileCollection();
        }
        catch (Exception)
        {
            return new GameProfileCollection();
        }
    }

    private void SaveCollectionAtomic(GameProfileCollection collection)
    {
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tmp = _filePath + ".tmp";
        string json = JsonSerializer.Serialize(collection, GameProfileJsonContext.Default.GameProfileCollection);
        File.WriteAllText(tmp, json);
        File.Move(tmp, _filePath, overwrite: true);
    }
}
