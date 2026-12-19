using Android.App;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.Slider;

namespace MGRSGDF;

internal static class GameProfileDialogHelper
{
    public static void ShowEditor(
        Activity activity,
        FreezeManager freezeManager,
        GameProfileManager profileManager,
        string packageName,
        Action onSaved)
    {
        if (activity.IsFinishing || activity.IsDestroyed || string.IsNullOrWhiteSpace(packageName))
            return;

        string label = freezeManager.GetAppDisplayName(packageName);
        GameProfile profile = profileManager.GetProfile(packageName) ?? new GameProfile
        {
            PackageName = packageName,
            DisplayName = label
        };
        profile.DisplayName = label;

        var scroll = new ScrollView(activity);
        var container = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        int pad = UiHelper.Dp(activity, 18);
        container.SetPadding(pad, UiHelper.Dp(activity, 8), pad, UiHelper.Dp(activity, 4));
        scroll.AddView(container);

        var pkgLabel = new TextView(activity)
        {
            Text = packageName,
            TextSize = 12f
        };
        pkgLabel.SetTextColor(UiHelper.OnSurfaceVariantColor(activity));
        pkgLabel.SetPadding(0, 0, 0, UiHelper.Dp(activity, 8));
        container.AddView(pkgLabel);

        bool enableFps = profile.EnableFpsOverlay;
        bool fixedPerf = profile.FixedPerformanceMode;
        bool reduceAnim = profile.ReduceAnimations;
        bool audioReactive = profile.AudioReactiveBoost;
        bool forceStop = profile.ForceStopBeforeFreeze;
        bool autoRestore = profile.AutoRestoreOnExit;
        int tempThreshold = Math.Clamp(profile.ThermalAlertTempC, 35, 55);
        FpsOverlayCorner corner = profile.FpsCorner;

        container.AddView(UiHelper.CreateSwitchRow(
            activity, "Auto-start FPS overlay", "Show pill when launching this game.", enableFps, v => enableFps = v).Row);
        container.AddView(UiHelper.CreateSwitchRow(
            activity, "Fixed-performance mode", "Runs cmd power set-fixed-performance-mode-enabled.", fixedPerf, v => fixedPerf = v).Row);
        container.AddView(UiHelper.CreateSwitchRow(
            activity, "Snappy 0.5× animations", "Temporarily lowers window/transition animation scales.", reduceAnim, v => reduceAnim = v).Row);
        container.AddView(UiHelper.CreateSwitchRow(
            activity, "Audio-reactive boost", "Boost dynamically when game audio plays.", audioReactive, v => audioReactive = v).Row);
        container.AddView(UiHelper.CreateSwitchRow(
            activity, "Force-stop background apps", "Stops heavy apps before disabling when boosting.", forceStop, v => forceStop = v).Row);
        container.AddView(UiHelper.CreateSwitchRow(
            activity, "Auto-restore tuning on exit", "Restore default power & animation scales later.", autoRestore, v => autoRestore = v).Row);

        var cornerTitle = new TextView(activity)
        {
            Text = $"FPS pill corner: {corner}",
            TextSize = 13.5f
        };
        cornerTitle.SetTextColor(UiHelper.OnSurfaceColor(activity));
        cornerTitle.SetPadding(0, UiHelper.Dp(activity, 10), 0, UiHelper.Dp(activity, 4));
        container.AddView(cornerTitle);

        var cornerRow = new LinearLayout(activity) { Orientation = Orientation.Horizontal };
        foreach (FpsOverlayCorner option in Enum.GetValues<FpsOverlayCorner>())
        {
            string shortLabel = option switch
            {
                FpsOverlayCorner.TopLeft => "TL",
                FpsOverlayCorner.TopRight => "TR",
                FpsOverlayCorner.BottomLeft => "BL",
                _ => "BR"
            };
            var chip = UiHelper.CreateFilterChip(activity, shortLabel, corner == option, checkedState =>
            {
                if (checkedState)
                {
                    corner = option;
                    cornerTitle.Text = $"FPS pill corner: {corner}";
                }
            });
            cornerRow.AddView(chip, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                RightMargin = UiHelper.Dp(activity, 6)
            });
        }
        container.AddView(cornerRow);

        var tempLabel = new TextView(activity)
        {
            Text = $"Thermal alert threshold: {tempThreshold}°C",
            TextSize = 13.5f
        };
        tempLabel.SetTextColor(UiHelper.OnSurfaceColor(activity));
        tempLabel.SetPadding(0, UiHelper.Dp(activity, 10), 0, 0);
        container.AddView(tempLabel);

        var tempSlider = new Slider(activity)
        {
            ValueFrom = 35f,
            ValueTo = 55f,
            StepSize = 1f,
            Value = tempThreshold
        };
        tempSlider.Change += (_, args) =>
        {
            if (args.P2)
            {
                tempThreshold = (int)MathF.Round(args.P1);
                tempLabel.Text = $"Thermal alert threshold: {tempThreshold}°C";
            }
        };
        container.AddView(tempSlider);

        var builder = new MaterialAlertDialogBuilder(activity)
            .SetTitle($"Game Profile: {label}")
            ?.SetView(scroll)
            ?.SetNegativeButton("Cancel", (_, _) => { })
            ?.SetPositiveButton("Save Profile", (_, _) =>
            {
                profile.EnableFpsOverlay = enableFps;
                profile.FpsCorner = corner;
                profile.FixedPerformanceMode = fixedPerf;
                profile.ReduceAnimations = reduceAnim;
                profile.AudioReactiveBoost = audioReactive;
                profile.ForceStopBeforeFreeze = forceStop;
                profile.ThermalAlertTempC = tempThreshold;
                profile.AutoRestoreOnExit = autoRestore;
                profileManager.SaveProfile(profile);
                onSaved();
            });

        if (profileManager.GetProfile(packageName) != null)
        {
            builder?.SetNeutralButton("Delete", (_, _) =>
            {
                profileManager.DeleteProfile(packageName);
                onSaved();
            });
        }

        builder?.Show();
    }
}
