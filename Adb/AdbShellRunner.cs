using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Android.App;
using Android.Content;
using Android.Provider;
using Android.Util;

namespace MGRSGDF.Adb;

public enum PrivilegedEngineMode
{
    None,
    BuiltInAdbDaemon,
    ShizukuFallback
}

/// <summary>
/// Built-in self-contained Wireless ADB pairing &amp; UID 2000 ShellUserService daemon runner,
/// with optional external Shizuku fallback if Shizuku is already active on the device.
/// </summary>
public sealed class AdbShellRunner : IShellRunner, IShellStatusProvider, IDisposable
{
    private const string DaemonPrefsName = "mgrsgdf_adb_daemon";
    private const string PortPref = "daemon_port";
    private const string TokenPref = "daemon_token";
    private const string LastConnectHostPref = "last_connect_host";
    private const string LastConnectPortPref = "last_connect_port";

    private const byte OpPing = 1;
    private const byte OpExec = 2;
    private const byte OpShutdown = 3;

    private const int HandshakeNonceLength = 32;
    private const int HandshakeMacLength = 32;

    private readonly Context _context;
    private readonly AdbKeyManager _keyManager;
    private readonly ShizukuShellRunner _shizukuFallback;
    private readonly AppSettings _settings;
    private readonly SemaphoreSlim _engineLock = new(1, 1);

    private bool _disposed;
    private bool _whitelistAppliedThisSession;

    public event EventHandler? StatusChanged;

    public AdbShellRunner(Context context, AppSettings settings)
    {
        _context = context.ApplicationContext ?? context;
        _settings = settings;
        _keyManager = new AdbKeyManager(_context);
        _shizukuFallback = new ShizukuShellRunner(_context);
        _shizukuFallback.StatusChanged += OnFallbackStatusChanged;
    }

    public AdbKeyManager KeyManager => _keyManager;

    public bool IsPaired => _keyManager.IsMarkedPaired();

    public async Task<bool> IsAvailableAsync()
    {
        if (await TryPingDaemonAsync().ConfigureAwait(false) >= 0)
            return true;

        if (_settings.AllowShizukuFallback && await _shizukuFallback.IsAvailableAsync().ConfigureAwait(false))
            return true;

        return false;
    }

    public async Task<PrivilegedEngineMode> GetActiveEngineModeAsync()
    {
        if (await TryPingDaemonAsync().ConfigureAwait(false) >= 0)
            return PrivilegedEngineMode.BuiltInAdbDaemon;

        if (_settings.AllowShizukuFallback && await _shizukuFallback.IsAvailableAsync().ConfigureAwait(false))
            return PrivilegedEngineMode.ShizukuFallback;

        return PrivilegedEngineMode.None;
    }

    public async Task<ShellStatusInfo> GetStatusAsync()
    {
        int daemonUid = await TryPingDaemonAsync().ConfigureAwait(false);
        if (daemonUid >= 0)
        {
            if (!_whitelistAppliedThisSession)
            {
                _whitelistAppliedThisSession = true;
                await TryWhitelistBackgroundPersistenceOnDaemonAsync().ConfigureAwait(false);
            }
            return new ShellStatusInfo(
                ShizukuAvailabilityState.Available,
                true,
                $"Built-in ADB Engine Ready (UID {daemonUid})",
                "Self-contained ShellUserService daemon is active without external apps.");
        }

        if (_settings.AllowShizukuFallback)
        {
            ShellStatusInfo fallbackStatus = await _shizukuFallback.GetStatusAsync().ConfigureAwait(false);
            if (fallbackStatus.IsAvailable)
            {
                return new ShellStatusInfo(
                    ShizukuAvailabilityState.Available,
                    true,
                    "External Shizuku Fallback Ready",
                    "Using existing Shizuku daemon (built-in ADB engine is idle).");
            }
        }

        if (!_keyManager.IsMarkedPaired())
        {
            if (IsLoopbackTcpAdbListening(5555))
            {
                return new ShellStatusInfo(
                    ShizukuAvailabilityState.ShizukuServiceNotRunning,
                    false,
                    "PC USB ADB Detected (127.0.0.1:5555)",
                    "Tap 'Start Engine' to launch ShellUserService over USB TCP with no Wi-Fi.");
            }

            string hint = OperatingSystem.IsAndroidVersionAtLeast(30)
                ? "Pair Wireless Debugging on-device, OR connect via PC USB ('adb tcpip 5555')."
                : "Android 8–10 device: connect via PC USB ('adb tcpip 5555'), Shizuku, or root.";

            return new ShellStatusInfo(
                ShizukuAvailabilityState.PermissionRequired,
                false,
                OperatingSystem.IsAndroidVersionAtLeast(30) ? "Engine Not Paired" : "PC USB / Shizuku Needed",
                hint);
        }

        return new ShellStatusInfo(
            ShizukuAvailabilityState.ShizukuServiceNotRunning,
            false,
            "Built-in Engine Stopped",
            OperatingSystem.IsAndroidVersionAtLeast(30)
                ? "Enable Wireless Debugging or PC 'adb tcpip 5555', then tap Start Engine."
                : "Connect via PC 'adb tcpip 5555' and tap Start Engine.");
    }

