using System.Text.Json.Serialization;

namespace MGRSGDF;

public sealed record LaunchableAppInfo(
    string PackageName,
    string DisplayName,
    bool IsGame,
    bool IsSystemApp);

public sealed record FreezableAppInfo(
    string PackageName,
    string DisplayName,
    bool IsUpdatedSystemApp,
    bool HasLaunchIntent,
    bool IsCurrentlyEnabled);

public sealed record DrawerAppInfo(
    string PackageName,
    string DisplayName,
    bool IsGame,
    bool IsEnabled,
    bool IsTempUnfrozen,
    bool IsProtected);

public sealed class FreezeSessionState
{
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string RawEnabledAccessibilityServices { get; set; } = string.Empty;
    public List<string> SavedAccessibilityServices { get; set; } = new();
    public List<string> FrozenPackages { get; set; } = new();
}

public sealed record PackageCommandFailure(string PackageName, string Error);

public sealed record FreezeOperationResult(
    bool Succeeded,
    IReadOnlyList<string> FrozenPackages,
    IReadOnlyList<string> SkippedProtectedPackages,
    IReadOnlyList<PackageCommandFailure> Failures,
    string Summary);

public sealed record RestoreOperationResult(
    bool Succeeded,
    IReadOnlyList<string> RestoredPackages,
    IReadOnlyList<PackageCommandFailure> Failures,
    bool AccessibilityRestored,
    int RestoredAccessibilityServiceCount,
    string Summary);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(FreezeSessionState))]
internal sealed partial class FreezeJsonContext : JsonSerializerContext
{
}
