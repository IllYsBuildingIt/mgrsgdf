using System.Net;
using Android.Content;
using Android.Net.Nsd;
using Android.Net.Wifi;
using Android.OS;

namespace MGRSGDF.Adb;

public sealed record AdbServiceEndpoint(string ServiceName, string Host, int Port);

/// <summary>
/// Discovers Android Wireless Debugging mDNS endpoints (_adb-tls-pairing._tcp and _adb-tls-connect._tcp)
/// using Android NsdManager with API 34+ ServiceInfoCallback and pre-API 34 ResolveListener support.
/// </summary>
public sealed class AdbNsdDiscovery : IDisposable
{
    public const string PairingServiceType = "_adb-tls-pairing._tcp";
    public const string ConnectServiceType = "_adb-tls-connect._tcp";

    private readonly Context _context;
    private readonly NsdManager _nsdManager;
    private readonly WifiManager? _wifiManager;
    private readonly object _syncLock = new();

    private WifiManager.MulticastLock? _multicastLock;
    private DiscoveryListenerImpl? _activeDiscovery;
    private readonly List<DiscoveryListenerImpl> _stoppingDiscoveries = new();
    private readonly List<ServiceCallback> _serviceInfoCallbacks = new();
    private bool _disposed;

    public AdbNsdDiscovery(Context context)
    {
        _context = context.ApplicationContext ?? context;
        _nsdManager = (_context.GetSystemService(Context.NsdService) as NsdManager)
            ?? throw new InvalidOperationException("Android NsdManager is unavailable.");
        _wifiManager = _context.GetSystemService(Context.WifiService) as WifiManager;
    }

    public async Task<AdbServiceEndpoint?> DiscoverFirstAsync(
        string serviceType,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<AdbServiceEndpoint?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linkedCts.CancelAfter(timeout);

        void OnResolved(AdbServiceEndpoint endpoint) => tcs.TrySetResult(endpoint);

        StartDiscovery(serviceType, OnResolved);
        try
        {
            using CancellationTokenRegistration reg = linkedCts.Token.Register(() => tcs.TrySetResult(null));
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            StopDiscovery();
        }
    }

    public void StartDiscovery(
        string serviceType,
        Action<AdbServiceEndpoint> onEndpointResolved,
        Action<string>? onEndpointLost = null,
        Action<string>? onDiscoveryFailed = null)
    {
        StopDiscovery();
        AcquireMulticastLock();

        var listener = new DiscoveryListenerImpl(this, onEndpointResolved, onEndpointLost, onDiscoveryFailed);
        lock (_syncLock)
        {
            _activeDiscovery = listener;
        }

        _nsdManager.DiscoverServices(serviceType, NsdProtocol.DnsSd, listener);
    }

    public void StopDiscovery()
    {
        DiscoveryListenerImpl? toStop;
        lock (_syncLock)
        {
            toStop = _activeDiscovery;
            _activeDiscovery = null;
        }

        if (toStop != null)
        {
            // NsdManager delivers OnDiscoveryStopped asynchronously. Keep the listener
            // strongly referenced until then so its managed peer cannot be collected
            // while Java still holds the callback wrapper.
            lock (_syncLock)
            {
                _stoppingDiscoveries.Add(toStop);
            }

            try
            {
                _nsdManager.StopServiceDiscovery(toStop);
            }
            catch (Exception)
            {
                // Ignore if discovery already stopped or failed to start, and release
                // the listener because no OnDiscoveryStopped callback will arrive.
                lock (_syncLock)
                {
                    _stoppingDiscoveries.Remove(toStop);
                }
            }
        }

        UnregisterServiceInfoCallbacks();
        ReleaseMulticastLock();
    }

