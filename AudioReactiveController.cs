using Android.Content;
using Android.Media;
using Android.OS;
using Android.Runtime;

namespace MGRSGDF;

/// <summary>
/// Monitors active Android audio playback (no microphone permission needed) and dynamically
/// applies UID 2000 performance hints when audio/game sound is active.
/// Note: Direct CPU scaling_governor sysfs writes usually require root on enforcing SELinux;
/// attempts are logged honestly when rejected by the kernel.
/// </summary>
public sealed class AudioReactiveController : IDisposable
{
    private readonly Context _context;
    private readonly AppSettings _settings;
    private readonly IShellRunner _shellRunner;
    private readonly AudioManager? _audioManager;
    private readonly PlaybackCallback? _callback;
    private readonly Handler _handler = new(Looper.MainLooper!);

    private bool _isListening;
    private bool _boostActive;
    private bool _disposed;
    private Action? _pendingRelease;

    public bool IsBoostActive => _boostActive;
    public event EventHandler<bool>? BoostStateChanged;

    public AudioReactiveController(Context context, AppSettings settings, IShellRunner shellRunner)
    {
        _context = context.ApplicationContext ?? context;
        _settings = settings;
        _shellRunner = shellRunner;
        _audioManager = _context.GetSystemService(Context.AudioService)?.JavaCast<AudioManager>();
        _callback = new PlaybackCallback(OnPlaybackChanged);
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed)
            return;

        if (enabled && !_isListening && _audioManager != null && _callback != null)
        {
            try
            {
                _audioManager.RegisterAudioPlaybackCallback(_callback, _handler);
                _isListening = true;
                MgrsgdfEventLog.Log("Audio", "Audio-reactive performance monitor started");
                OnPlaybackChanged(_audioManager.ActivePlaybackConfigurations);
            }
            catch (Exception ex)
            {
                MgrsgdfEventLog.Log("Audio", $"Could not register playback callback: {ex.Message}", EventLogLevel.Warn);
            }
        }
        else if (!enabled && _isListening)
        {
            StopListening();
        }
    }

    private void StopListening()
    {
        CancelPendingRelease();
        if (_audioManager != null && _callback != null && _isListening)
        {
            try
            {
                _audioManager.UnregisterAudioPlaybackCallback(_callback);
            }
            catch (Exception)
            {
            }
        }
        _isListening = false;

        if (_boostActive)
        {
            _ = ReleaseBoostAsync();
        }
        MgrsgdfEventLog.Log("Audio", "Audio-reactive performance monitor stopped");
    }

    private void OnPlaybackChanged(IList<AudioPlaybackConfiguration>? configs)
    {
        if (!_settings.AudioReactiveEnabled || _disposed)
            return;

        bool audioPlaying = (configs != null && configs.Count > 0) || (_audioManager?.IsMusicActive == true);
        if (audioPlaying)
        {
            CancelPendingRelease();
            if (!_boostActive)
            {
                _ = ApplyBoostAsync();
            }
        }
        else if (_boostActive && _pendingRelease == null)
        {
            // Debounce silence for 3 seconds so brief menu/SFX pauses don't thrash ADB.
            _pendingRelease = () =>
            {
                _pendingRelease = null;
                if (_boostActive && _audioManager?.IsMusicActive != true)
                {
                    _ = ReleaseBoostAsync();
                }
            };
            _handler.PostDelayed(_pendingRelease, 3000);
        }
    }

    private void CancelPendingRelease()
    {
        if (_pendingRelease != null)
        {
            _handler.RemoveCallbacks(_pendingRelease);
            _pendingRelease = null;
        }
    }

    private async Task ApplyBoostAsync()
    {
        _boostActive = true;
        BoostStateChanged?.Invoke(this, true);

        if (!await _shellRunner.IsAvailableAsync().ConfigureAwait(false))
        {
            MgrsgdfEventLog.Log("Audio", "Audio detected, but shell engine is offline", EventLogLevel.Warn);
            return;
        }

        ShellResult perfRes = await _shellRunner
            .RunCommandAsync("cmd power set-fixed-performance-mode-enabled true")
            .ConfigureAwait(false);
        MgrsgdfEventLog.Log(
            "Audio",
            perfRes.IsSuccess
                ? "Audio active: enabled fixed-performance mode"
                : $"Audio active: fixed-performance mode unsupported ({perfRes.GetDiagnosticSummary()})",
            perfRes.IsSuccess ? EventLogLevel.Info : EventLogLevel.Warn,
            toastIfEnabled: perfRes.IsSuccess);

        if (_settings.AudioReactiveAttemptGovernor)
        {
            ShellResult govRes = await _shellRunner
                .RunCommandAsync("echo performance > /sys/devices/system/cpu/cpu0/cpufreq/scaling_governor")
                .ConfigureAwait(false);

            MgrsgdfEventLog.Log(
                "Audio",
                govRes.IsSuccess
                    ? "CPU0 scaling_governor switched to performance"
                    : "CPU governor write denied (requires root / permissive SELinux on this device)",
                govRes.IsSuccess ? EventLogLevel.Info : EventLogLevel.Warn);
        }
    }

    private async Task ReleaseBoostAsync()
    {
        _boostActive = false;
        BoostStateChanged?.Invoke(this, false);

        if (!await _shellRunner.IsAvailableAsync().ConfigureAwait(false))
            return;

        _ = await _shellRunner
            .RunCommandAsync("cmd power set-fixed-performance-mode-enabled false")
            .ConfigureAwait(false);

        if (_settings.AudioReactiveAttemptGovernor)
        {
            _ = await _shellRunner
                .RunCommandAsync("echo schedutil > /sys/devices/system/cpu/cpu0/cpufreq/scaling_governor")
                .ConfigureAwait(false);
        }

        MgrsgdfEventLog.Log("Audio", "Audio idle: restored normal power mode", toastIfEnabled: true);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopListening();
        _callback?.Dispose();
    }

    private sealed class PlaybackCallback : AudioManager.AudioPlaybackCallback
    {
        private readonly Action<IList<AudioPlaybackConfiguration>?> _onChanged;

        public PlaybackCallback(Action<IList<AudioPlaybackConfiguration>?> onChanged)
        {
            _onChanged = onChanged;
        }

        public override void OnPlaybackConfigChanged(IList<AudioPlaybackConfiguration>? configs)
            => _onChanged(configs);
    }
}
