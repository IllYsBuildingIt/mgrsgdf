using Android.Content;

namespace MGRSGDF;

public enum FpsOverlayCorner
{
    TopLeft = 0,
    TopRight = 1,
    BottomLeft = 2,
    BottomRight = 3,
    TopCenter = 4,
    BottomCenter = 5
}

/// <summary>
/// Persists all MGRSGDF user preferences in ISharedPreferences.
/// </summary>
public sealed class AppSettings
{
    private const string PrefsName = "mgrsgdf_settings";

    private const string KeyPrimaryTargetGame = "primary_target_game";
    private const string KeyTargetGames = "target_games";
    private const string KeyWhitelistedPackages = "whitelisted_packages";
    private const string KeySelectedFreezePackages = "selected_freeze_packages";

    private const string KeyIncludeUpdatedSystemApps = "include_updated_system_apps";
    private const string KeyAutoRestoreAccessibility = "auto_restore_accessibility";
    private const string KeyForceStopBeforeDisable = "force_stop_before_disable";

    private const string KeySwitchToMinimalHomeOnBoost = "switch_to_minimal_home_on_boost";
    private const string KeyLaunchTargetGameOnBoost = "launch_target_game_on_boost";

    private const string KeyFpsOverlayEnabled = "fps_overlay_enabled";
    private const string KeyFpsOverlayCorner = "fps_overlay_corner";
    private const string KeyFpsOverlayLocked = "fps_overlay_locked";
    private const string KeyFpsOverlayTextSizeSp = "fps_overlay_text_size_sp";
    private const string KeyFpsOverlayOpacityPercent = "fps_overlay_opacity_percent";
    private const string KeyAutoStartFpsOverlay = "auto_start_fps_overlay";
    private const string KeyAutoResumeFpsOnBoot = "auto_resume_fps_on_boot";
    private const string KeyKeepFpsAcrossGamingExit = "keep_fps_across_gaming_exit";
    private const string KeyFpsOverlayPosX = "fps_overlay_pos_x";
    private const string KeyFpsOverlayPosY = "fps_overlay_pos_y";
    private const string KeyFpsOverlayHasCustomPos = "fps_overlay_has_custom_pos";

    private const string KeyTempOverlayEnabled = "temp_overlay_enabled";
    private const string KeyTempOverlayCorner = "temp_overlay_corner";
    private const string KeyTempOverlayPosX = "temp_overlay_pos_x";
    private const string KeyTempOverlayPosY = "temp_overlay_pos_y";
    private const string KeyTempOverlayHasCustomPos = "temp_overlay_has_custom_pos";
    private const string KeyKeepTempAcrossGamingExit = "keep_temp_across_gaming_exit";

    private const string KeyAllowShizukuFallback = "allow_shizuku_fallback";
    private const string KeyShowLiveStateToasts = "show_live_state_toasts";

    private const string KeyAudioReactiveEnabled = "audio_reactive_enabled";
    private const string KeyAudioReactiveAttemptGovernor = "audio_reactive_attempt_governor";

    private const string KeyThermalAlertsEnabled = "thermal_alerts_enabled";
    private const string KeyThermalAlertTempC = "thermal_alert_temp_c";

    private const string KeyAutoFreezeTempAppsOnHome = "auto_freeze_temp_apps_on_home";
    private const string KeyTempAutoFreezeDelaySeconds = "temp_auto_freeze_delay_seconds";
    private const string KeyTempUnfrozenPackages = "temp_unfrozen_packages";

    private const string KeySavedAnimWindowScale = "saved_anim_window_scale";
    private const string KeySavedAnimTransitionScale = "saved_anim_transition_scale";
    private const string KeySavedAnimDurationScale = "saved_anim_duration_scale";
    private const string KeyHasSavedAnimScales = "has_saved_anim_scales";
    private const string KeyHasCompletedTutorial = "has_completed_tutorial";

    private readonly ISharedPreferences _prefs;

    public AppSettings(Context context)
    {
        Context appContext = context.ApplicationContext ?? context;
        _prefs = appContext.GetSharedPreferences(PrefsName, FileCreationMode.Private)
            ?? throw new InvalidOperationException("SharedPreferences unavailable.");
    }

