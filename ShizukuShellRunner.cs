using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Com.Mgrsgdf.App;
using ShizukuApi = Rikka.Shizuku.Shizuku;

namespace MGRSGDF;

/// <summary>
/// Optional secondary shell runner fallback backed by an external Shizuku daemon (UID 2000).
/// </summary>
public sealed class ShizukuShellRunner : Java.Lang.Object, IShellRunner, IShellStatusProvider, IBinderDeathRecipient
{
    public const string ShizukuManagerPackage = "moe.shizuku.privileged.api";
    public const string ShizukuPermission = "moe.shizuku.manager.permission.API_V23";
    private const string UserServiceClassName = "com.mgrsgdf.app.ShellUserService";

    private readonly Context _context;
    private readonly Func<string, Task<ShellResult>>? _customCommandExecutor;
    private readonly UserServiceConnection _serviceConnection;
    private readonly BinderReceivedListener _binderReceivedListener;
    private readonly BinderDeadListener _binderDeadListener;
    private readonly PermissionResultListener _permissionResultListener;
    private readonly ShizukuApi.UserServiceArgs _userServiceArgs;
    private readonly object _syncLock = new();

    private IBinder? _userServiceBinder;
    private IShellUserService? _userService;
    private TaskCompletionSource<IShellUserService?>? _pendingBindTcs;
    private TaskCompletionSource<bool>? _pendingBinderArrivalTcs;
    private bool _disposed;

    public event EventHandler? StatusChanged;

    public ShizukuShellRunner(
        Context context,
        Func<string, Task<ShellResult>>? customCommandExecutor = null)
    {
        _context = context.ApplicationContext ?? context;
        _customCommandExecutor = customCommandExecutor;

        _serviceConnection = new UserServiceConnection(this);
        _binderReceivedListener = new BinderReceivedListener(this);
        _binderDeadListener = new BinderDeadListener(this);
        _permissionResultListener = new PermissionResultListener(this);

        var serviceComponent = new ComponentName(_context.PackageName ?? "com.mgrsgdf.app", UserServiceClassName);
        _userServiceArgs = new ShizukuApi.UserServiceArgs(serviceComponent);
        _userServiceArgs.Daemon(false);
        _userServiceArgs.Tag("shell_user_service");
        _userServiceArgs.ProcessNameSuffix("shizuku");
        _userServiceArgs.Version(1);
        _userServiceArgs.Debuggable(false);

        if (_customCommandExecutor == null)
        {
            ShizukuApi.AddBinderReceivedListenerSticky(_binderReceivedListener);
            ShizukuApi.AddBinderDeadListener(_binderDeadListener);
            ShizukuApi.AddRequestPermissionResultListener(_permissionResultListener);
        }
    }

    public async Task<bool> IsAvailableAsync()
    {
        if (_customCommandExecutor != null)
            return true;

        if (!IsShizukuInstalled())
            return false;

        if (!await WaitForShizukuBinderAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false))
            return false;

        if (!HasShizukuPermission())
            return false;