    public async Task<ShellResult> RunCommandAsync(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return new ShellResult(-1, string.Empty, string.Empty, "Shell command cannot be empty.");

        if (await TryPingDaemonAsync().ConfigureAwait(false) >= 0)
        {
            return await ExecuteOnDaemonAsync(command).ConfigureAwait(false);
        }

        if (_settings.AllowShizukuFallback && await _shizukuFallback.IsAvailableAsync().ConfigureAwait(false))
        {
            return await _shizukuFallback.RunCommandAsync(command).ConfigureAwait(false);
        }

        return new ShellResult(
            -1,
            string.Empty,
            string.Empty,
            "Built-in ADB ShellUserService engine is not running. Pair Wireless Debugging and tap Start Engine.");
    }

    public async Task<AdbServiceEndpoint?> DiscoverPairingEndpointAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var discovery = new AdbNsdDiscovery(_context);
        return await discovery.DiscoverFirstAsync(AdbNsdDiscovery.PairingServiceType, timeout, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AdbServiceEndpoint?> DiscoverConnectEndpointAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var discovery = new AdbNsdDiscovery(_context);
        return await discovery.DiscoverFirstAsync(AdbNsdDiscovery.ConnectServiceType, timeout, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task PairAsync(
        string host,
        int port,
        string pairingCode,
        CancellationToken cancellationToken = default)
    {
        var pairingClient = new AdbPairingClient(_keyManager);
        await pairingClient.PairAsync(host, port, pairingCode, cancellationToken).ConfigureAwait(false);
        RaiseStatusChanged();
    }

    public async Task<ShellResult> StartEngineAsync(
        string? explicitHost = null,
        int? explicitPort = null,
        CancellationToken cancellationToken = default)
    {
        await _engineLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await TryPingDaemonAsync().ConfigureAwait(false) >= 0)
            {
                return new ShellResult(0, "ShellUserService daemon already running.", string.Empty);
            }

            string? host = explicitHost;
            int port = explicitPort ?? 0;

            if (string.IsNullOrWhiteSpace(host) || port <= 0)
            {
                if (IsLoopbackTcpAdbListening(5555))
                {
                    host = "127.0.0.1";
                    port = 5555;
                }
                else if (OperatingSystem.IsAndroidVersionAtLeast(30))
                {
                    AdbServiceEndpoint? discovered = await DiscoverConnectEndpointAsync(
                        TimeSpan.FromSeconds(5),
                        cancellationToken).ConfigureAwait(false);

                    if (discovered != null)
                    {
                        host = discovered.Host;
                        port = discovered.Port;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(host) || port <= 0)
            {
                int rootUid = await TryStartDaemonViaRootAsync(cancellationToken).ConfigureAwait(false);
                if (rootUid >= 0)
                {
                    await TryWhitelistBackgroundPersistenceOnDaemonAsync().ConfigureAwait(false);
                    RaiseStatusChanged();
                    return new ShellResult(0, $"ShellUserService started via root (UID {rootUid}).", string.Empty);
                }

                string msg = OperatingSystem.IsAndroidVersionAtLeast(30)
                    ? "Could not discover Wireless Debugging or PC USB TCP (127.0.0.1:5555). Enable Wireless Debugging or run 'adb tcpip 5555' from PC."
                    : "Could not reach PC USB TCP (127.0.0.1:5555). Plug into PC and run 'adb tcpip 5555'.";

                return new ShellResult(-1, string.Empty, string.Empty, msg);
            }

            using AdbConnection adb = await AdbConnection
                .ConnectAsync(_keyManager, host, port, cancellationToken)
                .ConfigureAwait(false);

            SaveLastConnectEndpoint(host, port);
            _keyManager.MarkPaired(true);

            string apkPath = _context.ApplicationInfo?.PublicSourceDir
                ?? throw new InvalidOperationException("Application APK path is unavailable.");

            int daemonPort = GetFreeLoopbackPort();
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            SaveDaemonCredentials(daemonPort, token);

            // Launch pure-Java ShellUserService detached inside app_process under UID 2000.
            // Keep the shell alive briefly after backgrounding: adbd tears down the shell's
            // process group when the stream closes, and closing immediately can kill the
            // daemon before setsid() has detached it.
            string escapedApk = apkPath.Replace("'", "'\\''", StringComparison.Ordinal);
            const string daemonLog = "/data/local/tmp/mgrsgdf_daemon.log";
            string launchCommand =
                $"(echo \"launch $(date)\" >{daemonLog}; " +
                $"CLASSPATH='{escapedApk}' setsid app_process /system/bin --nice-name=mgrsgdf_daemon " +
                $"com.mgrsgdf.app.ShellUserService --port={daemonPort} --token={token} " +
                $">>{daemonLog} 2>&1 </dev/null & sleep 1)";

            Log.Info("MGRSGDF-ADB", $"launching ShellUserService loopbackPort={daemonPort}");
            await adb.ExecuteShellCommandAsync(launchCommand, cancellationToken).ConfigureAwait(false);

            // Poll the loopback socket while app_process cold-starts. A first launch can
            // take well over three seconds on low-end devices, so allow up to ~12 seconds.
            for (int attempt = 0; attempt < 60; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);

                int uid = await TryPingDaemonAsync(logFailure: attempt == 0 || attempt == 59)
                    .ConfigureAwait(false);
                if (uid >= 0)
                {
                    MgrsgdfEventLog.Log("ADB", $"ShellUserService started (UID {uid})", toastIfEnabled: true);
                    await TryWhitelistBackgroundPersistenceAsync(adb, cancellationToken).ConfigureAwait(false);
                    RaiseStatusChanged();
                    return new ShellResult(0, $"ShellUserService started (UID {uid}).", string.Empty);
                }
            }

            try
            {
                string probe = await adb
                    .ExecuteShellCommandAsync("ps -A | grep -i mgrsgdf_daemon", cancellationToken)
                    .ConfigureAwait(false);
                Log.Warn(
                    "MGRSGDF-ADB",
                    string.IsNullOrWhiteSpace(probe)
                        ? "daemon process is NOT running after launch"
                        : $"daemon process probe: {probe.Trim()}");

                string dlog = await adb
                    .ExecuteShellCommandAsync("cat /data/local/tmp/mgrsgdf_daemon.log", cancellationToken)
                    .ConfigureAwait(false);
                Log.Warn("MGRSGDF-ADB", $"daemon output: {dlog.Trim()}");
            }
            catch (Exception probeEx)
            {
                Log.Warn("MGRSGDF-ADB", $"daemon process probe failed: {probeEx.Message}");
            }

            return new ShellResult(
                -1,
                string.Empty,
                string.Empty,
                "ADB connected, but ShellUserService did not respond on the loopback socket.");
        }
        catch (Exception ex)
        {
            MgrsgdfEventLog.Log("ADB", $"StartEngine error: {ex.Message}", EventLogLevel.Error, toastIfEnabled: true);
            return new ShellResult(-1, string.Empty, string.Empty, ex.Message);
        }
        finally
        {
            _engineLock.Release();
        }
    }

    private static string? BuildBackgroundPersistenceCommand(Context context)
    {
        string? pkg = context.PackageName;
        if (string.IsNullOrWhiteSpace(pkg) || !FreezeManager.IsValidPackageName(pkg))
            return null;

        return $"cmd deviceidle whitelist +{pkg} >/dev/null 2>&1; " +
               $"appops set {pkg} RUN_ANY_IN_BACKGROUND allow >/dev/null 2>&1; " +
               $"am set-standby-bucket {pkg} active >/dev/null 2>&1";
    }

    private async Task TryWhitelistBackgroundPersistenceOnDaemonAsync()
    {
        string? cmd = BuildBackgroundPersistenceCommand(_context);
        if (cmd == null)
            return;

        try
        {
            ShellResult res = await ExecuteOnDaemonAsync(cmd).ConfigureAwait(false);
            MgrsgdfEventLog.Log(
                "ADB",
                res.IsSuccess
                    ? "Anchored app priority: Doze whitelist + active standby bucket + RUN_ANY_IN_BACKGROUND allow"
                    : $"Background anchoring partial/skipped: {res.GetDiagnosticSummary()}",
                res.IsSuccess ? EventLogLevel.Info : EventLogLevel.Warn);
        }
        catch (Exception ex)
        {
            MgrsgdfEventLog.Log("ADB", $"Daemon background whitelist skipped: {ex.Message}", EventLogLevel.Warn);
        }
    }

    private async Task TryWhitelistBackgroundPersistenceAsync(AdbConnection adb, CancellationToken cancellationToken)
    {
        string? cmd = BuildBackgroundPersistenceCommand(_context);
        if (cmd == null)
            return;

        try
        {
            await adb.ExecuteShellCommandAsync(cmd, cancellationToken).ConfigureAwait(false);
            _whitelistAppliedThisSession = true;
            MgrsgdfEventLog.Log("ADB", "Anchored app priority: Doze whitelist + active standby bucket");
        }
        catch (Exception ex)
        {
            MgrsgdfEventLog.Log("ADB", $"Background whitelist skipped: {ex.Message}", EventLogLevel.Warn);
        }
    }

    public async Task<ShellResult> RestartEngineAsync(
        string? explicitHost = null,
        int? explicitPort = null,
        CancellationToken cancellationToken = default)
    {
        await ShutdownDaemonAsync().ConfigureAwait(false);
        return await StartEngineAsync(explicitHost, explicitPort, cancellationToken).ConfigureAwait(false);
    }

    public async Task ShutdownDaemonAsync()
    {
        (int port, string? token) = LoadDaemonCredentials();
        if (port > 0 && !string.IsNullOrWhiteSpace(token))
        {
            await Task.Run(() =>
            {
                try
                {
                    using Socket socket = ConnectDaemon(port, token, 3000, out Stream input, out Stream output);
                    WriteOp(output, OpShutdown);
                    _ = ReadInt32BigEndian(input);
                }
                catch (Exception)
                {
                    // Daemon may already be dead.
                }
            }).ConfigureAwait(false);
        }

        ClearDaemonCredentials();
        RaiseStatusChanged();
    }

    public async Task ResetAdbKeysAsync()
    {
        await ShutdownDaemonAsync().ConfigureAwait(false);
        _keyManager.ResetKeys();
        RaiseStatusChanged();
    }

    public async Task<bool> RequestPermissionOrOpenManagerAsync(Activity activity, int requestCode)
    {
        if (_settings.AllowShizukuFallback && await _shizukuFallback.IsAvailableAsync().ConfigureAwait(false))
            return true;

        if (_settings.AllowShizukuFallback)
        {
            bool ok = await _shizukuFallback.RequestPermissionOrOpenManagerAsync(activity, requestCode)
                .ConfigureAwait(false);
            if (ok)
                return true;
        }

        OpenWirelessDebuggingSettings(activity);
        return false;
    }

    public bool OpenShizukuManager(Activity activity) => _shizukuFallback.OpenShizukuManager(activity);

    public static bool OpenWirelessDebuggingSettings(Context context)
    {
        string[] actions =
        {
            Settings.ActionApplicationDevelopmentSettings,
            Settings.ActionSettings
        };

        foreach (string action in actions)
        {
            try
            {
                var intent = new Intent(action);
                intent.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(intent);
                return true;
            }
            catch (ActivityNotFoundException)
            {
                // Try next fallback settings screen.
            }
        }

        return false;
    }

    public (string? Host, int Port) GetLastConnectEndpoint()
    {
        ISharedPreferences? prefs = _context.GetSharedPreferences(DaemonPrefsName, FileCreationMode.Private);
        string? host = prefs?.GetString(LastConnectHostPref, null);
        int port = prefs?.GetInt(LastConnectPortPref, 0) ?? 0;
        return (host, port);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _shizukuFallback.StatusChanged -= OnFallbackStatusChanged;
            _shizukuFallback.Dispose();
            _engineLock.Dispose();
        }
    }

