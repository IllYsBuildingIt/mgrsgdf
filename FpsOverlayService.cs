using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using AndroidX.Core.Content;

namespace MGRSGDF;

/// <summary>
/// Cross-process controller bridging UI/Tiles/BootReceiver to the lightweight pure-Java
/// ":overlay" process (com.mgrsgdf.app.overlay.OverlayService).
/// </summary>
public static class FpsOverlayService
{
    private const string OverlayServiceClass = "com.mgrsgdf.app.overlay.OverlayService";
    private const string ActionSync = "com.mgrsgdf.app.overlay.ACTION_SYNC";
    private const string ActionStopAll = "com.mgrsgdf.app.overlay.ACTION_STOP_ALL";
    private const string ActionStateChanged = "com.mgrsgdf.app.OVERLAY_STATE_CHANGED";
    private const string RuntimeStateFile = "overlay_runtime.state";

    private static readonly object StateLock = new();
    private static OverlayStateReceiver? _stateReceiver;
    private static bool _cachedFpsRunning;
    private static bool _cachedTempRunning;
    private static bool _stateLoaded;

    public static bool IsRunning
    {
        get
        {
            RefreshStateFromProcessOrDisk(Application.Context);
            return _cachedFpsRunning;
        }
    }

    public static bool IsTempRunning
    {
        get
        {
            RefreshStateFromProcessOrDisk(Application.Context);
            return _cachedTempRunning;
        }
    }

    public static bool IsAnyRunning => IsRunning || IsTempRunning;

    public static event EventHandler? RunningStateChanged;

