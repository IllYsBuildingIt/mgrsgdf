using Android.App;

namespace MGRSGDF;

public sealed record ShellResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    string? FailureReason = null)
{
    public bool IsSuccess => ExitCode == 0 && string.IsNullOrEmpty(FailureReason);

    public string GetDiagnosticSummary()
    {
        if (!string.IsNullOrWhiteSpace(FailureReason))
            return FailureReason;
        if (!string.IsNullOrWhiteSpace(StandardError))
            return StandardError.Trim();
        if (!string.IsNullOrWhiteSpace(StandardOutput))
            return StandardOutput.Trim();
        return $"Exit code {ExitCode}";
    }
}

public enum ShizukuAvailabilityState
{
    Available,
    ShizukuNotInstalled,
    PermissionRequired,
    ShizukuServiceNotRunning,
    BindingRequired
}

public sealed record ShellStatusInfo(
    ShizukuAvailabilityState State,
    bool IsAvailable,
    string Summary,
    string Details);

public interface IShellRunner
{
    Task<ShellResult> RunCommandAsync(string command);
    Task<bool> IsAvailableAsync();
}

public interface IShellStatusProvider
{
    Task<ShellStatusInfo> GetStatusAsync();
    Task<bool> RequestPermissionOrOpenManagerAsync(Activity activity, int requestCode);
    bool OpenShizukuManager(Activity activity);
}