    public string? PrimaryTargetGame
    {
        get => _prefs.GetString(KeyPrimaryTargetGame, null);
        set
        {
            ISharedPreferencesEditor? editor = _prefs.Edit();
            if (string.IsNullOrWhiteSpace(value))
            {
                editor?.Remove(KeyPrimaryTargetGame);
            }
            else
            {
                editor?.PutString(KeyPrimaryTargetGame, value);
                var games = GetTargetGames();
                games.Add(value);
                SaveStringSet(KeyTargetGames, games);
            }
            editor?.Apply();
        }
    }

    public HashSet<string> GetTargetGames() => ReadStringSet(KeyTargetGames);

    public void SetTargetGames(IEnumerable<string> packages)
    {
        var set = new HashSet<string>(packages.Where(p => !string.IsNullOrWhiteSpace(p)), StringComparer.Ordinal);
        SaveStringSet(KeyTargetGames, set);

        string? primary = PrimaryTargetGame;
        if (string.IsNullOrWhiteSpace(primary) || !set.Contains(primary))
        {
            _prefs.Edit()?.PutString(KeyPrimaryTargetGame, set.FirstOrDefault() ?? string.Empty)?.Apply();
            if (set.Count == 0)
                _prefs.Edit()?.Remove(KeyPrimaryTargetGame)?.Apply();
        }
    }

    public HashSet<string> GetWhitelistedPackages() => ReadStringSet(KeyWhitelistedPackages);

    public void SetWhitelistedPackages(IEnumerable<string> packages)
        => SaveStringSet(KeyWhitelistedPackages, packages);

    public HashSet<string> GetSelectedFreezePackages() => ReadStringSet(KeySelectedFreezePackages);

    public void SetSelectedFreezePackages(IEnumerable<string> packages)
        => SaveStringSet(KeySelectedFreezePackages, packages);

    public bool IncludeUpdatedSystemApps
    {
        get => _prefs.GetBoolean(KeyIncludeUpdatedSystemApps, false);
        set => _prefs.Edit()?.PutBoolean(KeyIncludeUpdatedSystemApps, value)?.Apply();
    }

    public bool AutoRestoreAccessibility
    {
        get => _prefs.GetBoolean(KeyAutoRestoreAccessibility, true);
        set => _prefs.Edit()?.PutBoolean(KeyAutoRestoreAccessibility, value)?.Apply();
    }

    public bool ForceStopBeforeDisable
    {
        get => _prefs.GetBoolean(KeyForceStopBeforeDisable, false);
        set => _prefs.Edit()?.PutBoolean(KeyForceStopBeforeDisable, value)?.Apply();
    }

    public bool SwitchToMinimalHomeOnBoost
    {
        get => _prefs.GetBoolean(KeySwitchToMinimalHomeOnBoost, true);
        set => _prefs.Edit()?.PutBoolean(KeySwitchToMinimalHomeOnBoost, value)?.Apply();
    }

    public bool LaunchTargetGameOnBoost
    {
        get => _prefs.GetBoolean(KeyLaunchTargetGameOnBoost, true);
        set => _prefs.Edit()?.PutBoolean(KeyLaunchTargetGameOnBoost, value)?.Apply();
    }

    public bool FpsOverlayEnabled
    {
        get => _prefs.GetBoolean(KeyFpsOverlayEnabled, false);
        set => _prefs.Edit()?.PutBoolean(KeyFpsOverlayEnabled, value)?.Apply();
    }

    public FpsOverlayCorner OverlayCorner
    {
        get
        {
            int raw = _prefs.GetInt(KeyFpsOverlayCorner, (int)FpsOverlayCorner.TopRight);
            return Enum.IsDefined(typeof(FpsOverlayCorner), raw)
                ? (FpsOverlayCorner)raw
                : FpsOverlayCorner.TopRight;
        }
        set
        {
            _prefs.Edit()
                ?.PutInt(KeyFpsOverlayCorner, (int)value)
                ?.PutBoolean(KeyFpsOverlayHasCustomPos, false)
                ?.Apply();
        }
    }

    public bool LockFpsOverlayTouch
    {
        get => _prefs.GetBoolean(KeyFpsOverlayLocked, true);
        set => _prefs.Edit()?.PutBoolean(KeyFpsOverlayLocked, value)?.Apply();
    }

    public int FpsOverlayTextSizeSp
    {
        get => Math.Clamp(_prefs.GetInt(KeyFpsOverlayTextSizeSp, 13), 10, 22);
        set => _prefs.Edit()?.PutInt(KeyFpsOverlayTextSizeSp, Math.Clamp(value, 10, 22))?.Apply();
    }