    public static void EnsureReceiverRegistered(Context context)
    {
        Context appContext = context.ApplicationContext ?? context;
        lock (StateLock)
        {
            if (_stateReceiver != null)
                return;

            _stateReceiver = new OverlayStateReceiver();
            var filter = new IntentFilter(ActionStateChanged);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                appContext.RegisterReceiver(_stateReceiver, filter, ReceiverFlags.NotExported);
            }
            else
            {
                ContextCompat.RegisterReceiver(appContext, _stateReceiver, filter, ContextCompat.ReceiverNotExported);
            }
        }
    }

    public static bool StartIfPermitted(Context context)
        => StartFpsIfPermitted(context);

    public static bool StartFpsIfPermitted(Context context)
    {
        if (!Settings.CanDrawOverlays(context))
            return false;

        EnsureReceiverRegistered(context);
        var settings = new AppSettings(context) { FpsOverlayEnabled = true };
        return SyncService(context, settings);
    }

    public static bool StartTempIfPermitted(Context context)
    {
        if (!Settings.CanDrawOverlays(context))
            return false;

        EnsureReceiverRegistered(context);
        var settings = new AppSettings(context) { TempOverlayEnabled = true };
        return SyncService(context, settings);
    }

    public static bool StartEnabledIfPermitted(Context context)
    {
        var settings = new AppSettings(context);
        if (!settings.AnyOverlayEnabled || !Settings.CanDrawOverlays(context))
            return false;

        EnsureReceiverRegistered(context);
        return SyncService(context, settings);
    }

    public static void RefreshAppearance(Context context)
    {
        var settings = new AppSettings(context);
        if (!IsAnyRunning && !settings.AnyOverlayEnabled)
            return;

        if (!Settings.CanDrawOverlays(context))
            return;

        SyncService(context, settings);
    }

    public static void StopFps(Context context)
    {
        var settings = new AppSettings(context) { FpsOverlayEnabled = false };
        if (settings.TempOverlayEnabled || IsTempRunning)
        {
            SyncService(context, settings);
        }
        else
        {
            StopAllInternal(context, settings);
        }
    }

    public static void StopTemp(Context context)
    {
        var settings = new AppSettings(context) { TempOverlayEnabled = false };
        if (settings.FpsOverlayEnabled || IsRunning)
        {
            SyncService(context, settings);
        }
        else
        {
            StopAllInternal(context, settings);
        }
    }

    public static void Stop(Context context)
    {
        var settings = new AppSettings(context)
        {
            FpsOverlayEnabled = false,
            TempOverlayEnabled = false
        };
        StopAllInternal(context, settings);
    }

    public static void RequestOverlayPermission(Context context)
    {
        string packageUri = $"package:{context.PackageName}";
        var intent = new Intent(Settings.ActionManageOverlayPermission, Android.Net.Uri.Parse(packageUri));
        intent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(intent);
    }

    public static bool IsIgnoringBatteryOptimizations(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(23))
            return true;

        var pm = context.GetSystemService(Context.PowerService)?.JavaCast<PowerManager>();
        string? pkg = context.PackageName;
        return pm == null || string.IsNullOrEmpty(pkg) || pm.IsIgnoringBatteryOptimizations(pkg);
    }

    public static void RequestIgnoreBatteryOptimizations(Context context)
    {
        try
        {
            string packageUri = $"package:{context.PackageName}";
            var intent = new Intent(Settings.ActionRequestIgnoreBatteryOptimizations, Android.Net.Uri.Parse(packageUri));
            intent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(intent);
        }
        catch (Exception)
        {
            var fallback = new Intent(Settings.ActionIgnoreBatteryOptimizationSettings);
            fallback.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(fallback);
        }
    }

    private static bool SyncService(Context context, AppSettings settings)
    {
        try
        {
            Intent intent = CreateServiceIntent(context, ActionSync, settings);
            StartForegroundSafe(context, intent);
            lock (StateLock)
            {
                _cachedFpsRunning = settings.FpsOverlayEnabled;
                _cachedTempRunning = settings.TempOverlayEnabled;
                _stateLoaded = true;
            }
            RunningStateChanged?.Invoke(null, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            MgrsgdfEventLog.Log("Overlay", $"Overlay sync failed: {ex.Message}", EventLogLevel.Error, toastIfEnabled: true);
            return false;
        }
    }

    private static void StopAllInternal(Context context, AppSettings settings)
    {
        try
        {
            Intent intent = CreateServiceIntent(context, ActionStopAll, settings);
            context.StartService(intent);
        }
        catch (Exception)
        {
        }

        lock (StateLock)
        {
            _cachedFpsRunning = false;
            _cachedTempRunning = false;
            _stateLoaded = true;
        }
        RunningStateChanged?.Invoke(null, EventArgs.Empty);
    }

    private static Intent CreateServiceIntent(Context context, string action, AppSettings settings)
    {
        string pkg = context.PackageName ?? "com.mgrsgdf.app";
        var intent = new Intent(action);
        intent.SetComponent(new ComponentName(pkg, OverlayServiceClass));

        intent.PutExtra("fps_enabled", settings.FpsOverlayEnabled);
        intent.PutExtra("temp_enabled", settings.TempOverlayEnabled);
        intent.PutExtra("fps_corner", (int)settings.OverlayCorner);
        intent.PutExtra("temp_corner", (int)settings.TempOverlayCorner);
        intent.PutExtra("lock_touch", settings.LockFpsOverlayTouch);
        intent.PutExtra("text_size_sp", settings.FpsOverlayTextSizeSp);
        intent.PutExtra("opacity_pct", settings.FpsOverlayOpacityPercent);
        intent.PutExtra("thermal_alert_c", settings.ThermalAlertTempC);
        intent.PutExtra("has_custom_fps", settings.HasCustomFpsPosition);
        if (settings.HasCustomFpsPosition)
        {
            (int fx, int fy) = settings.GetCustomFpsPosition();
            intent.PutExtra("custom_fps_x", fx);
            intent.PutExtra("custom_fps_y", fy);
        }
        intent.PutExtra("has_custom_temp", settings.HasCustomTempPosition);
        if (settings.HasCustomTempPosition)
        {
            (int tx, int ty) = settings.GetCustomTempPosition();
            intent.PutExtra("custom_temp_x", tx);
            intent.PutExtra("custom_temp_y", ty);
        }
        return intent;
    }

    private static void StartForegroundSafe(Context context, Intent intent)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            context.StartForegroundService(intent);
        }
        else
        {
            context.StartService(intent);
        }
    }

    private static void RefreshStateFromProcessOrDisk(Context? context)
    {
        if (context == null)
            return;

        EnsureReceiverRegistered(context);
        if (_stateLoaded && !IsServiceRunningInPackage(context))
        {
            _cachedFpsRunning = false;
            _cachedTempRunning = false;
            return;
        }

        try
        {
            string path = Path.Combine(context.FilesDir?.AbsolutePath ?? string.Empty, RuntimeStateFile);
            if (!File.Exists(path) || !IsServiceRunningInPackage(context))
            {
                _cachedFpsRunning = false;
                _cachedTempRunning = false;
                _stateLoaded = true;
                return;
            }

            bool fps = false;
            bool temp = false;
            foreach (string line in File.ReadAllLines(path))
            {
                if (line.Equals("fps=1", StringComparison.Ordinal)) fps = true;
                if (line.Equals("temp=1", StringComparison.Ordinal)) temp = true;
            }
            lock (StateLock)
            {
                _cachedFpsRunning = fps;
                _cachedTempRunning = temp;
                _stateLoaded = true;
            }
        }
        catch (Exception)
        {
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private static bool IsServiceRunningInPackage(Context context)
    {
        try
        {
            var am = context.GetSystemService(Context.ActivityService)?.JavaCast<ActivityManager>();
            if (am == null)
                return false;

#pragma warning disable CS0618
            IList<ActivityManager.RunningServiceInfo>? services = am.GetRunningServices(50);
#pragma warning restore CS0618
            if (services == null)
                return false;

            foreach (ActivityManager.RunningServiceInfo svc in services)
            {
                if (string.Equals(svc.Service?.ClassName, OverlayServiceClass, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private sealed class OverlayStateReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (context == null || intent == null)
                return;

            bool fps = intent.GetBooleanExtra("fps_enabled", false);
            bool temp = intent.GetBooleanExtra("temp_enabled", false);

            var settings = new AppSettings(context);
            if (intent.GetBooleanExtra("has_custom_fps", false))
            {
                settings.SaveCustomFpsPosition(
                    intent.GetIntExtra("custom_fps_x", 0),
                    intent.GetIntExtra("custom_fps_y", 0));
            }
            if (intent.GetBooleanExtra("has_custom_temp", false))
            {
                settings.SaveCustomTempPosition(
                    intent.GetIntExtra("custom_temp_x", 0),
                    intent.GetIntExtra("custom_temp_y", 0));
            }

            lock (StateLock)
            {
                _cachedFpsRunning = fps;
                _cachedTempRunning = temp;
                _stateLoaded = true;
            }
            RunningStateChanged?.Invoke(null, EventArgs.Empty);
        }
    }
}
