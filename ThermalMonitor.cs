using Android.App;
using Android.Content;
using Android.OS;
using Android.Runtime;

namespace MGRSGDF;

public enum DeviceThermalLevel
{
    None = 0,
    Light = 1,
    Moderate = 2,
    Severe = 3,
    Critical = 4,
    Emergency = 5,
    Shutdown = 6
}

public sealed record ThermalZoneReading(string ZoneType, float Celsius);

public sealed record ThermalSnapshot(
    DateTime CapturedAt,
    float? BatteryTempC,
    DeviceThermalLevel Level,
    float? HeadroomRatio,
    IReadOnlyList<ThermalZoneReading> Zones,
    bool ShellChecked = false)
{
    public string StatusLabel => Level switch
    {
        DeviceThermalLevel.None => "Normal",
        DeviceThermalLevel.Light => "Light",
        DeviceThermalLevel.Moderate => "Moderate (Throttling soon)",
        DeviceThermalLevel.Severe => "Severe (Throttling)",
        DeviceThermalLevel.Critical => "Critical",
        DeviceThermalLevel.Emergency => "Emergency",
        DeviceThermalLevel.Shutdown => "Shutdown",
        _ => Level.ToString()
    };

    public bool IsThrottling => Level >= DeviceThermalLevel.Moderate;
}

/// <summary>
/// Reads live battery temperature, Android PowerManager thermal status / headroom,
/// and optional UID 2000 thermal zone sysfs temperatures, emitting throttling alerts.
/// </summary>
public sealed class ThermalMonitor : IDisposable
{
    private const string AlertChannelId = "mgrsgdf_thermal_alerts";
    private const int AlertNotificationId = 4301;
    private static long _lastAlertElapsedMs;

    private readonly Context _context;
    private readonly AppSettings _settings;
    private readonly PowerManager? _powerManager;
    private readonly ThermalStatusListener? _statusListener;
    private bool _disposed;

    public event EventHandler<ThermalSnapshot>? SnapshotUpdated;

    public ThermalMonitor(Context context, AppSettings settings)
    {
        _context = context.ApplicationContext ?? context;
        _settings = settings;
        _powerManager = _context.GetSystemService(Context.PowerService)?.JavaCast<PowerManager>();

        if (OperatingSystem.IsAndroidVersionAtLeast(29) && _powerManager != null)
        {
            _statusListener = new ThermalStatusListener(level => OnThermalLevelChanged(level));
            try
            {
                _powerManager.AddThermalStatusListener(_statusListener);
            }
            catch (Exception)
            {
            }
        }
    }

    public async Task<ThermalSnapshot> SampleAsync(IShellRunner? shellRunner = null)
    {
        float? batteryTemp = ReadBatteryTempCelsius();
        DeviceThermalLevel level = ReadThermalLevel();
        float? headroom = ReadThermalHeadroom();
        var zones = new List<ThermalZoneReading>();
        bool shellChecked = false;

        if (shellRunner != null && await shellRunner.IsAvailableAsync().ConfigureAwait(false))
        {
            shellChecked = true;
            zones.AddRange(await ReadThermalZonesViaShellAsync(shellRunner).ConfigureAwait(false));
        }

        var snapshot = new ThermalSnapshot(DateTime.Now, batteryTemp, level, headroom, zones, shellChecked);
        EvaluateThrottlingAlert(snapshot);
        SnapshotUpdated?.Invoke(this, snapshot);
        return snapshot;
    }

    private void OnThermalLevelChanged(DeviceThermalLevel level)
    {
        var snapshot = new ThermalSnapshot(
            DateTime.Now,
            ReadBatteryTempCelsius(),
            level,
            ReadThermalHeadroom(),
            Array.Empty<ThermalZoneReading>());

        if (level >= DeviceThermalLevel.Moderate)
        {
            MgrsgdfEventLog.Log(
                "Thermal",
                $"Thermal status changed to {snapshot.StatusLabel}",
                EventLogLevel.Warn,
                toastIfEnabled: true);
        }

        EvaluateThrottlingAlert(snapshot);
        SnapshotUpdated?.Invoke(this, snapshot);
    }

    public float? ReadBatteryTempCelsius()
    {
        try
        {
            using var filter = new IntentFilter(Intent.ActionBatteryChanged);
            Intent? batteryIntent = _context.RegisterReceiver(null, filter);
            int rawTenths = batteryIntent?.GetIntExtra(BatteryManager.ExtraTemperature, int.MinValue) ?? int.MinValue;
            if (rawTenths == int.MinValue || rawTenths <= 0 || rawTenths > 1200)
                return null;

            return rawTenths / 10f;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private DeviceThermalLevel ReadThermalLevel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29) || _powerManager == null)
            return DeviceThermalLevel.None;

