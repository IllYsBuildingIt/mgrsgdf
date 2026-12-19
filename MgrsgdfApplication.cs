using Android.Content;

namespace MGRSGDF;

internal static class AppBootstrap
{
    private static bool _initialized;

    public static void EnsureInitialized(Context context)
    {
        if (_initialized)
            return;

        _initialized = true;
        Context appContext = context.ApplicationContext ?? context;
        MgrsgdfEventLog.Initialize(appContext);
        FpsOverlayService.EnsureReceiverRegistered(appContext);
    }
}
