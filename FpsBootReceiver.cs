using Android.App;
using Android.Content;
using Android.Provider;

namespace MGRSGDF;

[BroadcastReceiver(Enabled = true, Exported = true)]
[IntentFilter(new[]
{
    Intent.ActionBootCompleted,
    Intent.ActionLockedBootCompleted,
    Intent.ActionMyPackageReplaced
})]
public sealed class FpsBootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null)
            return;

        AppBootstrap.EnsureInitialized(context);
        var settings = new AppSettings(context);
        if (!settings.AnyOverlayEnabled || !settings.AutoResumeFpsOnBoot)
            return;

        if (!Settings.CanDrawOverlays(context))
            return;

        FpsOverlayService.StartEnabledIfPermitted(context);
    }
}
