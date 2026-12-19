using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.App;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.MaterialSwitch;
using MGRSGDF.Adb;
using ColorStateList = Android.Content.Res.ColorStateList;

namespace MGRSGDF;

[Activity(
    Label = "MGRSGDF Interactive Tutorial",
    Exported = false,
    Theme = "@style/Theme.MGRSGDF",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class TutorialActivity : AppCompatActivity
{
    private const int TotalSteps = 5;

    private AppSettings _settings = null!;
    private AdbShellRunner _adbRunner = null!;
    private FreezeManager _freezeManager = null!;
    private ThermalMonitor _thermalMonitor = null!;

    private int _stepIndex;
    private bool _mockFrozenDemo;
    private bool _suppressOverlayToggles;

    private readonly List<View> _progressBars = new();
    private TextView _stepCounterView = null!;
    private LinearLayout _stageContainer = null!;
    private MaterialButton _prevButton = null!;
    private MaterialButton _nextButton = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AppBootstrap.EnsureInitialized(this);

        _settings = new AppSettings(this);
        _adbRunner = new AdbShellRunner(this, _settings);
        _freezeManager = new FreezeManager(this, _adbRunner, _settings);
        _thermalMonitor = new ThermalMonitor(this, _settings);

        _adbRunner.StatusChanged += OnExternalChanged;
        AdbPairingService.PairingStateChanged += OnExternalChanged;
        FpsOverlayService.RunningStateChanged += OnExternalChanged;

        UiHelper.ApplySystemBars(this, UiHelper.BackgroundColor(this));
        SetContentView(BuildRootLayout());
        RenderStep();
    }

    protected override void OnResume()
    {
        base.OnResume();
        RenderStep();
    }

    protected override void OnDestroy()
    {
        _adbRunner.StatusChanged -= OnExternalChanged;
        AdbPairingService.PairingStateChanged -= OnExternalChanged;
        FpsOverlayService.RunningStateChanged -= OnExternalChanged;
        _thermalMonitor.Dispose();
        _adbRunner.Dispose();
        base.OnDestroy();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        EngineUiHelper.HandleNotificationPermissionResult(this, requestCode, _adbRunner, RenderStep);
    }

    private void OnExternalChanged(object? sender, EventArgs e)
    {
        if (!IsFinishing && !IsDestroyed)
            RunOnUiThread(RenderStep);
    }

    private View BuildRootLayout()
    {
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(UiHelper.BackgroundColor(this));
        UiHelper.ApplySystemBarInsetsPadding(root, 16);

        // Top Expressive Progress Bar + Skip
        var topRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        topRow.SetGravity(GravityFlags.CenterVertical);
        topRow.SetPadding(0, UiHelper.Dp(this, 6), 0, UiHelper.Dp(this, 10));

        _stepCounterView = new TextView(this) { TextSize = 13f };
        _stepCounterView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _stepCounterView.SetTextColor(UiHelper.PrimaryColor(this));
        topRow.AddView(_stepCounterView, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        MaterialButton skipBtn = UiHelper.CreateOutlinedButton(this, "Skip", verticalPaddingDp: 5);
        skipBtn.Click += (_, _) => CompleteTutorial();
        topRow.AddView(skipBtn);
        root.AddView(topRow);

        var segRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        segRow.SetPadding(0, 0, 0, UiHelper.Dp(this, 14));
        _progressBars.Clear();
        for (int i = 0; i < TotalSteps; i++)
        {
            var bar = new View(this);
            var lp = new LinearLayout.LayoutParams(0, UiHelper.Dp(this, 8), 1f);
            if (i < TotalSteps - 1)
                lp.RightMargin = UiHelper.Dp(this, 6);
            _progressBars.Add(bar);
            segRow.AddView(bar, lp);
        }
        root.AddView(segRow);

        ScrollView scroll = UiHelper.CreateTopAnchoredScrollView(this);
        _stageContainer = new LinearLayout(this) { Orientation = Orientation.Vertical };
        scroll.AddView(_stageContainer);
        root.AddView(scroll, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            0,
            1f));

        // Bottom Navigation Pill Bar
        var navRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        navRow.SetPadding(0, UiHelper.Dp(this, 10), 0, UiHelper.Dp(this, 6));

        _prevButton = UiHelper.CreateOutlinedButton(this, "Back", verticalPaddingDp: 12);
        _prevButton.Click += (_, _) =>
        {
            if (_stepIndex > 0)
            {
                _stepIndex--;
                RenderStep();
            }
        };
        navRow.AddView(_prevButton, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 8)
        });

        _nextButton = UiHelper.CreateFilledButton(
            this,
            "Next",
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            verticalPaddingDp: 12);
        _nextButton.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _nextButton.Click += (_, _) =>
        {
            if (_stepIndex < TotalSteps - 1)
            {
                _stepIndex++;
                RenderStep();
            }
            else
            {
                CompleteTutorial();
            }
        };
        navRow.AddView(_nextButton, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1.4f));

        root.AddView(navRow);
        return root;
    }

    private void RenderStep()
    {
        if (IsFinishing || IsDestroyed)
            return;

        _stepCounterView.Text = $"INTERACTIVE GUIDE  •  STEP {_stepIndex + 1} / {TotalSteps}";
        for (int i = 0; i < _progressBars.Count; i++)
        {
            Color c = i < _stepIndex
                ? UiHelper.SecondaryContainerColor(this)
                : i == _stepIndex
                    ? UiHelper.PrimaryColor(this)
                    : UiHelper.SurfaceContainerHighColor(this);
            _progressBars[i].Background = UiHelper.CreateRoundedBox(this, c, radiusDp: 999);
        }

        _prevButton.Visibility = _stepIndex == 0 ? ViewStates.Invisible : ViewStates.Visible;
        _nextButton.Text = _stepIndex == TotalSteps - 1 ? "Finish & Launch App" : "Next Step";

        _stageContainer.RemoveAllViews();
        switch (_stepIndex)
        {
            case 0:
                BuildStep1FreezeDemo();
                break;
            case 1:
                BuildStep2PickGame();
                break;
            case 2:
                BuildStep3EngineSetup();
                break;
            case 3:
                BuildStep4LiveOverlays();
                break;
            default:
                BuildStep5SafeRecovery();
                break;
        }
    }

    private void AddExpressiveHero(
        int iconResId,
        Color badgeBg,
        Color badgeFg,
        string headline,
        string leadText,
        bool scalloped = true)
    {
        MaterialCardView hero = UiHelper.CreateCard(
            this,
            paddingDp: 20,
            cornerRadiusDp: 32,
            backgroundColor: UiHelper.SurfaceContainerHighColor(this));
        var col = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout hdr, _, TextView hTitle, TextView hSub) = UiHelper.CreateCardIconHeader(
            this,
            iconResId,
            badgeBg,
            badgeFg,
            headline,
            leadText,
            scalloped: scalloped);
        hTitle.TextSize = 19f;
        hSub.TextSize = 13f;
        col.AddView(hdr);

        hero.AddView(col);
        _stageContainer.AddView(hero, StepCardParams(14));
    }

    private void BuildStep1FreezeDemo()
    {
        AddExpressiveHero(
            Resource.Drawable.ic_bolt_24,
            UiHelper.TertiaryContainerColor(this),
            UiHelper.OnTertiaryContainerColor(this),
            "Welcome to My Game Runs So GodDamn Fast",
            "Unlike fake 'RAM cleaners' whose apps respawn 5 seconds later, MGRSGDF disables bloat at the Android OS level until you exit.");

        MaterialCardView simCard = UiHelper.CreateCard(
            this,
            paddingDp: 18,
            cornerRadiusDp: 28,
            backgroundColor: _mockFrozenDemo ? UiHelper.SecondaryContainerColor(this) : UiHelper.SurfaceContainerColor(this));
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };

        var metric = new TextView(this)
        {
            Text = _mockFrozenDemo ? "0 MB" : "418 MB",
            TextSize = 34f
        };
        metric.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        metric.SetTextColor(_mockFrozenDemo ? UiHelper.OnSecondaryContainerColor(this) : UiHelper.ErrorColor(this));
        body.AddView(metric);

        var caption = new TextView(this)
        {
            Text = _mockFrozenDemo
                ? "Simulated Bloat Frozen! 0 background wakeups • App logins & data stay 100% untouched."
                : "Background bloat awake in RAM (~18 wakeups/min stealing CPU from your game).",
            TextSize = 13f
        };
        caption.SetTextColor(_mockFrozenDemo ? UiHelper.OnSecondaryContainerColor(this) : UiHelper.OnSurfaceVariantColor(this));
        caption.SetPadding(0, UiHelper.Dp(this, 4), 0, UiHelper.Dp(this, 12));
        body.AddView(caption);

        (LinearLayout toggleRow, _, TextView swTitle, TextView? swSub) = UiHelper.CreateSwitchRow(
            this,
            "Try Interactive Freeze Simulation",
            "Flip this switch to preview how Boost clears RAM",
            _mockFrozenDemo,
            v =>
            {
                _mockFrozenDemo = v;
                RenderStep();
            });
        if (_mockFrozenDemo)
        {
            Color onSec = UiHelper.OnSecondaryContainerColor(this);
            swTitle.SetTextColor(onSec);
            swSub?.SetTextColor(onSec);
        }
        body.AddView(toggleRow);

        simCard.AddView(body);
        _stageContainer.AddView(simCard, StepCardParams(12));
    }

    private void BuildStep2PickGame()
    {
        AddExpressiveHero(
            Resource.Drawable.ic_sports_esports_24,
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            "Step 2: Pick Your Target Game",
            "Target games are automatically protected so MGRSGDF can NEVER freeze them, and 'Boost' launches them cleanly.");

        MaterialCardView pickCard = UiHelper.CreateCard(
            this,
            paddingDp: 18,
            cornerRadiusDp: 28,
            backgroundColor: UiHelper.SurfaceContainerColor(this));
        var col = new LinearLayout(this) { Orientation = Orientation.Vertical };

        string? pkg = _settings.PrimaryTargetGame;
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);

        int iconSize = UiHelper.Dp(this, 48);
        var iv = new ImageView(this);
        iv.SetScaleType(ImageView.ScaleType.FitCenter);
        Drawable? icon = !string.IsNullOrWhiteSpace(pkg) ? AppIconCache.GetIcon(this, pkg) : null;
        if (icon != null)
            iv.SetImageDrawable(icon);
        else
            iv.SetImageResource(Resource.Drawable.ic_sports_esports_24);
        row.AddView(iv, new LinearLayout.LayoutParams(iconSize, iconSize) { RightMargin = UiHelper.Dp(this, 12) });

        var info = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var title = new TextView(this)
        {
            Text = string.IsNullOrWhiteSpace(pkg) ? "No game selected yet" : _freezeManager.GetAppDisplayName(pkg),
            TextSize = 16.5f
        };
        title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        title.SetTextColor(UiHelper.OnSurfaceColor(this));
        info.AddView(title);

        var sub = new TextView(this)
        {
            Text = string.IsNullOrWhiteSpace(pkg) ? "Tap the button below to choose a game" : $"{pkg} • Protected",
            TextSize = 12f
        };
        sub.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        info.AddView(sub);

        row.AddView(info, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        col.AddView(row);

        MaterialButton pickBtn = UiHelper.CreateFilledButton(
            this,
            string.IsNullOrWhiteSpace(pkg) ? "Choose Target Game" : "Change Target Game",
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            verticalPaddingDp: 11,
            iconResId: Resource.Drawable.ic_sports_esports_24);
        pickBtn.Click += (_, _) =>
        {
            EngineUiHelper.ShowPrimaryTargetGameDialog(this, _freezeManager, _settings, RenderStep);
        };
        col.AddView(pickBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = UiHelper.Dp(this, 14)
        });

        pickCard.AddView(col);
        _stageContainer.AddView(pickCard, StepCardParams(12));
    }

    private void BuildStep3EngineSetup()
    {
        AddExpressiveHero(
            Resource.Drawable.ic_terminal_24,
            UiHelper.SecondaryContainerColor(this),
            UiHelper.OnSecondaryContainerColor(this),
            "Step 3: Power Up Privileged Engine",
            "App freezing uses UID 2000 ADB (no root needed). Choose Phone Wi-Fi pairing OR zero-Wi-Fi PC USB!");

        MaterialCardView statusCard = UiHelper.CreateCard(
            this,
            paddingDp: 16,
            cornerRadiusDp: 28,
            backgroundColor: UiHelper.SurfaceContainerColor(this));
        var col = new LinearLayout(this) { Orientation = Orientation.Vertical };

        var liveTitle = new TextView(this) { Text = "Checking engine...", TextSize = 15.5f };
        liveTitle.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        liveTitle.SetTextColor(UiHelper.OnSurfaceColor(this));
        col.AddView(liveTitle);

        var liveDetail = new TextView(this) { Text = "Probing daemon / ADB / Shizuku", TextSize = 12.5f };
        liveDetail.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        liveDetail.SetPadding(0, UiHelper.Dp(this, 2), 0, UiHelper.Dp(this, 12));
        col.AddView(liveDetail);

        MaterialButton wifiPairBtn = UiHelper.CreateFilledButton(
            this,
            "Option A: Pair Wireless Debugging (Phone Wi-Fi)",
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            verticalPaddingDp: 10);
        wifiPairBtn.Click += (_, _) => EngineUiHelper.StartWirelessPairingFlow(this, _adbRunner, RenderStep);
        col.AddView(wifiPairBtn, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 8)
        });

        MaterialButton pcBtn = UiHelper.CreateFilledButton(
            this,
            "Option B: PC USB ADB Setup (Zero Wi-Fi)",
            UiHelper.TertiaryContainerColor(this),
            UiHelper.OnTertiaryContainerColor(this),
            verticalPaddingDp: 10);
        pcBtn.Click += (_, _) => EngineUiHelper.ShowPcUsbSetupDialog(this, _adbRunner, RenderStep);
        col.AddView(pcBtn, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 8)
        });

        MaterialButton testStartBtn = UiHelper.CreateTonalButton(this, "Start / Check Engine Now", 10);
        testStartBtn.Click += async (_, _) =>
        {
            testStartBtn.Enabled = false;
            testStartBtn.Text = "Starting...";
            ShellResult res = await _adbRunner.StartEngineAsync();
            if (!IsFinishing && !IsDestroyed)
            {
                testStartBtn.Enabled = true;
                testStartBtn.Text = "Start / Check Engine Now";
                Toast.MakeText(this, res.IsSuccess ? res.StandardOutput : res.GetDiagnosticSummary(), ToastLength.Short)?.Show();
                RenderStep();
            }
        };
        col.AddView(testStartBtn);

        statusCard.AddView(col);
        _stageContainer.AddView(statusCard, StepCardParams(12));

        _ = Task.Run(async () =>
        {
            ShellStatusInfo s = await _adbRunner.GetStatusAsync();
            if (!IsFinishing && !IsDestroyed)
            {
                RunOnUiThread(() =>
                {
                    liveTitle.Text = s.Summary;
                    liveTitle.SetTextColor(s.IsAvailable ? UiHelper.SecondaryColor(this) : UiHelper.OnSurfaceColor(this));
                    liveDetail.Text = s.Details;
                });
            }
        });
    }

    private void BuildStep4LiveOverlays()
    {
        AddExpressiveHero(
            Resource.Drawable.ic_speed_24,
            UiHelper.TertiaryContainerColor(this),
            UiHelper.OnTertiaryContainerColor(this),
            "Step 4: Live Pure-Java Overlays",
            "FPS & Temperature pills run in a tiny isolated :overlay Java process (~10 MB RAM) so heavy games stay smooth.");

        MaterialCardView card = UiHelper.CreateCard(
            this,
            paddingDp: 16,
            cornerRadiusDp: 28,
            backgroundColor: UiHelper.SurfaceContainerColor(this));
        var col = new LinearLayout(this) { Orientation = Orientation.Vertical };

        bool canDraw = Settings.CanDrawOverlays(this);
        bool ignoreBat = FpsOverlayService.IsIgnoringBatteryOptimizations(this);

        if (!canDraw)
        {
            MaterialButton permBtn = UiHelper.CreateFilledButton(
                this,
                "1. Grant 'Display Over Other Apps'",
                UiHelper.PrimaryContainerColor(this),
                UiHelper.OnPrimaryContainerColor(this),
                verticalPaddingDp: 10);
            permBtn.Click += (_, _) => FpsOverlayService.RequestOverlayPermission(this);
            col.AddView(permBtn, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = UiHelper.Dp(this, 8)
            });
        }

        if (!ignoreBat)
        {
            MaterialButton batBtn = UiHelper.CreateTonalButton(
                this,
                canDraw ? "Allow Unrestricted Battery (Keep Alive)" : "2. Allow Unrestricted Battery",
                10,
                Resource.Drawable.ic_shield_24);
            batBtn.Click += (_, _) => FpsOverlayService.RequestIgnoreBatteryOptimizations(this);
            col.AddView(batBtn, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = UiHelper.Dp(this, 8)
            });
        }

        MaterialSwitch fpsSw = null!;
        (LinearLayout fpsRow, fpsSw, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Try Floating FPS Pill Now",
            "Watch the live FPS pill appear above this tutorial",
            FpsOverlayService.IsRunning,
            enabled =>
            {
                if (_suppressOverlayToggles)
                    return;
                if (enabled && !FpsOverlayService.StartFpsIfPermitted(this))
                {
                    _suppressOverlayToggles = true;
                    fpsSw.Checked = false;
                    _suppressOverlayToggles = false;
                    FpsOverlayService.RequestOverlayPermission(this);
                }
                else if (!enabled)
                {
                    FpsOverlayService.StopFps(this);
                }
            });
        col.AddView(fpsRow);

        col.AddView(UiHelper.CreateDivider(this));

        float? t = _thermalMonitor.ReadBatteryTempCelsius();
        MaterialSwitch tempSw = null!;
        (LinearLayout tempRow, tempSw, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Try Floating Temperature Pill Now",
            t.HasValue ? $"Live readout ready ({t.Value:0.0}°C)" : "Shows live °C with throttling colors",
            FpsOverlayService.IsTempRunning,
            enabled =>
            {
                if (_suppressOverlayToggles)
                    return;
                if (enabled && !FpsOverlayService.StartTempIfPermitted(this))
                {
                    _suppressOverlayToggles = true;
                    tempSw.Checked = false;
                    _suppressOverlayToggles = false;
                    FpsOverlayService.RequestOverlayPermission(this);
                }
                else if (!enabled)
                {
                    FpsOverlayService.StopTemp(this);
                }
            });
        col.AddView(tempRow);

        card.AddView(col);
        _stageContainer.AddView(card, StepCardParams(12));
    }

    private void BuildStep5SafeRecovery()
    {
        AddExpressiveHero(
            Resource.Drawable.ic_restore_24,
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            "Step 5: Daily-Driver Home & Instant Unfreeze",
            "You're ready to play! Here's how MGRSGDF keeps everything convenient and 100% reversible.",
            scalloped: true);

        MaterialCardView tips = UiHelper.CreateCard(
            this,
            paddingDp: 18,
            cornerRadiusDp: 28,
            backgroundColor: UiHelper.SurfaceContainerColor(this));
        var col = new LinearLayout(this) { Orientation = Orientation.Vertical };

        AddTipLine(col, "• Swipe Up on Gaming Home", "Temporarily unfreezes any chat/browser app you need mid-session, then auto-freezes it back after you leave.");
        AddTipLine(col, "• Quick Settings Tiles", "Pull down Android Quick Settings and add MGRSGDF Boost, FPS Overlay, and Temp Overlay tiles.");
        AddTipLine(col, "• Instant Restore Guarantee", "Tap 'Unfreeze All & Restore Permissions' anytime to re-enable every frozen app and your Accessibility services.");

        tips.AddView(col);
        _stageContainer.AddView(tips, StepCardParams(12));
    }

    private void AddTipLine(LinearLayout parent, string title, string body)
    {
        var t = new TextView(this) { Text = title, TextSize = 14.5f };
        t.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        t.SetTextColor(UiHelper.OnSurfaceColor(this));
        t.SetPadding(0, UiHelper.Dp(this, 4), 0, UiHelper.Dp(this, 2));
        parent.AddView(t);

        var b = new TextView(this) { Text = body, TextSize = 12.5f };
        b.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        b.SetPadding(0, 0, 0, UiHelper.Dp(this, 10));
        parent.AddView(b);
    }

    private void CompleteTutorial()
    {
        _settings.HasCompletedTutorial = true;
        Finish();
    }

    private LinearLayout.LayoutParams StepCardParams(int bottomMarginDp)
        => new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, bottomMarginDp)
        };
}