        IShellUserService? service = await EnsureUserServiceBoundAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
        return service != null;
    }

    public async Task<ShellStatusInfo> GetStatusAsync()
    {
        if (_customCommandExecutor != null)
        {
            return new ShellStatusInfo(
                ShizukuAvailabilityState.Available,
                true,
                "Privileged Shell Bridge Connected",
                "Executing commands via attached UID 2000 shell executor.");
        }

        if (!IsShizukuInstalled())
        {
            return new ShellStatusInfo(
                ShizukuAvailabilityState.ShizukuNotInstalled,
                false,
                "Shizuku Not Installed",
                "Optional external Shizuku is not installed.");
        }

        if (!ShizukuApi.PingBinder())
        {
            return new ShellStatusInfo(
                ShizukuAvailabilityState.ShizukuServiceNotRunning,
                false,
                "Shizuku Service Not Running",
                "External Shizuku daemon is stopped.");
        }

        if (!HasShizukuPermission())
        {
            return new ShellStatusInfo(
                ShizukuAvailabilityState.PermissionRequired,
                false,
                "Shizuku Permission Needed",
                "Authorize MGRSGDF in Shizuku if using fallback mode.");
        }

        IShellUserService? service = GetAliveUserService();
        if (service == null)
        {
            service = await EnsureUserServiceBoundAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }

        if (service == null)
        {
            return new ShellStatusInfo(
                ShizukuAvailabilityState.BindingRequired,
                false,
                "Shizuku Binding Pending",
                "External Shizuku UserService did not connect yet.");
        }

        return new ShellStatusInfo(
            ShizukuAvailabilityState.Available,
            true,
            $"Shizuku UID {ShizukuApi.Uid} Fallback Ready",
            $"Connected to external Shizuku v{ShizukuApi.Version}.");
    }

    public async Task<ShellResult> RunCommandAsync(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return new ShellResult(-1, string.Empty, string.Empty, "Shell command cannot be empty.");

        if (_customCommandExecutor != null)
            return await _customCommandExecutor(command).ConfigureAwait(false);

        if (!IsShizukuInstalled() || !await WaitForShizukuBinderAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false))
            return new ShellResult(-1, string.Empty, string.Empty, "Shizuku service is not running.");

        if (!HasShizukuPermission())
            return new ShellResult(-1, string.Empty, string.Empty, "Shizuku permission has not been granted.");

        IShellUserService? service = await EnsureUserServiceBoundAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        if (service == null)
            return new ShellResult(-1, string.Empty, string.Empty, "Failed to bind Shizuku ShellUserService.");

        return await Task.Run(() => ExecuteOnUserService(service, command)).ConfigureAwait(false);
    }

    public async Task<bool> RequestPermissionOrOpenManagerAsync(Activity activity, int requestCode)
    {
        if (!IsShizukuInstalled() || !ShizukuApi.PingBinder())
            return false;

        if (!HasShizukuPermission())
        {
            if (ShizukuApi.IsPreV11)
                activity.RequestPermissions(new[] { ShizukuPermission }, requestCode);
            else
                ShizukuApi.RequestPermission(requestCode);
            return false;
        }

        IShellUserService? service = await EnsureUserServiceBoundAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
        return service != null;
    }

    public bool OpenShizukuManager(Activity activity)
    {
        PackageManager? pm = _context.PackageManager;
        Intent? launchIntent = pm?.GetLaunchIntentForPackage(ShizukuManagerPackage);
        if (launchIntent == null)
            return false;

        launchIntent.AddFlags(ActivityFlags.NewTask);
        activity.StartActivity(launchIntent);
        return true;
    }

    public void BinderDied()
    {
        InvalidateUserService();
        RaiseStatusChanged();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;

            if (_customCommandExecutor == null)
            {
                try
                {
                    ShizukuApi.RemoveBinderReceivedListener(_binderReceivedListener);
                    ShizukuApi.RemoveBinderDeadListener(_binderDeadListener);
                    ShizukuApi.RemoveRequestPermissionResultListener(_permissionResultListener);
                    if (ShizukuApi.PingBinder())
                        ShizukuApi.UnbindUserService(_userServiceArgs, _serviceConnection, true);
                }
                catch (Exception)
                {
                    // Ignore teardown errors when Shizuku binder is dead.
                }
            }

            InvalidateUserService();
            _serviceConnection.Dispose();
            _binderReceivedListener.Dispose();
            _binderDeadListener.Dispose();
            _permissionResultListener.Dispose();
        }

        base.Dispose(disposing);
    }

    private bool IsShizukuInstalled()
    {
        try
        {
            return PackageManagerHelper.GetPackageInfo(_context, ShizukuManagerPackage) != null;
        }
        catch (PackageManager.NameNotFoundException)
        {
            return false;
        }
    }

    private bool HasShizukuPermission()
    {
        if (!ShizukuApi.PingBinder())
            return false;

        return ShizukuApi.IsPreV11
            ? _context.CheckSelfPermission(ShizukuPermission) == Permission.Granted
            : ShizukuApi.CheckSelfPermission() == (int)Permission.Granted;
    }

    private async Task<bool> WaitForShizukuBinderAsync(TimeSpan timeout)
    {
        if (ShizukuApi.PingBinder())
            return true;

        TaskCompletionSource<bool> tcs;
        lock (_syncLock)
        {
            if (ShizukuApi.PingBinder())
                return true;

            _pendingBinderArrivalTcs ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            tcs = _pendingBinderArrivalTcs;
        }

        Task completed = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
        return completed == tcs.Task && await tcs.Task.ConfigureAwait(false) && ShizukuApi.PingBinder();
    }

    private IShellUserService? GetAliveUserService()
    {
        lock (_syncLock)
        {
            if (_userService != null && _userServiceBinder != null && _userServiceBinder.IsBinderAlive)
                return _userService;

            DetachUserServiceLocked();
            return null;
        }
    }

    private async Task<IShellUserService?> EnsureUserServiceBoundAsync(TimeSpan timeout)
    {
        IShellUserService? existing = GetAliveUserService();
        if (existing != null)
            return existing;

        if (!ShizukuApi.PingBinder() || !HasShizukuPermission())
            return null;

        TaskCompletionSource<IShellUserService?> tcs;
        bool shouldInitiateBind = false;

        lock (_syncLock)
        {
            if (_userService != null && _userServiceBinder != null && _userServiceBinder.IsBinderAlive)
                return _userService;

            if (_pendingBindTcs == null || _pendingBindTcs.Task.IsCompleted)
            {
                _pendingBindTcs = new TaskCompletionSource<IShellUserService?>(TaskCreationOptions.RunContinuationsAsynchronously);
                shouldInitiateBind = true;
            }
            tcs = _pendingBindTcs;
        }

        if (shouldInitiateBind)
        {
            try
            {
                ShizukuApi.BindUserService(_userServiceArgs, _serviceConnection);
            }
            catch (Exception)
            {
                tcs.TrySetResult(null);
                return null;
            }
        }

        Task completed = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
        return completed == tcs.Task ? await tcs.Task.ConfigureAwait(false) : GetAliveUserService();
    }

    private ShellResult ExecuteOnUserService(IShellUserService service, string command)
    {
        try
        {
            string[]? response = service.RunCommand(command);
            if (response == null || response.Length < 3)
                return new ShellResult(-1, string.Empty, string.Empty, "Invalid response from Shizuku ShellUserService.");

            int exitCode = int.TryParse(response[0], out int parsedCode) ? parsedCode : -1;
            return new ShellResult(exitCode, response[1] ?? string.Empty, response[2] ?? string.Empty);
        }
        catch (DeadObjectException)
        {
            InvalidateUserService();
            return new ShellResult(-1, string.Empty, string.Empty, "Shizuku ShellUserService binder died; please retry.");
        }
        catch (RemoteException ex)
        {
            InvalidateUserService();
            return new ShellResult(-1, string.Empty, string.Empty, $"Shizuku IPC error: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new ShellResult(-1, string.Empty, string.Empty, $"Shizuku execution error: {ex.Message}");
        }
    }

    private void OnUserServiceConnected(IBinder? binder)
    {
        IShellUserService? resolved = null;
        TaskCompletionSource<IShellUserService?>? pending;

        lock (_syncLock)
        {
            DetachUserServiceLocked();
            if (binder != null && binder.IsBinderAlive)
            {
                try
                {
                    binder.LinkToDeath(this, 0);
                    resolved = IShellUserServiceStub.AsInterface(binder);
                    _userServiceBinder = binder;
                    _userService = resolved;
                }
                catch (RemoteException)
                {
                    DetachUserServiceLocked();
                    resolved = null;
                }
            }

            pending = _pendingBindTcs;
            _pendingBindTcs = null;
        }

        pending?.TrySetResult(resolved);
        RaiseStatusChanged();
    }

    private void InvalidateUserService()
    {
        TaskCompletionSource<IShellUserService?>? pending;
        lock (_syncLock)
        {
            DetachUserServiceLocked();
            pending = _pendingBindTcs;
            _pendingBindTcs = null;
        }
        pending?.TrySetResult(null);
    }

    private void DetachUserServiceLocked()
    {
        if (_userServiceBinder != null)
        {
            try
            {
                _userServiceBinder.UnlinkToDeath(this, 0);
            }
            catch (Exception)
            {
            }
        }
        _userServiceBinder = null;
        _userService = null;
    }

    private void HandleBinderReceived()
    {
        TaskCompletionSource<bool>? arrivalTcs;
        lock (_syncLock)
        {
            arrivalTcs = _pendingBinderArrivalTcs;
            _pendingBinderArrivalTcs = null;
        }
        arrivalTcs?.TrySetResult(true);
        RaiseStatusChanged();
    }

    private void HandleBinderDead()
    {
        TaskCompletionSource<bool>? arrivalTcs;
        lock (_syncLock)
        {
            arrivalTcs = _pendingBinderArrivalTcs;
            _pendingBinderArrivalTcs = null;
        }
        arrivalTcs?.TrySetResult(false);
        InvalidateUserService();
        RaiseStatusChanged();
    }

    private void HandlePermissionResult(int grantResult)
    {
        if (grantResult == (int)Permission.Granted)
            _ = EnsureUserServiceBoundAsync(TimeSpan.FromSeconds(4));
        RaiseStatusChanged();
    }

    private void RaiseStatusChanged() => StatusChanged?.Invoke(this, EventArgs.Empty);

    private sealed class UserServiceConnection : Java.Lang.Object, IServiceConnection
    {
        private readonly ShizukuShellRunner _owner;
        public UserServiceConnection(ShizukuShellRunner owner) => _owner = owner;
        public void OnServiceConnected(ComponentName? name, IBinder? service) => _owner.OnUserServiceConnected(service);
        public void OnServiceDisconnected(ComponentName? name) { _owner.InvalidateUserService(); _owner.RaiseStatusChanged(); }
    }

    private sealed class BinderReceivedListener : Java.Lang.Object, ShizukuApi.IOnBinderReceivedListener
    {
        private readonly ShizukuShellRunner _owner;
        public BinderReceivedListener(ShizukuShellRunner owner) => _owner = owner;
        public void OnBinderReceived() => _owner.HandleBinderReceived();
    }

    private sealed class BinderDeadListener : Java.Lang.Object, ShizukuApi.IOnBinderDeadListener
    {
        private readonly ShizukuShellRunner _owner;
        public BinderDeadListener(ShizukuShellRunner owner) => _owner = owner;
        public void OnBinderDead() => _owner.HandleBinderDead();
    }

    private sealed class PermissionResultListener : Java.Lang.Object, ShizukuApi.IOnRequestPermissionResultListener
    {
        private readonly ShizukuShellRunner _owner;
        public PermissionResultListener(ShizukuShellRunner owner) => _owner = owner;
        public void OnRequestPermissionResult(int requestCode, int grantResult) => _owner.HandlePermissionResult(grantResult);
    }
}
