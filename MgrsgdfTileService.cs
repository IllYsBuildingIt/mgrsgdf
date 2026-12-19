using Android.App;
using Android.Content;
using Android.Service.QuickSettings;
using MGRSGDF.Adb;

namespace MGRSGDF;

[Service(
    Label = "MGRSGDF Boost",
    Icon = "@drawable/ic_bolt_24",
    Permission = Android.Manifest.Permission.BindQuickSettingsTile,
    Exported = true)]
[IntentFilter(new[] { ActionQsTile })]
public sealed class MgrsgdfTileService : TileService
{
    public override void OnStartListening()
    {
        base.OnStartListening();
        UpdateTileState();
    }

    public override void OnClick()
    {
        base.OnClick();
        _ = HandleClickAsync();
    }

    private async Task HandleClickAsync()
    {
        var settings = new AppSettings(this);
        using var runner = new AdbShellRunner(this, settings);
        var freezeManager = new FreezeManager(this, runner, settings);
        var profiles = new GameProfileManager(this, settings);

        FreezeSessionState? session = freezeManager.GetSavedSessionState();
        if (session != null && session.FrozenPackages.Count > 0)
        {
            if (!await runner.IsAvailableAsync().ConfigureAwait(false))
            {
                OpenMainApp();
                return;
            }

            RestoreOperationResult restore = await freezeManager.UnfreezeAndRestoreAsync().ConfigureAwait(false);
            await profiles.RestoreTuningAsync(runner).ConfigureAwait(false);
            MgrsgdfEventLog.Log("Tile", restore.Summary, restore.Succeeded ? EventLogLevel.Info : EventLogLevel.Warn, toastIfEnabled: true);
            UpdateTileState();
            return;
        }

        string? primaryGame = settings.PrimaryTargetGame;
        HashSet<string> selected = settings.GetSelectedFreezePackages();
        if (string.IsNullOrWhiteSpace(primaryGame) ||
            selected.Count == 0 ||
            !await runner.IsAvailableAsync().ConfigureAwait(false))
        {
            OpenMainApp();
            return;
        }

        GameProfile? profile = profiles.GetProfile(primaryGame);
        if (profile != null)
        {
            await profiles.ApplyProfileAsync(profile, runner).ConfigureAwait(false);
        }

        FreezeOperationResult freeze = await freezeManager.FreezeSelectedAppsAsync(selected).ConfigureAwait(false);
        MgrsgdfEventLog.Log("Tile", freeze.Summary, freeze.Succeeded ? EventLogLevel.Info : EventLogLevel.Warn, toastIfEnabled: true);
        UpdateTileState();

        if (freeze.Succeeded && settings.LaunchTargetGameOnBoost)
        {
            LauncherHelper.LaunchApp(this, primaryGame);
        }
    }

    private void UpdateTileState()
    {
        Tile? tile = QsTile;
        if (tile == null)
            return;

        var settings = new AppSettings(this);
        using var runner = new AdbShellRunner(this, settings);
        var freezeManager = new FreezeManager(this, runner, settings);
        FreezeSessionState? session = freezeManager.GetSavedSessionState();
        bool active = session != null && session.FrozenPackages.Count > 0;

        tile.State = active ? TileState.Active : TileState.Inactive;
        tile.Label = active ? $"Boosted ({session!.FrozenPackages.Count})" : "MGRSGDF Boost";
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            tile.Subtitle = active ? "Tap to unfreeze" : "Tap to boost";
        }
        tile.UpdateTile();
    }

    private void OpenMainApp()
    {
        var intent = new Intent(this, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop);
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            PendingIntent? pending = PendingIntent.GetActivity(
                this,
                0,
                intent,
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
            if (pending != null)
                StartActivityAndCollapse(pending);
        }
        else
        {
            StartActivityLegacy(intent);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private void StartActivityLegacy(Intent intent)
    {
#pragma warning disable CS0618
        StartActivityAndCollapse(intent);
#pragma warning restore CS0618
    }
}