        try
        {
            return MapThermalStatus(_powerManager.CurrentThermalStatus);
        }
        catch (Exception)
        {
            return DeviceThermalLevel.None;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
    private static DeviceThermalLevel MapThermalStatus(ThermalStatus status) => status switch
    {
        ThermalStatus.Light => DeviceThermalLevel.Light,
        ThermalStatus.Moderate => DeviceThermalLevel.Moderate,
        ThermalStatus.Severe => DeviceThermalLevel.Severe,
        ThermalStatus.Critical => DeviceThermalLevel.Critical,
        ThermalStatus.Emergency => DeviceThermalLevel.Emergency,
        ThermalStatus.Shutdown => DeviceThermalLevel.Shutdown,
        _ => DeviceThermalLevel.None
    };

    private float? ReadThermalHeadroom()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30) || _powerManager == null)
            return null;

        try
        {
            float ratio = _powerManager.GetThermalHeadroom(5);
            return float.IsNaN(ratio) || ratio <= 0f ? null : ratio;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<List<ThermalZoneReading>> ReadThermalZonesViaShellAsync(IShellRunner shellRunner)
    {
        var results = new List<ThermalZoneReading>();
        try
        {
            ShellResult res = await shellRunner
                .RunCommandAsync("for z in /sys/class/thermal/thermal_zone*; do t=$(cat \"$z/type\" 2>/dev/null); v=$(cat \"$z/temp\" 2>/dev/null); [ -n \"$t\" ] && [ -n \"$v\" ] && echo \"$t:$v\"; done | head -n 12")
                .ConfigureAwait(false);

            if (!res.IsSuccess || string.IsNullOrWhiteSpace(res.StandardOutput))
                return results;

            string[] lines = res.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string line in lines)
            {
                int sep = line.IndexOf(':');
                if (sep <= 0 || sep >= line.Length - 1)
                    continue;

                string type = line[..sep].Trim();
                string rawVal = line[(sep + 1)..].Trim();
                if (!float.TryParse(rawVal, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed))
                    continue;

                float celsius = parsed > 200f ? parsed / 1000f : (parsed > 100f ? parsed / 10f : parsed);
                if (celsius >= 5f && celsius <= 125f)
                {
                    results.Add(new ThermalZoneReading(type, celsius));
                }
            }
        }
        catch (Exception)
        {
        }

        return results;
    }

    private void EvaluateThrottlingAlert(ThermalSnapshot snapshot)
    {
        if (!_settings.ThermalAlertsEnabled)
            return;

        bool tempHigh = snapshot.BatteryTempC.HasValue && snapshot.BatteryTempC.Value >= _settings.ThermalAlertTempC;
        if (!snapshot.IsThrottling && !tempHigh)
            return;

        long now = SystemClock.ElapsedRealtime();
        long prev = Interlocked.Read(ref _lastAlertElapsedMs);
        if (now - prev < 60_000)
            return;

        Interlocked.Exchange(ref _lastAlertElapsedMs, now);

        string tempPart = snapshot.BatteryTempC.HasValue ? $"{snapshot.BatteryTempC.Value:0.0}°C" : "High temp";
        string message = $"{snapshot.StatusLabel} • Battery {tempPart}. Consider lowering graphics or pausing to cool down.";
        MgrsgdfEventLog.Log("Thermal", $"ALERT: {message}", EventLogLevel.Warn, toastIfEnabled: true);
        PostThermalNotification(message);
    }

    private void PostThermalNotification(string message)
    {
        try
        {
            if (_context.GetSystemService(Context.NotificationService) is not NotificationManager nm)
                return;

            if (nm.GetNotificationChannel(AlertChannelId) == null)
            {
                var channel = new NotificationChannel(
                    AlertChannelId,
                    "Thermal Throttling Alerts",
                    NotificationImportance.High)
                {
                    Description = "Alerts when device temperature or thermal status approaches throttling."
                };
                nm.CreateNotificationChannel(channel);
            }

            var intent = new Intent(_context, typeof(MainActivity));
            intent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            PendingIntent? pending = PendingIntent.GetActivity(
                _context,
                AlertNotificationId,
                intent,
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

            Notification notification = new Notification.Builder(_context, AlertChannelId)
                .SetSmallIcon(Resource.Drawable.ic_thermostat_24)
                .SetContentTitle("MGRSGDF Thermal Alert")
                .SetContentText(message)
                .SetAutoCancel(true)
                .SetContentIntent(pending)
                .Build();

            nm.Notify(AlertNotificationId, notification);
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (OperatingSystem.IsAndroidVersionAtLeast(29) && _powerManager != null && _statusListener != null)
        {
            try
            {
                _powerManager.RemoveThermalStatusListener(_statusListener);
            }
            catch (Exception)
            {
            }
            _statusListener.Dispose();
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
    private sealed class ThermalStatusListener : Java.Lang.Object, PowerManager.IOnThermalStatusChangedListener
    {
        private readonly Action<DeviceThermalLevel> _callback;

        public ThermalStatusListener(Action<DeviceThermalLevel> callback)
        {
            _callback = callback;
        }

        public void OnThermalStatusChanged(ThermalStatus status) => _callback(MapThermalStatus(status));
    }
}