    public int FpsOverlayOpacityPercent
    {
        get => Math.Clamp(_prefs.GetInt(KeyFpsOverlayOpacityPercent, 78), 20, 100);
        set => _prefs.Edit()?.PutInt(KeyFpsOverlayOpacityPercent, Math.Clamp(value, 20, 100))?.Apply();
    }

    public bool AutoStartFpsOverlayOnGamingMode
    {
        get => _prefs.GetBoolean(KeyAutoStartFpsOverlay, false);
        set => _prefs.Edit()?.PutBoolean(KeyAutoStartFpsOverlay, value)?.Apply();
    }

    public bool AutoResumeFpsOnBoot
    {
        get => _prefs.GetBoolean(KeyAutoResumeFpsOnBoot, true);
        set => _prefs.Edit()?.PutBoolean(KeyAutoResumeFpsOnBoot, value)?.Apply();
    }

    public bool KeepFpsAcrossGamingExit
    {
        get => _prefs.GetBoolean(KeyKeepFpsAcrossGamingExit, true);
        set => _prefs.Edit()?.PutBoolean(KeyKeepFpsAcrossGamingExit, value)?.Apply();
    }

    public bool HasCustomFpsPosition => _prefs.GetBoolean(KeyFpsOverlayHasCustomPos, false);

    public (int X, int Y) GetCustomFpsPosition()
        => (_prefs.GetInt(KeyFpsOverlayPosX, 24), _prefs.GetInt(KeyFpsOverlayPosY, 96));

    public void SaveCustomFpsPosition(int x, int y)
    {
        _prefs.Edit()
            ?.PutBoolean(KeyFpsOverlayHasCustomPos, true)
            ?.PutInt(KeyFpsOverlayPosX, x)
            ?.PutInt(KeyFpsOverlayPosY, y)
            ?.Apply();
    }

    public bool TempOverlayEnabled
    {
        get => _prefs.GetBoolean(KeyTempOverlayEnabled, false);
        set => _prefs.Edit()?.PutBoolean(KeyTempOverlayEnabled, value)?.Apply();
    }

    public FpsOverlayCorner TempOverlayCorner
    {
        get
        {
            int raw = _prefs.GetInt(KeyTempOverlayCorner, (int)FpsOverlayCorner.TopRight);
            return Enum.IsDefined(typeof(FpsOverlayCorner), raw)
                ? (FpsOverlayCorner)raw
                : FpsOverlayCorner.TopRight;
        }
        set
        {
            _prefs.Edit()
                ?.PutInt(KeyTempOverlayCorner, (int)value)
                ?.PutBoolean(KeyTempOverlayHasCustomPos, false)
                ?.Apply();
        }
    }

    public bool KeepTempAcrossGamingExit
    {
        get => _prefs.GetBoolean(KeyKeepTempAcrossGamingExit, true);
        set => _prefs.Edit()?.PutBoolean(KeyKeepTempAcrossGamingExit, value)?.Apply();
    }

    public bool HasCustomTempPosition => _prefs.GetBoolean(KeyTempOverlayHasCustomPos, false);

    public (int X, int Y) GetCustomTempPosition()
        => (_prefs.GetInt(KeyTempOverlayPosX, 24), _prefs.GetInt(KeyTempOverlayPosY, 172));

    public void SaveCustomTempPosition(int x, int y)
    {
        _prefs.Edit()
            ?.PutBoolean(KeyTempOverlayHasCustomPos, true)
            ?.PutInt(KeyTempOverlayPosX, x)
            ?.PutInt(KeyTempOverlayPosY, y)
            ?.Apply();
    }

    public bool AnyOverlayEnabled => FpsOverlayEnabled || TempOverlayEnabled;

    public bool AllowShizukuFallback
    {
        get => _prefs.GetBoolean(KeyAllowShizukuFallback, true);
        set => _prefs.Edit()?.PutBoolean(KeyAllowShizukuFallback, value)?.Apply();
    }

    public bool ShowLiveStateToasts
    {
        get => _prefs.GetBoolean(KeyShowLiveStateToasts, false);
        set => _prefs.Edit()?.PutBoolean(KeyShowLiveStateToasts, value)?.Apply();
    }