    private void UnregisterServiceInfoCallbacks()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(34))
            return;

        List<ServiceCallback> pending = new();
        lock (_syncLock)
        {
            foreach (ServiceCallback callback in _serviceInfoCallbacks)
            {
                if (callback.MarkUnregisterRequested())
                    pending.Add(callback);
            }
        }

        foreach (ServiceCallback callback in pending)
        {
            try
            {
                // Do not dispose here. NsdManager invokes OnServiceInfoCallbackUnregistered
                // asynchronously; disposing now leaves Java without a managed peer and
                // crashes when that callback is dispatched. The callback disposes itself.
                callback.Unregister(_nsdManager);
            }
            catch (Exception)
            {
                // Unregistration failed, so no callback will be delivered. Release it now.
                lock (_syncLock)
                {
                    _serviceInfoCallbacks.Remove(callback);
                }
                callback.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            StopDiscovery();
        }
    }

    private void ResolveDiscoveredService(
        NsdServiceInfo serviceInfo,
        Action<AdbServiceEndpoint> onResolved,
        Action<string>? onLost)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            var callback = new ServiceInfoCallbackImpl(this, serviceInfo.ServiceName, onResolved, onLost);
            lock (_syncLock)
            {
                _serviceInfoCallbacks.Add(callback);
            }

            var mainExecutor = _context.MainExecutor;
            if (mainExecutor == null)
            {
                lock (_syncLock)
                {
                    _serviceInfoCallbacks.Remove(callback);
                }
                callback.Dispose();
                return;
            }

            try
            {
                _nsdManager.RegisterServiceInfoCallback(serviceInfo, mainExecutor, callback);
            }
            catch (Exception)
            {
                lock (_syncLock)
                {
                    _serviceInfoCallbacks.Remove(callback);
                }
                callback.Dispose();
            }
        }
        else
        {
            ResolveLegacy(serviceInfo, onResolved);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private void ResolveLegacy(NsdServiceInfo serviceInfo, Action<AdbServiceEndpoint> onResolved)
    {
#pragma warning disable CS0618
        _nsdManager.ResolveService(serviceInfo, new LegacyResolveListener(onResolved));
#pragma warning restore CS0618
    }

    private static string? SelectBestHostAddress(NsdServiceInfo info)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            IList<Java.Net.InetAddress>? addresses = info.HostAddresses;
            if (addresses != null && addresses.Count > 0)
            {
                string? ipv4 = addresses
                    .OfType<Java.Net.Inet4Address>()
                    .Select(a => a.HostAddress)
                    .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                if (!string.IsNullOrWhiteSpace(ipv4))
                    return ipv4;

                string? any = addresses
                    .Select(a => a.HostAddress)
                    .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                if (!string.IsNullOrWhiteSpace(any))
                    return any;
            }
        }

        return GetLegacyHostAddress(info);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private static string? GetLegacyHostAddress(NsdServiceInfo info)
    {
#pragma warning disable CS0618
        return info.Host?.HostAddress;
#pragma warning restore CS0618
    }

    private void AcquireMulticastLock()
    {
        if (_wifiManager == null)
            return;

        try
        {
            _multicastLock ??= _wifiManager.CreateMulticastLock("MGRSGDF_ADB_NSD");
            if (_multicastLock != null && !_multicastLock.IsHeld)
            {
                _multicastLock.SetReferenceCounted(false);
                _multicastLock.Acquire();
            }
        }
        catch (Exception)
        {
            // Multicast lock may be restricted on some devices; NSD can still succeed without it.
        }
    }

    private void ReleaseMulticastLock()
    {
        try
        {
            if (_multicastLock != null && _multicastLock.IsHeld)
                _multicastLock.Release();
        }
        catch (Exception)
        {
            // Ignore lock release failures.
        }
    }

    private sealed class DiscoveryListenerImpl : Java.Lang.Object, NsdManager.IDiscoveryListener
    {
        private readonly AdbNsdDiscovery _owner;
        private readonly Action<AdbServiceEndpoint> _onResolved;
        private readonly Action<string>? _onLost;
        private readonly Action<string>? _onFailed;

        public DiscoveryListenerImpl(
            AdbNsdDiscovery owner,
            Action<AdbServiceEndpoint> onResolved,
            Action<string>? onLost,
            Action<string>? onFailed)
        {
            _owner = owner;
            _onResolved = onResolved;
            _onLost = onLost;
            _onFailed = onFailed;
        }

        public void OnDiscoveryStarted(string? serviceType) { }

        public void OnDiscoveryStopped(string? serviceType)
        {
            lock (_owner._syncLock)
            {
                _owner._stoppingDiscoveries.Remove(this);
            }
        }
        public void OnStartDiscoveryFailed(string? serviceType, NsdFailure errorCode)
            => _onFailed?.Invoke($"mDNS start failed ({errorCode})");
        public void OnStopDiscoveryFailed(string? serviceType, NsdFailure errorCode) { }

        public void OnServiceFound(NsdServiceInfo? serviceInfo)
        {
            if (serviceInfo != null)
            {
                _owner.ResolveDiscoveredService(serviceInfo, _onResolved, _onLost);
            }
        }

        public void OnServiceLost(NsdServiceInfo? serviceInfo)
        {
            if (!string.IsNullOrWhiteSpace(serviceInfo?.ServiceName))
            {
                _onLost?.Invoke(serviceInfo.ServiceName);
            }
        }
    }

    /// <summary>
    /// Platform-neutral handle to a service info callback so the API 34 callback type can
    /// be tracked from code that also runs on older Android versions.
    /// </summary>
    private abstract class ServiceCallback : Java.Lang.Object
    {
        public abstract bool MarkUnregisterRequested();
        public abstract void Unregister(NsdManager manager);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android34.0")]
    private sealed class ServiceInfoCallbackImpl : ServiceCallback, NsdManager.IServiceInfoCallback
    {
        private readonly AdbNsdDiscovery _owner;
        private string? _lastServiceName;
        private readonly Action<AdbServiceEndpoint> _onResolved;
        private readonly Action<string>? _onLost;
        private int _released;
        private bool _unregisterRequested;

        public ServiceInfoCallbackImpl(
            AdbNsdDiscovery owner,
            string? initialServiceName,
            Action<AdbServiceEndpoint> onResolved,
            Action<string>? onLost)
        {
            _owner = owner;
            _lastServiceName = initialServiceName;
            _onResolved = onResolved;
            _onLost = onLost;
        }

        public override bool MarkUnregisterRequested()
        {
            if (_unregisterRequested)
                return false;

            _unregisterRequested = true;
            return true;
        }

        public override void Unregister(NsdManager manager)
            => manager.UnregisterServiceInfoCallback(this);

        public void OnServiceInfoCallbackRegistrationFailed(NsdFailure errorCode) => Release();

        public void OnServiceInfoCallbackUnregistered() => Release();

        private void Release()
        {
            if (System.Threading.Interlocked.Exchange(ref _released, 1) != 0)
                return;

            lock (_owner._syncLock)
            {
                _owner._serviceInfoCallbacks.Remove(this);
            }

            Dispose();
        }

        public void OnServiceLost()
        {
            if (!string.IsNullOrWhiteSpace(_lastServiceName))
            {
                _onLost?.Invoke(_lastServiceName);
            }
        }

        public void OnServiceUpdated(NsdServiceInfo serviceInfo)
        {
            if (!string.IsNullOrWhiteSpace(serviceInfo.ServiceName))
                _lastServiceName = serviceInfo.ServiceName;

            string? host = SelectBestHostAddress(serviceInfo);
            int port = serviceInfo.Port;
            if (!string.IsNullOrWhiteSpace(host) && port > 0)
            {
                _onResolved(new AdbServiceEndpoint(serviceInfo.ServiceName ?? "adb", host, port));
            }
        }
    }

    private sealed class LegacyResolveListener : Java.Lang.Object, NsdManager.IResolveListener
    {
        private readonly Action<AdbServiceEndpoint> _onResolved;

        public LegacyResolveListener(Action<AdbServiceEndpoint> onResolved)
        {
            _onResolved = onResolved;
        }

        public void OnResolveFailed(NsdServiceInfo? serviceInfo, NsdFailure errorCode) { }

        public void OnServiceResolved(NsdServiceInfo? serviceInfo)
        {
            if (serviceInfo == null)
                return;

            string? host = SelectBestHostAddress(serviceInfo);
            int port = serviceInfo.Port;
            if (!string.IsNullOrWhiteSpace(host) && port > 0)
            {
                _onResolved(new AdbServiceEndpoint(serviceInfo.ServiceName ?? "adb", host, port));
            }
        }
    }
}
