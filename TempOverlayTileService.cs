using Android.App;
using Android.Content;
using Android.Provider;
using Android.Service.QuickSettings;

namespace MGRSGDF;

[Service(
    Label = "Temp Overlay",
    Icon = "@drawable/ic_thermostat_24",
    Permission = Android.Manifest.Permission.BindQuickSettingsTile,
    Exported = true)]
[IntentFilter(new[] { ActionQsTile })]
public sealed class TempOverlayTileService : TileService
{
    public override void OnStartListening()
    {
        base.OnStartListening();
        UpdateTileState();
    }

    public override void OnClick()
    {
        base.OnClick();
        if (FpsOverlayService.IsTempRunning)
        {
            FpsOverlayService.StopTemp(this);
            MgrsgdfEventLog.Log("Tile", "Temp overlay turned OFF via Quick Settings", toastIfEnabled: true);
        }
        else if (Settings.CanDrawOverlays(this))
        {
            FpsOverlayService.StartTempIfPermitted(this);
            MgrsgdfEventLog.Log("Tile", "Temp overlay turned ON via Quick Settings", toastIfEnabled: true);
        }
        else
        {
            var intent = new Intent(this, typeof(MainActivity));
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop);
            if (OperatingSystem.IsAndroidVersionAtLeast(34))
            {
                PendingIntent? pending = PendingIntent.GetActivity(
                    this,
                    2,
                    intent,
                    PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
                if (pending != null)
                    StartActivityAndCollapse(pending);
            }
            else
            {
                StartActivityLegacy(intent);
            }
            return;
        }

        UpdateTileState();
    }

    private void UpdateTileState()
    {
        Tile? tile = QsTile;
        if (tile == null)
            return;

        bool running = FpsOverlayService.IsTempRunning;
        tile.State = running ? TileState.Active : TileState.Inactive;
        tile.Label = "Temp Overlay";
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            tile.Subtitle = running ? "Running" : "Off";
        }
        tile.UpdateTile();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private void StartActivityLegacy(Intent intent)
    {
#pragma warning disable CS0618
        StartActivityAndCollapse(intent);
#pragma warning restore CS0618
    }
}