    public bool AudioReactiveEnabled
    {
        get => _prefs.GetBoolean(KeyAudioReactiveEnabled, false);
        set => _prefs.Edit()?.PutBoolean(KeyAudioReactiveEnabled, value)?.Apply();
    }

    public bool AudioReactiveAttemptGovernor
    {
        get => _prefs.GetBoolean(KeyAudioReactiveAttemptGovernor, false);
        set => _prefs.Edit()?.PutBoolean(KeyAudioReactiveAttemptGovernor, value)?.Apply();
    }

    public bool ThermalAlertsEnabled
    {
        get => _prefs.GetBoolean(KeyThermalAlertsEnabled, true);
        set => _prefs.Edit()?.PutBoolean(KeyThermalAlertsEnabled, value)?.Apply();
    }

    public int ThermalAlertTempC
    {
        get => Math.Clamp(_prefs.GetInt(KeyThermalAlertTempC, 42), 35, 55);
        set => _prefs.Edit()?.PutInt(KeyThermalAlertTempC, Math.Clamp(value, 35, 55))?.Apply();
    }

    public bool AutoFreezeTempAppsOnHome
    {
        get => _prefs.GetBoolean(KeyAutoFreezeTempAppsOnHome, true);
        set => _prefs.Edit()?.PutBoolean(KeyAutoFreezeTempAppsOnHome, value)?.Apply();
    }

    public int TempAutoFreezeDelaySeconds
    {
        get => Math.Clamp(_prefs.GetInt(KeyTempAutoFreezeDelaySeconds, 5), 0, 30);
        set => _prefs.Edit()?.PutInt(KeyTempAutoFreezeDelaySeconds, Math.Clamp(value, 0, 30))?.Apply();
    }

    public HashSet<string> GetTemporarilyUnfrozenPackages() => ReadStringSet(KeyTempUnfrozenPackages);

    public void AddTemporarilyUnfrozenPackage(string packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return;

        HashSet<string> set = GetTemporarilyUnfrozenPackages();
        if (set.Add(packageName))
            SaveStringSet(KeyTempUnfrozenPackages, set);
    }

    public void RemoveTemporarilyUnfrozenPackage(string packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return;

        HashSet<string> set = GetTemporarilyUnfrozenPackages();
        if (set.Remove(packageName))
            SaveStringSet(KeyTempUnfrozenPackages, set);
    }

    public void ClearTemporarilyUnfrozenPackages()
    {
        _prefs.Edit()?.Remove(KeyTempUnfrozenPackages)?.Apply();
    }

    public bool HasSavedAnimationScales => _prefs.GetBoolean(KeyHasSavedAnimScales, false);

    public void SaveAnimationScales(string windowScale, string transitionScale, string durationScale)
    {
        _prefs.Edit()
            ?.PutBoolean(KeyHasSavedAnimScales, true)
            ?.PutString(KeySavedAnimWindowScale, windowScale)
            ?.PutString(KeySavedAnimTransitionScale, transitionScale)
            ?.PutString(KeySavedAnimDurationScale, durationScale)
            ?.Apply();
    }

    public (string Window, string Transition, string Duration) GetSavedAnimationScales()
    {
        return (
            _prefs.GetString(KeySavedAnimWindowScale, "1.0") ?? "1.0",
            _prefs.GetString(KeySavedAnimTransitionScale, "1.0") ?? "1.0",
            _prefs.GetString(KeySavedAnimDurationScale, "1.0") ?? "1.0");
    }

    public void ClearSavedAnimationScales()
    {
        _prefs.Edit()?.PutBoolean(KeyHasSavedAnimScales, false)?.Apply();
    }

    public bool HasCompletedTutorial
    {
        get => _prefs.GetBoolean(KeyHasCompletedTutorial, false);
        set => _prefs.Edit()?.PutBoolean(KeyHasCompletedTutorial, value)?.Apply();
    }

    private HashSet<string> ReadStringSet(string key)
    {
        ICollection<string>? stored = _prefs.GetStringSet(key, null);
        return stored == null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(stored.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.Ordinal);
    }

    private void SaveStringSet(string key, IEnumerable<string> values)
    {
        // Always pass a fresh list/set to ISharedPreferencesEditor.PutStringSet per Android contract.
        var copy = values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.Ordinal).ToList();
        _prefs.Edit()?.PutStringSet(key, copy)?.Apply();
    }
}
