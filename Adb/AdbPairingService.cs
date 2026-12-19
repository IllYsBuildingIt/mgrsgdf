using System.Text.RegularExpressions;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Runtime;

namespace MGRSGDF.Adb;

/// <summary>
/// Short-lived foreground pairing assistant modeled after Shizuku's notification workflow:
/// continuously tracks _adb-tls-pairing._tcp via NSD while the user stays in Developer Options
/// and accepts the 6-digit pairing code directly via notification RemoteInput.
/// </summary>
[Service(
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeShortService)]
public sealed partial class AdbPairingService : Service
{
    public const string ActionStartPairing = "com.mgrsgdf.app.action.START_ADB_PAIRING";
    public const string ActionSubmitCode = "com.mgrsgdf.app.action.SUBMIT_ADB_PAIRING_CODE";
    public const string ActionStopPairing = "com.mgrsgdf.app.action.STOP_ADB_PAIRING";
    public const string ExtraManualPairingDialog = "com.mgrsgdf.app.extra.OPEN_MANUAL_PAIRING";

    private const string KeyPairingCode = "mgrsgdf_adb_pairing_code";
    private const string SilentChannelId = "mgrsgdf_adb_pairing_status";
    private const string ReadyChannelId = "mgrsgdf_adb_pairing_ready";
    private const int PairingNotificationId = 4201;
    private const int ResultNotificationId = 4202;

    private const int RequestOpenApp = 1;
    private const int RequestReply = 2;
    private const int RequestStop = 3;
    private const int RequestManual = 4;

    public static bool IsRunning { get; private set; }
    public static event EventHandler? PairingStateChanged;

    private readonly object _stateLock = new();

    private AppSettings? _settings;
    private AdbShellRunner? _adbRunner;
    private AdbNsdDiscovery? _nsdDiscovery;
    private CancellationTokenSource? _serviceCts;

    private AdbServiceEndpoint? _currentEndpoint;
    private bool _isPairingBusy;
    private bool _hasAlertedEndpoint;

    public static void Start(Context context)
    {
        var intent = new Intent(context, typeof(AdbPairingService));
        intent.SetAction(ActionStartPairing);
        context.StartForegroundService(intent);
    }

    public static void Stop(Context context)
    {
        if (!IsRunning)
            return;

        var intent = new Intent(context, typeof(AdbPairingService));
        intent.SetAction(ActionStopPairing);
        context.StartService(intent);
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        _settings = new AppSettings(this);
        _adbRunner = new AdbShellRunner(this, _settings);
        _serviceCts = new CancellationTokenSource();
        EnsureNotificationChannels();
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        string? action = intent?.Action;

        if (string.Equals(action, ActionStopPairing, StringComparison.Ordinal))
        {
            StopPairingService(removeNotification: true);
            return StartCommandResult.NotSticky;
        }

        if (string.Equals(action, ActionSubmitCode, StringComparison.Ordinal))
        {
            try
            {
                Bundle? replyResults = RemoteInput.GetResultsFromIntent(intent);
                string? rawReply = replyResults?.GetCharSequence(KeyPairingCode)?.ToString();
                HandleSubmittedReply(rawReply);
            }
            catch (Exception ex)
            {
                _isPairingBusy = false;
                UpdatePairingNotification(BuildRetryNotification(
                    "Pairing Input Error",
                    $"{ex.Message} Re-open 'Pair device with pairing code' and try again.",
                    alertUser: true));
            }

            return StartCommandResult.NotSticky;
        }

        BeginPairingSession();
        return StartCommandResult.NotSticky;
    }

    public override void OnTimeout(int startId)
    {
        HandleTimeout();
    }

    public override void OnTimeout(int startId, [GeneratedEnum] ForegroundService fgsType)
    {
        HandleTimeout();
    }

    public override void OnDestroy()
    {
        CleanupResources();
        if (IsRunning)
        {
            IsRunning = false;
            PairingStateChanged?.Invoke(this, EventArgs.Empty);
        }
        base.OnDestroy();
    }