    private async Task<int> TryPingDaemonAsync(bool logFailure = false)
    {
        (int port, string? token) = LoadDaemonCredentials();
        if (port <= 0 || string.IsNullOrWhiteSpace(token))
            return -1;

        return await Task.Run(() =>
        {
            try
            {
                using Socket socket = ConnectDaemon(port, token, 2000, out Stream input, out Stream output);
                WriteOp(output, OpPing);
                return ReadInt32BigEndian(input);
            }
            catch (Exception ex)
            {
                if (logFailure)
                {
                    Log.Debug(
                        "MGRSGDF-ADB",
                        $"daemon ping failed for loopback:{port}: {ex.GetType().Name}: {ex.Message}");
                }

                return -1;
            }
        }).ConfigureAwait(false);
    }

    private async Task<ShellResult> ExecuteOnDaemonAsync(string command)
    {
        (int port, string? token) = LoadDaemonCredentials();
        if (port <= 0 || string.IsNullOrWhiteSpace(token))
        {
            return new ShellResult(-1, string.Empty, string.Empty, "ShellUserService credentials missing.");
        }

        return await Task.Run(() =>
        {
            try
            {
                using Socket socket = ConnectDaemon(port, token, 30000, out Stream input, out Stream output);
                WriteOp(output, OpExec);
                byte[] cmdBytes = Encoding.UTF8.GetBytes(command);
                WriteInt32BigEndian(output, cmdBytes.Length);
                output.Write(cmdBytes, 0, cmdBytes.Length);
                output.Flush();

                string exitStr = ReadLengthPrefixedString(input);
                string stdout = ReadLengthPrefixedString(input);
                string stderr = ReadLengthPrefixedString(input);
                int exitCode = int.TryParse(exitStr, out int parsed) ? parsed : -1;

                return new ShellResult(exitCode, stdout, stderr);
            }
            catch (Exception ex)
            {
                return new ShellResult(-1, string.Empty, string.Empty, $"ShellUserService socket error: {ex.Message}");
            }
        }).ConfigureAwait(false);
    }