    [GeneratedRegex(@"^\s*(?<port>\d{2,5})[\s:]+(?<code>\d{6})\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitPortAndCodeRegex();

    [GeneratedRegex(@"[^\d]", RegexOptions.CultureInvariant)]
    private static partial Regex NonDigitRegex();

    private void BeginPairingSession()
    {
        IsRunning = true;
        _hasAlertedEndpoint = false;
        _isPairingBusy = false;

        lock (_stateLock)
        {
            _currentEndpoint = null;
        }

        CancelResultNotification();
        StartForegroundCompat(BuildScanningNotification(
            "Looking for Wireless Debugging pairing service…",
            "In Developer Options, enable Wireless debugging -> tap 'Pair device with pairing code'."));

        StartContinuousNsd();
        PairingStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StartContinuousNsd()
    {
        _nsdDiscovery?.Dispose();
        _nsdDiscovery = new AdbNsdDiscovery(this);
        _nsdDiscovery.StartDiscovery(
            AdbNsdDiscovery.PairingServiceType,
            endpoint =>
            {
                bool shouldAlert;
                lock (_stateLock)
                {
                    shouldAlert = !_hasAlertedEndpoint ||
                        _currentEndpoint == null ||
                        _currentEndpoint.Port != endpoint.Port ||
                        !string.Equals(_currentEndpoint.Host, endpoint.Host, StringComparison.Ordinal);

                    _currentEndpoint = endpoint;
                    if (!_isPairingBusy)
                        _hasAlertedEndpoint = true;
                }

                if (!_isPairingBusy)
                {
                    UpdatePairingNotification(BuildEndpointReadyNotification(endpoint, alertUser: shouldAlert));
                }
            },
            lostServiceName =>
            {
                bool cleared = false;
                lock (_stateLock)
                {
                    if (_currentEndpoint != null &&
                        string.Equals(_currentEndpoint.ServiceName, lostServiceName, StringComparison.Ordinal))
                    {
                        _currentEndpoint = null;
                        _hasAlertedEndpoint = false;
                        cleared = true;
                    }
                }

                if (cleared && !_isPairingBusy)
                {
                    UpdatePairingNotification(BuildScanningNotification(
                        "Pairing code closed — waiting for new code…",
                        "Tap 'Pair device with pairing code' in Wireless debugging to broadcast again."));
                }
            },
            error =>
            {
                if (!_isPairingBusy)
                {
                    UpdatePairingNotification(BuildScanningNotification(
                        "mDNS scan needs manual or retry",
                        $"{error}. You can still enter '<port> <6-digit code>' directly below."));
                }
            });
    }

    private void HandleSubmittedReply(string? rawReply)
    {
        if (_isPairingBusy)
        {
            UpdatePairingNotification(BuildBusyNotification(
                "Pairing already in progress…",
                "Please wait for the current pairing attempt to finish."));
            return;
        }

        AdbServiceEndpoint? discovered;
        lock (_stateLock)
        {
            discovered = _currentEndpoint;
        }

        if (!TryParsePairingInput(rawReply, discovered, out string targetHost, out int targetPort, out string code, out string? errorMsg))
        {
            Notification notification = discovered != null
                ? BuildRetryNotification(
                    $"Invalid Input (:{discovered.Port})",
                    errorMsg ?? "Enter the 6-digit pairing code.",
                    alertUser: true)
                : BuildRetryNotification(
                    "Pairing Port Needed",
                    errorMsg ?? "Tap 'Pair device with pairing code' first, or enter '<port> <6-digit code>'.",
                    alertUser: true);

            UpdatePairingNotification(notification);
            return;
        }

        _isPairingBusy = true;
        UpdatePairingNotification(BuildBusyNotification(
            $"Pairing with {targetHost}:{targetPort}…",
            "Performing TLS 1.3 + SPAKE2 handshake…"));

        CancellationToken ct = _serviceCts?.Token ?? CancellationToken.None;
        _ = Task.Run(() => ExecutePairingAndStartEngineAsync(targetHost, targetPort, code, ct), ct);
    }

    private async Task ExecutePairingAndStartEngineAsync(
        string host,
        int port,
        string code,
        CancellationToken cancellationToken)
    {
        AdbShellRunner? runner = _adbRunner;
        if (runner == null)
        {
            StopPairingService(removeNotification: true);
            return;
        }

        try
        {
            await runner.PairAsync(host, port, code, cancellationToken).ConfigureAwait(false);

            UpdatePairingNotification(BuildBusyNotification(
                "Paired! Starting MGRSGDF Engine…",
                "Connecting to Wireless Debugging & starting ShellUserService (UID 2000)…"));

            ShellResult startResult = await runner
                .StartEngineAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            PairingStateChanged?.Invoke(this, EventArgs.Empty);

            if (startResult.IsSuccess)
            {
                PostCompletionNotification(
                    "MGRSGDF Engine Active",
                    "Wireless Debugging paired and ShellUserService (UID 2000) is running. Tap to return.");
            }
            else
            {
                PostCompletionNotification(
                    "Wireless Debugging Paired",
                    $"Key trusted! Keep Wireless Debugging ON and tap Start Engine in MGRSGDF ({startResult.GetDiagnosticSummary()}).");
            }

            StopPairingService(removeNotification: true);
        }
        catch (System.OperationCanceledException)
        {
            StopPairingService(removeNotification: true);
        }
        catch (Exception ex)
        {
            _isPairingBusy = false;

            AdbServiceEndpoint? latest;
            lock (_stateLock)
            {
                latest = _currentEndpoint;
            }

            string portHint = latest != null ? $" (:{latest.Port})" : string.Empty;
            string msg = $"{ex.Message} Re-open 'Pair with pairing code' and enter the new 6 digits.";
            UpdatePairingNotification(BuildRetryNotification(
                $"Pairing Failed{portHint}",
                msg,
                alertUser: true));
        }
    }

    private static bool TryParsePairingInput(
        string? rawReply,
        AdbServiceEndpoint? discovered,
        out string host,
        out int port,
        out string code,
        out string? error)
    {
        host = discovered?.Host ?? "127.0.0.1";
        port = discovered?.Port ?? 0;
        code = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawReply))
        {
            error = "Pairing code cannot be empty.";
            return false;
        }

        Match explicitMatch = ExplicitPortAndCodeRegex().Match(rawReply);
        if (explicitMatch.Success &&
            int.TryParse(explicitMatch.Groups["port"].Value, out int parsedPort) &&
            parsedPort is > 0 and <= 65535)
        {
            port = parsedPort;
            code = explicitMatch.Groups["code"].Value;
            return true;
        }

        string digitsOnly = NonDigitRegex().Replace(rawReply, string.Empty);
        if (digitsOnly.Length == 6)
        {
            if (port <= 0)
            {
                error = "Pairing port not discovered via mDNS yet. Wait a second or enter '<port> <6-digit code>' (e.g. 38421 492817).";
                return false;
            }

            code = digitsOnly;
            return true;
        }

        error = discovered != null
            ? "Enter exactly 6 digits (e.g. 492817)."
            : "Enter '<port> <6-digit code>' or wait for mDNS to detect the pairing port.";
        return false;
    }

    private void HandleTimeout()
    {
        PostCompletionNotification(
            "Pairing Assistant Timed Out",
            "Tap to return to MGRSGDF and restart Wireless Debugging pairing.");
        StopPairingService(removeNotification: true);
    }

    private void StopPairingService(bool removeNotification)
    {
        CleanupResources();

        if (IsRunning)
        {
            IsRunning = false;
            PairingStateChanged?.Invoke(this, EventArgs.Empty);
        }

        StopForeground(removeNotification ? StopForegroundFlags.Remove : StopForegroundFlags.Detach);
        StopSelf();
    }

    private void CleanupResources()
    {
        try
        {
            _serviceCts?.Cancel();
        }
        catch (Exception)
        {
        }

        _serviceCts?.Dispose();
        _serviceCts = null;

        _nsdDiscovery?.Dispose();
        _nsdDiscovery = null;

        _adbRunner?.Dispose();
        _adbRunner = null;
    }

    private void EnsureNotificationChannels()
    {
        if (GetSystemService(NotificationService) is not NotificationManager nm)
            return;

        if (nm.GetNotificationChannel(SilentChannelId) == null)
        {
            var silent = new NotificationChannel(
                SilentChannelId,
                "Wireless Pairing Status",
                NotificationImportance.Low)
            {
                Description = "Ongoing status while discovering and pairing Wireless Debugging."
            };
            silent.SetShowBadge(false);
            nm.CreateNotificationChannel(silent);
        }

        if (nm.GetNotificationChannel(ReadyChannelId) == null)
        {
            var ready = new NotificationChannel(
                ReadyChannelId,
                "Wireless Pairing Code Prompt",
                NotificationImportance.High)
            {
                Description = "Prompts you to enter the 6-digit Wireless Debugging code without leaving Settings."
            };
            ready.SetShowBadge(false);
            nm.CreateNotificationChannel(ready);
        }
    }

    private void StartForegroundCompat(Notification notification)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            StartForeground(PairingNotificationId, notification, ForegroundService.TypeShortService);
        }
        else
        {
            StartForeground(PairingNotificationId, notification);
        }
    }

    private void UpdatePairingNotification(Notification notification)
    {
        if (GetSystemService(NotificationService) is NotificationManager nm)
        {
            nm.Notify(PairingNotificationId, notification);
        }
    }

    private void PostCompletionNotification(string title, string text)
    {
        if (GetSystemService(NotificationService) is not NotificationManager nm)
            return;

        Notification notification = new Notification.Builder(this, ReadyChannelId)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetStyle(new Notification.BigTextStyle().BigText(text))
            .SetSmallIcon(Android.Resource.Drawable.StatSysDataBluetooth)
            .SetAutoCancel(true)
            .SetContentIntent(CreateOpenAppPendingIntent(openManual: false))
            .Build();

        nm.Notify(ResultNotificationId, notification);
    }

    private void CancelResultNotification()
    {
        if (GetSystemService(NotificationService) is NotificationManager nm)
        {
            nm.Cancel(ResultNotificationId);
        }
    }

    private Notification BuildScanningNotification(string title, string text)
    {
        return BuildReplyCapableNotification(
            SilentChannelId,
            title,
            text,
            replyActionLabel: "Enter port & code",
            replyInputHint: "Wait for detection or type '<port> <code>'",
            onlyAlertOnce: true);
    }

    private Notification BuildEndpointReadyNotification(AdbServiceEndpoint endpoint, bool alertUser)
    {
        return BuildReplyCapableNotification(
            alertUser ? ReadyChannelId : SilentChannelId,
            $"Pairing Ready (:{endpoint.Port})",
            $"Detected {endpoint.Host}:{endpoint.Port}. Pull down & enter the 6-digit pairing code.",
            replyActionLabel: "Enter pairing code",
            replyInputHint: "6-digit code",
            onlyAlertOnce: !alertUser);
    }

    private Notification BuildRetryNotification(string title, string text, bool alertUser)
    {
        return BuildReplyCapableNotification(
            alertUser ? ReadyChannelId : SilentChannelId,
            title,
            text,
            replyActionLabel: "Enter pairing code",
            replyInputHint: "6-digit code or '<port> <code>'",
            onlyAlertOnce: !alertUser);
    }

    private Notification BuildBusyNotification(string title, string text)
    {
        return new Notification.Builder(this, SilentChannelId)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetStyle(new Notification.BigTextStyle().BigText(text))
            .SetSmallIcon(Android.Resource.Drawable.StatNotifySync)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetProgress(0, 0, true)
            .SetContentIntent(CreateOpenAppPendingIntent(openManual: false))
            .AddAction(CreateStopAction())
            .Build();
    }

    private Notification BuildReplyCapableNotification(
        string channelId,
        string title,
        string text,
        string replyActionLabel,
        string replyInputHint,
        bool onlyAlertOnce)
    {
        var remoteInput = new RemoteInput.Builder(KeyPairingCode)
            .SetLabel(replyInputHint)
            .Build();

        var replyIntent = new Intent(this, typeof(AdbPairingService));
        replyIntent.SetAction(ActionSubmitCode);

        PendingIntentFlags replyFlags = OperatingSystem.IsAndroidVersionAtLeast(31)
            ? PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Mutable
            : PendingIntentFlags.UpdateCurrent;

        PendingIntent replyPendingIntent = PendingIntent.GetService(
            this,
            RequestReply,
            replyIntent,
            replyFlags)!;

        Notification.Action replyAction = new Notification.Action.Builder(
                Icon.CreateWithResource(this, Android.Resource.Drawable.IcMenuSend),
                replyActionLabel,
                replyPendingIntent)
            .AddRemoteInput(remoteInput)
            .SetAllowGeneratedReplies(false)
            .Build();

        Notification.Action manualAction = new Notification.Action.Builder(
                Icon.CreateWithResource(this, Android.Resource.Drawable.IcMenuEdit),
                "Manual",
                CreateOpenAppPendingIntent(openManual: true))
            .Build();

        return new Notification.Builder(this, channelId)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetStyle(new Notification.BigTextStyle().BigText(text))
            .SetSmallIcon(Android.Resource.Drawable.IcDialogInfo)
            .SetOngoing(true)
            .SetOnlyAlertOnce(onlyAlertOnce)
            .SetContentIntent(CreateOpenAppPendingIntent(openManual: false))
            .AddAction(replyAction)
            .AddAction(manualAction)
            .AddAction(CreateStopAction())
            .Build();
    }

    private Notification.Action CreateStopAction()
    {
        var stopIntent = new Intent(this, typeof(AdbPairingService));
        stopIntent.SetAction(ActionStopPairing);

        PendingIntent stopPendingIntent = PendingIntent.GetService(
            this,
            RequestStop,
            stopIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;

        return new Notification.Action.Builder(
                Icon.CreateWithResource(this, Android.Resource.Drawable.IcMenuCloseClearCancel),
                "Stop",
                stopPendingIntent)
            .Build();
    }

    private PendingIntent CreateOpenAppPendingIntent(bool openManual)
    {
        var openAppIntent = new Intent(this, typeof(MainActivity));
        openAppIntent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        if (openManual)
        {
            openAppIntent.PutExtra(ExtraManualPairingDialog, true);
        }

        return PendingIntent.GetActivity(
            this,
            openManual ? RequestManual : RequestOpenApp,
            openAppIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }
}