    private static Socket ConnectDaemon(int port, string token, int timeoutMillis, out Stream input, out Stream output)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
            ReceiveTimeout = timeoutMillis,
            SendTimeout = timeoutMillis
        };

        try
        {
            socket.Connect(new IPEndPoint(IPAddress.Loopback, port));
            input = new NetworkStream(socket, ownsSocket: false);
            output = input;
            AuthenticateDaemon(input, output, token);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Mutual challenge-response so the shared token is never sent over the socket.
    /// </summary>
    private static void AuthenticateDaemon(Stream input, Stream output, string token)
    {
        byte[] key = Encoding.UTF8.GetBytes(token);
        byte[] clientNonce = RandomNumberGenerator.GetBytes(HandshakeNonceLength);
        output.Write(clientNonce, 0, clientNonce.Length);
        output.Flush();

        byte[] reply = new byte[HandshakeNonceLength + HandshakeMacLength];
        ReadExactly(input, reply);
        byte[] serverNonce = reply[..HandshakeNonceLength];
        byte[] serverMac = reply[HandshakeNonceLength..];

        byte[] expectedServerMac = ComputeHmac(key, (byte)'S', clientNonce, serverNonce);
        if (!CryptographicOperations.FixedTimeEquals(serverMac, expectedServerMac))
            throw new InvalidOperationException("ShellUserService server authentication failed.");

        byte[] clientMac = ComputeHmac(key, (byte)'C', clientNonce, serverNonce);
        output.Write(clientMac, 0, clientMac.Length);
        output.Flush();
    }

    private static byte[] ComputeHmac(byte[] key, byte label, byte[] firstNonce, byte[] secondNonce)
    {
        byte[] data = new byte[1 + firstNonce.Length + secondNonce.Length];
        data[0] = label;
        Buffer.BlockCopy(firstNonce, 0, data, 1, firstNonce.Length);
        Buffer.BlockCopy(secondNonce, 0, data, 1 + firstNonce.Length, secondNonce.Length);

        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(data);
    }

    private static void WriteOp(Stream output, byte opCode)
    {
        output.WriteByte(opCode);
        output.Flush();
    }

    private static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void WriteInt32BigEndian(Stream stream, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, value);
        stream.Write(buf);
    }

    private static int ReadInt32BigEndian(Stream stream)
    {
        byte[] buf = new byte[4];
        ReadExactly(stream, buf);
        return BinaryPrimitives.ReadInt32BigEndian(buf);
    }

    private static string ReadLengthPrefixedString(Stream stream)
    {
        int len = ReadInt32BigEndian(stream);
        if (len <= 0)
            return string.Empty;

        byte[] buf = new byte[len];
        ReadExactly(stream, buf);
        return Encoding.UTF8.GetString(buf);
    }

    private static void ReadExactly(Stream stream, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0)
                throw new EndOfStreamException("Local daemon socket closed unexpectedly.");
            offset += read;
        }
    }

    private void SaveDaemonCredentials(int port, string token)
    {
        ISharedPreferences? prefs = _context.GetSharedPreferences(DaemonPrefsName, FileCreationMode.Private);
        prefs?.Edit()
            ?.PutInt(PortPref, port)
            ?.PutString(TokenPref, token)
            ?.Apply();
    }

    private void SaveLastConnectEndpoint(string host, int port)
    {
        ISharedPreferences? prefs = _context.GetSharedPreferences(DaemonPrefsName, FileCreationMode.Private);
        prefs?.Edit()
            ?.PutString(LastConnectHostPref, host)
            ?.PutInt(LastConnectPortPref, port)
            ?.Apply();
    }

    private (int Port, string? Token) LoadDaemonCredentials()
    {
        ISharedPreferences? prefs = _context.GetSharedPreferences(DaemonPrefsName, FileCreationMode.Private);
        return (prefs?.GetInt(PortPref, 0) ?? 0, prefs?.GetString(TokenPref, null));
    }

    private void ClearDaemonCredentials()
    {
        ISharedPreferences? prefs = _context.GetSharedPreferences(DaemonPrefsName, FileCreationMode.Private);
        prefs?.Edit()
            ?.Remove(PortPref)
            ?.Remove(TokenPref)
            ?.Apply();
    }

    private void OnFallbackStatusChanged(object? sender, EventArgs e) => RaiseStatusChanged();

    private void RaiseStatusChanged() => StatusChanged?.Invoke(this, EventArgs.Empty);

    private static bool IsLoopbackTcpAdbListening(int port)
    {
        try
        {
            using var client = new TcpClient();
            IAsyncResult ar = client.BeginConnect(IPAddress.Loopback, port, null, null);
            bool connected = ar.AsyncWaitHandle.WaitOne(200);
            if (!connected)
                return false;
            client.EndConnect(ar);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task<int> TryStartDaemonViaRootAsync(CancellationToken cancellationToken)
    {
        try
        {
            string? apkPath = _context.ApplicationInfo?.PublicSourceDir;
            if (string.IsNullOrWhiteSpace(apkPath))
                return -1;

            int daemonPort = GetFreeLoopbackPort();
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            SaveDaemonCredentials(daemonPort, token);

            string escapedApk = apkPath.Replace("'", "'\\''", StringComparison.Ordinal);
            string cmd =
                $"CLASSPATH='{escapedApk}' setsid app_process /system/bin --nice-name=mgrsgdf_daemon " +
                $"com.mgrsgdf.app.ShellUserService --port={daemonPort} --token={token} >/dev/null 2>&1 </dev/null &";

            using var proc = Java.Lang.Runtime.GetRuntime()?.Exec(new[] { "su", "-c", cmd });
            if (proc == null)
                return -1;

            for (int attempt = 0; attempt < 20; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                int uid = await TryPingDaemonAsync().ConfigureAwait(false);
                if (uid >= 0)
                    return uid;
            }
        }
        catch (Exception)
        {
        }
        return -1;
    }
}
