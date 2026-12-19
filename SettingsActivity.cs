using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using ColorStateList = Android.Content.Res.ColorStateList;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.App;
using Google.Android.Material.AppBar;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.Slider;
using MGRSGDF.Adb;

namespace MGRSGDF;

[Activity(
    Label = "MGRSGDF Settings",
    Exported = false,
    Theme = "@style/Theme.MGRSGDF",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class SettingsActivity : AppCompatActivity
{
    private AppSettings _settings = null!;
    private AdbShellRunner _adbRunner = null!;
    private FreezeManager _freezeManager = null!;

    private TextView _primaryGameValue = null!;
    private TextView _protectedCountValue = null!;
    private TextView _homeLauncherStatus = null!;
    private TextView _fpsPermissionStatus = null!;
    private TextView _fpsCornerValue = null!;
    private TextView _tempCornerValue = null!;
    private TextView _fpsTextSizeValue = null!;
    private TextView _fpsOpacityValue = null!;
    private MaterialSwitch _fpsMasterSwitch = null!;
    private MaterialSwitch _tempMasterSwitch = null!;
    private bool _updatingFpsSwitch;
    private bool _updatingTempSwitch;

    private TextView _engineStatusTitle = null!;
    private TextView _engineStatusDetails = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AppBootstrap.EnsureInitialized(this);

        _settings = new AppSettings(this);
        _adbRunner = new AdbShellRunner(this, _settings);
        _freezeManager = new FreezeManager(this, _adbRunner, _settings);

        _adbRunner.StatusChanged += OnExternalStateChanged;
        AdbPairingService.PairingStateChanged += OnExternalStateChanged;
        FpsOverlayService.RunningStateChanged += OnExternalStateChanged;

        UiHelper.ApplySystemBars(this, UiHelper.SurfaceColor(this));

        var rootContainer = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        rootContainer.SetBackgroundColor(UiHelper.BackgroundColor(this));
        UiHelper.ApplySystemBarInsetsPadding(rootContainer, 0);

        var toolbar = new MaterialToolbar(this)
        {
            Title = "Settings",
            Subtitle = "MGRSGDF Optimizer Preferences"
        };
        toolbar.SetBackgroundColor(UiHelper.SurfaceColor(this));
        toolbar.SetTitleTextColor(UiHelper.OnSurfaceColor(this));
        toolbar.SetSubtitleTextColor(UiHelper.OnSurfaceVariantColor(this));
        SetSupportActionBar(toolbar);
        SupportActionBar?.SetDisplayHomeAsUpEnabled(true);

        rootContainer.AddView(toolbar, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        ScrollView scroll = UiHelper.CreateTopAnchoredScrollView(this);
        var content = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        int pagePad = UiHelper.Dp(this, 14);
        content.SetPadding(pagePad, pagePad, pagePad, UiHelper.Dp(this, 24));

        BuildTargetGamesCard(content);
        BuildFreezeBehaviorCard(content);
        BuildMinimalHomeCard(content);
        BuildFpsOverlayCard(content);
        BuildShellEngineCard(content);
        BuildAboutCard(content);

        scroll.AddView(content);
        rootContainer.AddView(scroll, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            0,
            1f));

        SetContentView(rootContainer);
    }

    protected override void OnResume()
    {
        base.OnResume();
        RefreshAllUi();
    }

    protected override void OnDestroy()
    {
        _adbRunner.StatusChanged -= OnExternalStateChanged;
        AdbPairingService.PairingStateChanged -= OnExternalStateChanged;
        FpsOverlayService.RunningStateChanged -= OnExternalStateChanged;
        _adbRunner.Dispose();
        base.OnDestroy();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        EngineUiHelper.HandleNotificationPermissionResult(this, requestCode, _adbRunner, RefreshAllUi);
    }

    public override bool OnSupportNavigateUp()
    {
        Finish();
        return true;
    }

    private void OnExternalStateChanged(object? sender, EventArgs e)
    {
        if (!IsFinishing && !IsDestroyed)
            RunOnUiThread(RefreshAllUi);
    }

    private void BuildTargetGamesCard(LinearLayout parent)
    {
        parent.AddView(UiHelper.CreateSectionHeader(this, "Target Game(s) Manager"));

        MaterialCardView card = UiHelper.CreateCard(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };

        _primaryGameValue = new TextView(this) { TextSize = 15f };
        _primaryGameValue.SetTextColor(UiHelper.OnSurfaceColor(this));
        _primaryGameValue.SetTypeface(_primaryGameValue.Typeface, TypefaceStyle.Bold);
        body.AddView(_primaryGameValue);

        _protectedCountValue = new TextView(this) { TextSize = 12.5f };
        _protectedCountValue.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        _protectedCountValue.SetPadding(0, UiHelper.Dp(this, 4), 0, UiHelper.Dp(this, 10));
        body.AddView(_protectedCountValue);

        MaterialButton pickPrimaryButton = UiHelper.CreateFilledButton(
            this,
            "Pick Primary Target Game",
            verticalPaddingDp: 10,
            iconResId: Resource.Drawable.ic_sports_esports_24);
        pickPrimaryButton.Click += (_, _) =>
        {
            EngineUiHelper.ShowPrimaryTargetGameDialog(this, _freezeManager, _settings, RefreshAllUi);
        };
        body.AddView(pickPrimaryButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 8)
        });

        var secondaryRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };

        MaterialButton manageGamesButton = UiHelper.CreateTonalButton(this, "Target Games", 9, Resource.Drawable.ic_apps_24);
        manageGamesButton.Click += (_, _) =>
        {
            EngineUiHelper.ShowProtectedPackagesDialog(this, _freezeManager, _settings, targetGamesMode: true, RefreshAllUi);
        };
        secondaryRow.AddView(manageGamesButton, new LinearLayout.LayoutParams(
            0,
            ViewGroup.LayoutParams.WrapContent,
            1f)
        {
            RightMargin = UiHelper.Dp(this, 6)
        });

        MaterialButton whitelistButton = UiHelper.CreateOutlinedButton(
            this,
            "Whitelist",
            verticalPaddingDp: 9,
            iconResId: Resource.Drawable.ic_shield_24);
        whitelistButton.Click += (_, _) =>
        {
            EngineUiHelper.ShowProtectedPackagesDialog(this, _freezeManager, _settings, targetGamesMode: false, RefreshAllUi);
        };
        secondaryRow.AddView(whitelistButton, new LinearLayout.LayoutParams(
            0,
            ViewGroup.LayoutParams.WrapContent,
            1f)
        {
            LeftMargin = UiHelper.Dp(this, 6)
        });

        body.AddView(secondaryRow, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        card.AddView(body);
        parent.AddView(card, CreateCardLayoutParams());
    }

    private void BuildFreezeBehaviorCard(LinearLayout parent)
    {
        parent.AddView(UiHelper.CreateSectionHeader(this, "Freeze Behavior"));

        MaterialCardView card = UiHelper.CreateCard(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout bloatRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Include updated OEM bloatware",
            "Expose UpdatedSystemApp preinstalled apps for optional freezing.",
            _settings.IncludeUpdatedSystemApps,
            value => _settings.IncludeUpdatedSystemApps = value);
        body.AddView(bloatRow);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout accessRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Auto-restore Accessibility on unfreeze",
            "Re-apply saved enabled Accessibility services after unfreezing (recommended).",
            _settings.AutoRestoreAccessibility,
            value => _settings.AutoRestoreAccessibility = value);
        body.AddView(accessRow);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout forceStopRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Force-stop heavy apps before disabling",
            "Runs am force-stop before pm disable-user to immediately reclaim RAM.",
            _settings.ForceStopBeforeDisable,
            value => _settings.ForceStopBeforeDisable = value);
        body.AddView(forceStopRow);

        card.AddView(body);
        parent.AddView(card, CreateCardLayoutParams());
    }

    private void BuildMinimalHomeCard(LinearLayout parent)
    {
        parent.AddView(UiHelper.CreateSectionHeader(this, "Minimal Home Launcher"));

        MaterialCardView card = UiHelper.CreateCard(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout switchHomeRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Switch to MGRSGDF Home on Boost",
            "Prompt or open Gaming Home to shed background launcher RAM during gameplay.",
            _settings.SwitchToMinimalHomeOnBoost,
            value => _settings.SwitchToMinimalHomeOnBoost = value);
        body.AddView(switchHomeRow);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout autoLaunchRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Auto-launch target game on Boost",
            "Immediately start your primary game after boosting when not using Home switch.",
            _settings.LaunchTargetGameOnBoost,
            value => _settings.LaunchTargetGameOnBoost = value);
        body.AddView(autoLaunchRow);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout autoFreezeTempRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Auto-freeze temp apps on Home return",
            "Daily-driver drawer: apps woken temporarily re-freeze after returning Home.",
            _settings.AutoFreezeTempAppsOnHome,
            value => _settings.AutoFreezeTempAppsOnHome = value);
        body.AddView(autoFreezeTempRow);

        var delayLabel = new TextView(this)
        {
            Text = $"Auto-freeze grace delay: {_settings.TempAutoFreezeDelaySeconds}s",
            TextSize = 13f
        };
        delayLabel.SetTextColor(UiHelper.OnSurfaceColor(this));
        delayLabel.SetPadding(0, UiHelper.Dp(this, 6), 0, 0);
        body.AddView(delayLabel);

        var delaySlider = new Slider(this)
        {
            ValueFrom = 0f,
            ValueTo = 30f,
            StepSize = 1f,
            Value = _settings.TempAutoFreezeDelaySeconds
        };
        delaySlider.Change += (_, args) =>
        {
            if (args.P2)
            {
                int sec = (int)MathF.Round(args.P1);
                _settings.TempAutoFreezeDelaySeconds = sec;
                delayLabel.Text = $"Auto-freeze grace delay: {sec}s";
            }
        };
        body.AddView(delaySlider);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout toastRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Live state toast messages",
            "Briefly show toast updates for ADB, overlay, thermal & launcher events.",
            _settings.ShowLiveStateToasts,
            value => _settings.ShowLiveStateToasts = value);
        body.AddView(toastRow);

        body.AddView(UiHelper.CreateDivider(this));

        _homeLauncherStatus = new TextView(this) { TextSize = 12.5f };
        _homeLauncherStatus.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        _homeLauncherStatus.SetPadding(0, UiHelper.Dp(this, 8), 0, UiHelper.Dp(this, 8));
        body.AddView(_homeLauncherStatus);

        MaterialButton homeSettingsBtn = UiHelper.CreateTonalButton(this, "Open Default Home App Settings", 9);
        homeSettingsBtn.Click += (_, _) =>
        {
            if (!LauncherHelper.OpenHomeSettings(this))
            {
                UiHelper.ShowAlert(this, "Home Settings", "Open Android Settings -> Default apps -> Home app.");
            }
        };
        body.AddView(homeSettingsBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        card.AddView(body);
        parent.AddView(card, CreateCardLayoutParams());
    }

    private void BuildFpsOverlayCard(LinearLayout parent)
    {
        parent.AddView(UiHelper.CreateSectionHeader(this, "Overlays (FPS & Temperature Pill)"));

        MaterialCardView card = UiHelper.CreateCard(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };

        _fpsPermissionStatus = new TextView(this) { TextSize = 12.5f };
        _fpsPermissionStatus.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        body.AddView(_fpsPermissionStatus);

        MaterialSwitch masterSwitch = null!;
        (LinearLayout masterRow, masterSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Floating FPS Overlay Pill",
            "Lightweight Choreographer frame counter; 0% overhead when OFF.",
            FpsOverlayService.IsRunning,
            enabled =>
            {
                if (_updatingFpsSwitch)
                    return;

                if (enabled)
                {
                    if (!FpsOverlayService.StartFpsIfPermitted(this))
                    {
                        _updatingFpsSwitch = true;
                        masterSwitch.Checked = false;
                        _updatingFpsSwitch = false;
                        ShowOverlayPermissionPrompt();
                        RefreshFpsStatusText();
                    }
                    else
                    {
                        _fpsPermissionStatus.Text = "Overlay status: Starting FPS pill...";
                    }
                }
                else
                {
                    FpsOverlayService.StopFps(this);
                    RefreshFpsStatusText();
                }
            });
        _fpsMasterSwitch = masterSwitch;
        body.AddView(masterRow);

        body.AddView(UiHelper.CreateDivider(this));

        MaterialSwitch tempSwitch = null!;
        (LinearLayout tempRow, tempSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Floating Temperature Pill",
            "Live device °C pill with thermal color coding; stays on top across apps.",
            FpsOverlayService.IsTempRunning,
            enabled =>
            {
                if (_updatingTempSwitch)
                    return;

                if (enabled)
                {
                    if (!FpsOverlayService.StartTempIfPermitted(this))
                    {
                        _updatingTempSwitch = true;
                        tempSwitch.Checked = false;
                        _updatingTempSwitch = false;
                        ShowOverlayPermissionPrompt();
                        RefreshFpsStatusText();
                    }
                    else
                    {
                        _fpsPermissionStatus.Text = "Overlay status: Starting Temp pill...";
                    }
                }
                else
                {
                    FpsOverlayService.StopTemp(this);
                    RefreshFpsStatusText();
                }
            });
        _tempMasterSwitch = tempSwitch;
        body.AddView(tempRow);

        body.AddView(UiHelper.CreateDivider(this));

        body.AddView(BuildCornerPickerRow("FPS pill corner", isTemp: false, out _fpsCornerValue));
        body.AddView(UiHelper.CreateDivider(this));
        body.AddView(BuildCornerPickerRow("Temperature pill corner", isTemp: true, out _tempCornerValue));

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout lockRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Lock overlay touch (pass-through)",
            "Prevent accidental dragging during gameplay; turn OFF to reposition pill.",
            _settings.LockFpsOverlayTouch,
            value =>
            {
                _settings.LockFpsOverlayTouch = value;
                FpsOverlayService.RefreshAppearance(this);
            });
        body.AddView(lockRow);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout autoFpsRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Auto-start FPS overlay on Gaming Mode",
            "Automatically enable FPS pill when entering Gaming Home (if overlay permission is granted).",
            _settings.AutoStartFpsOverlayOnGamingMode,
            value => _settings.AutoStartFpsOverlayOnGamingMode = value);
        body.AddView(autoFpsRow);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout keepExitRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Keep FPS pill when exiting Gaming Mode",
            "Leave the floating FPS overlay running until you explicitly toggle it OFF.",
            _settings.KeepFpsAcrossGamingExit,
            value => _settings.KeepFpsAcrossGamingExit = value);
        body.AddView(keepExitRow);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout keepTempExitRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Keep Temperature pill when exiting Gaming Mode",
            "Leave the floating °C pill visible until you explicitly toggle it OFF.",
            _settings.KeepTempAcrossGamingExit,
            value => _settings.KeepTempAcrossGamingExit = value);
        body.AddView(keepTempExitRow);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout bootResumeRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Auto-resume overlays on reboot",
            "Restore active FPS / Temperature pills automatically after device restart.",
            _settings.AutoResumeFpsOnBoot,
            value => _settings.AutoResumeFpsOnBoot = value);
        body.AddView(bootResumeRow);

        body.AddView(UiHelper.CreateDivider(this));

        MaterialButton batteryExemptBtn = UiHelper.CreateTonalButton(
            this,
            "Allow Unrestricted Battery (Always Keep Alive)",
            9,
            Resource.Drawable.ic_shield_24);
        batteryExemptBtn.Click += (_, _) => FpsOverlayService.RequestIgnoreBatteryOptimizations(this);
        body.AddView(batteryExemptBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = UiHelper.Dp(this, 8),
            BottomMargin = UiHelper.Dp(this, 6)
        });

        body.AddView(UiHelper.CreateDivider(this));

        // Text size slider
        _fpsTextSizeValue = new TextView(this) { TextSize = 13.5f };
        _fpsTextSizeValue.SetTextColor(UiHelper.OnSurfaceColor(this));
        _fpsTextSizeValue.SetTypeface(_fpsTextSizeValue.Typeface, TypefaceStyle.Bold);
        _fpsTextSizeValue.SetPadding(0, UiHelper.Dp(this, 8), 0, 0);
        body.AddView(_fpsTextSizeValue);

        var textSizeSlider = new Slider(this)
        {
            ValueFrom = 10f,
            ValueTo = 22f,
            StepSize = 1f,
            Value = _settings.FpsOverlayTextSizeSp
        };
        textSizeSlider.Change += (_, args) =>
        {
            if (!args.P2)
                return;
            int sp = (int)MathF.Round(args.P1);
            _settings.FpsOverlayTextSizeSp = sp;
            _fpsTextSizeValue.Text = $"Pill text size: {sp} sp";
            FpsOverlayService.RefreshAppearance(this);
        };
        body.AddView(textSizeSlider);

        // Opacity slider
        _fpsOpacityValue = new TextView(this) { TextSize = 13.5f };
        _fpsOpacityValue.SetTextColor(UiHelper.OnSurfaceColor(this));
        _fpsOpacityValue.SetTypeface(_fpsOpacityValue.Typeface, TypefaceStyle.Bold);
        _fpsOpacityValue.SetPadding(0, UiHelper.Dp(this, 6), 0, 0);
        body.AddView(_fpsOpacityValue);

        int initialOpacity = ((_settings.FpsOverlayOpacityPercent + 2) / 5) * 5;
        var opacitySlider = new Slider(this)
        {
            ValueFrom = 20f,
            ValueTo = 100f,
            StepSize = 5f,
            Value = Math.Clamp(initialOpacity, 20, 100)
        };
        opacitySlider.Change += (_, args) =>
        {
            if (!args.P2)
                return;
            int pct = (int)MathF.Round(args.P1);
            _settings.FpsOverlayOpacityPercent = pct;
            _fpsOpacityValue.Text = $"Pill opacity: {pct}%";
            FpsOverlayService.RefreshAppearance(this);
        };
        body.AddView(opacitySlider);

        card.AddView(body);
        parent.AddView(card, CreateCardLayoutParams());
    }

    private void BuildShellEngineCard(LinearLayout parent)
    {
        parent.AddView(UiHelper.CreateSectionHeader(this, "Shell Engine (Built-In Wireless ADB)"));

        MaterialCardView card = UiHelper.CreateCard(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };

        _engineStatusTitle = new TextView(this) { TextSize = 15f };
        _engineStatusTitle.SetTextColor(UiHelper.OnSurfaceColor(this));
        _engineStatusTitle.SetTypeface(_engineStatusTitle.Typeface, TypefaceStyle.Bold);
        body.AddView(_engineStatusTitle);

        _engineStatusDetails = new TextView(this) { TextSize = 12.5f };
        _engineStatusDetails.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        _engineStatusDetails.SetPadding(0, UiHelper.Dp(this, 4), 0, UiHelper.Dp(this, 10));
        body.AddView(_engineStatusDetails);

        var row1 = new LinearLayout(this) { Orientation = Orientation.Horizontal };

        MaterialButton pairBtn = UiHelper.CreateFilledButton(this, "Pair (Notification)", verticalPaddingDp: 9);
        pairBtn.Click += (_, _) =>
        {
            EngineUiHelper.StartWirelessPairingFlow(this, _adbRunner, RefreshAllUi);
        };
        row1.AddView(pairBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 6)
        });

        MaterialButton manualPairBtn = UiHelper.CreateOutlinedButton(this, "Manual / Split-Screen", verticalPaddingDp: 9);
        manualPairBtn.Click += (_, _) =>
        {
            EngineUiHelper.ShowPairWirelessDebuggingDialog(this, _adbRunner, RefreshAllUi);
        };
        row1.AddView(manualPairBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            LeftMargin = UiHelper.Dp(this, 6)
        });

        body.AddView(row1, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 8)
        });

        var row2 = new LinearLayout(this) { Orientation = Orientation.Horizontal };

        MaterialButton restartBtn = UiHelper.CreateTonalButton(this, "Start / Restart Daemon", 9);
        restartBtn.Click += async (_, _) =>
        {
            restartBtn.Enabled = false;
            restartBtn.Text = "Starting...";
            try
            {
                ShellResult res = await _adbRunner.RestartEngineAsync();
                RefreshAllUi();
                UiHelper.ShowAlert(
                    this,
                    res.IsSuccess ? "ShellUserService Running" : "Daemon Start Failed",
                    res.IsSuccess ? res.StandardOutput : res.GetDiagnosticSummary());
            }
            finally
            {
                restartBtn.Enabled = true;
                restartBtn.Text = "Start / Restart Daemon";
            }
        };
        row2.AddView(restartBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 6)
        });

        MaterialButton stopDaemonBtn = UiHelper.CreateOutlinedButton(this, "Stop Daemon", verticalPaddingDp: 9);
        stopDaemonBtn.Click += async (_, _) =>
        {
            await _adbRunner.ShutdownDaemonAsync();
            RefreshAllUi();
            Toast.MakeText(this, "ShellUserService daemon stopped.", ToastLength.Short)?.Show();
        };
        row2.AddView(stopDaemonBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            LeftMargin = UiHelper.Dp(this, 6)
        });

        body.AddView(row2, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 8)
        });

        MaterialButton pcUsbBtn = UiHelper.CreateFilledButton(
            this,
            "PC USB ADB Setup (Zero Wi-Fi)",
            UiHelper.TertiaryContainerColor(this),
            UiHelper.OnTertiaryContainerColor(this),
            verticalPaddingDp: 9);
        pcUsbBtn.Click += (_, _) =>
        {
            EngineUiHelper.ShowPcUsbSetupDialog(this, _adbRunner, RefreshAllUi);
        };
        body.AddView(pcUsbBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 8)
        });

        MaterialButton resetKeysBtn = UiHelper.CreateOutlinedButton(
            this,
            "Reset Saved ADB Keys",
            UiHelper.ErrorColor(this),
            UiHelper.ErrorColor(this),
            9);
        resetKeysBtn.Click += (_, _) => ConfirmResetAdbKeys();
        body.AddView(resetKeysBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 8)
        });

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout shizukuRow, _, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Allow external Shizuku fallback",
            "Use external Shizuku automatically if already running while built-in ADB daemon is stopped.",
            _settings.AllowShizukuFallback,
            value =>
            {
                _settings.AllowShizukuFallback = value;
                _ = RefreshEngineStatusAsync();
            });
        body.AddView(shizukuRow);

        card.AddView(body);
        parent.AddView(card, CreateCardLayoutParams());
    }

    private void BuildAboutCard(LinearLayout parent)
    {
        parent.AddView(UiHelper.CreateSectionHeader(this, "About MGRSGDF"));

        MaterialCardView card = UiHelper.CreateCard(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };

        string version = PackageManagerHelper.GetPackageInfo(this, PackageName ?? "com.mgrsgdf.app")?.VersionName ?? "1.0.0";

        var title = new TextView(this)
        {
            Text = $"My Game Runs So GodDamn Fast (MGRSGDF) v{version}",
            TextSize = 15.5f
        };
        title.SetTextColor(UiHelper.OnSurfaceColor(this));
        title.SetTypeface(title.Typeface, TypefaceStyle.Bold);
        body.AddView(title);

        var desc = new TextView(this)
        {
            Text = "My Game Runs So GodDamn Fast — standalone low-RAM app freezer, minimal gaming home launcher, persistent Choreographer FPS counter, and self-contained Wireless ADB UID 2000 engine.",
            TextSize = 12.5f
        };
        desc.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        desc.SetPadding(0, UiHelper.Dp(this, 4), 0, UiHelper.Dp(this, 10));
        body.AddView(desc);

        var linksRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        linksRow.SetPadding(0, 0, 0, UiHelper.Dp(this, 8));

        MaterialButton supportMyhapprBtn = UiHelper.CreateFilledButton(
            this,
            "Support on Myhappr",
            UiHelper.TertiaryContainerColor(this),
            UiHelper.OnTertiaryContainerColor(this),
            verticalPaddingDp: 10,
            iconResId: Resource.Drawable.ic_bolt_24);
        supportMyhapprBtn.Click += (_, _) =>
            UiHelper.OpenExternalUrl(this, "https://myhappr.com/kelennaokerfygo", "Myhappr Support");
        linksRow.AddView(supportMyhapprBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 5)
        });

        MaterialButton discordBtn = UiHelper.CreateFilledButton(
            this,
            "Discord Channel",
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            verticalPaddingDp: 10,
            iconResId: Resource.Drawable.ic_sports_esports_24);
        discordBtn.Click += (_, _) =>
            UiHelper.OpenExternalUrl(this, "https://discord.gg/jnjh9JJSuX", "Discord Community");
        linksRow.AddView(discordBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            LeftMargin = UiHelper.Dp(this, 5)
        });
        body.AddView(linksRow);

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };

        MaterialButton creditsBtn = UiHelper.CreateTonalButton(this, "Open-Source Credits", 9);
        creditsBtn.Click += (_, _) =>
        {
            UiHelper.ShowAlert(
                this,
                "Open-Source Credits",
                "• Google Conscrypt (Apache-2.0) for Android TLS 1.3 & RFC 5705 keying export\n" +
                "• AOSP ADB Wireless Pairing protocol (SPAKE2/Ed25519 + AES-128-GCM)\n" +
                "• Material Components for Android & AndroidX AppCompat (Apache-2.0)\n" +
                "• RikkaW Shizuku API (Apache-2.0, optional fallback engine)");
        };
        row.AddView(creditsBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 6)
        });

        MaterialButton supportBtn = UiHelper.CreateOutlinedButton(this, "App Info", verticalPaddingDp: 9);
        supportBtn.Click += (_, _) =>
        {
            UiHelper.ShowAlert(
                this,
                "About This Build",
                "My Game Runs So GodDamn Fast (MGRSGDF)\n\n" +
                "100% local, ad-free, and offline — no telemetry, no cloud account, and no external helper app required.");
        };
        row.AddView(supportBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            LeftMargin = UiHelper.Dp(this, 6)
        });

        body.AddView(row);

        MaterialButton checkUpdateBtn = UiHelper.CreateTonalButton(
            this,
            "Check for Updates (GitHub)",
            10,
            Resource.Drawable.ic_refresh_24);
        checkUpdateBtn.Click += async (_, _) =>
        {
            checkUpdateBtn.Enabled = false;
            checkUpdateBtn.Text = "Checking GitHub...";
            try
            {
                AppUpdateCheckResult res = await AppUpdateChecker.CheckLatestAsync(this);
                AppUpdateChecker.ShowUpdateDialog(this, res);
            }
            finally
            {
                checkUpdateBtn.Enabled = true;
                checkUpdateBtn.Text = "Check for Updates (GitHub)";
            }
        };
        body.AddView(checkUpdateBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = UiHelper.Dp(this, 8)
        });

        MaterialButton tutorialBtn = UiHelper.CreateFilledButton(
            this,
            "Replay Interactive Tutorial",
            UiHelper.SecondaryContainerColor(this),
            UiHelper.OnSecondaryContainerColor(this),
            verticalPaddingDp: 10,
            iconResId: Resource.Drawable.ic_bolt_24);
        tutorialBtn.Click += (_, _) => StartActivity(new Intent(this, typeof(TutorialActivity)));
        body.AddView(tutorialBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = UiHelper.Dp(this, 8)
        });

        card.AddView(body);
        parent.AddView(card, CreateCardLayoutParams());
    }

    private void RefreshAllUi()
    {
        if (IsFinishing || IsDestroyed)
            return;

        string? primary = _settings.PrimaryTargetGame;
        if (string.IsNullOrWhiteSpace(primary))
        {
            _primaryGameValue.Text = "Primary Game: None selected";
        }
        else
        {
            string label = _freezeManager.GetAppDisplayName(primary);
            _primaryGameValue.Text = $"Primary Game: {label}";
        }

        int gameCount = _settings.GetTargetGames().Count;
        int whitelistCount = _settings.GetWhitelistedPackages().Count;
        _protectedCountValue.Text =
            $"{(string.IsNullOrWhiteSpace(primary) ? "Pick a game to unlock Boost" : primary)}\n" +
            $"Target games protected: {gameCount}  •  Custom whitelist: {whitelistCount}";

        string defaultHome = PackageManagerHelper.ResolveDefaultHomePackage(this) ?? "Not set";
        bool isGamingHome = LauncherHelper.IsGamingHomeDefault(this);
        _homeLauncherStatus.Text = isGamingHome
            ? "Current Default Home: MGRSGDF Home (Gaming Mode Active)"
            : $"Current Default Home: {defaultHome}";

        RefreshFpsStatusText();
        _ = RefreshEngineStatusAsync();
    }

    private void RefreshFpsStatusText()
    {
        bool canDraw = Settings.CanDrawOverlays(this);
        bool fpsRunning = FpsOverlayService.IsRunning;
        bool tempRunning = FpsOverlayService.IsTempRunning;

        _updatingFpsSwitch = true;
        _fpsMasterSwitch.Checked = fpsRunning;
        _updatingFpsSwitch = false;

        _updatingTempSwitch = true;
        _tempMasterSwitch.Checked = tempRunning;
        _updatingTempSwitch = false;

        string stateText;
        if (!canDraw)
        {
            stateText = "Overlay permission needed: Tap a switch to open Display over other apps.";
        }
        else if (fpsRunning && tempRunning)
        {
            stateText = "Overlay status: FPS + Temperature pills both active";
        }
        else if (fpsRunning)
        {
            stateText = "Overlay status: FPS pill active";
        }
        else if (tempRunning)
        {
            stateText = "Overlay status: Temperature pill active";
        }
        else
        {
            stateText = "Overlay status: Both OFF (0% CPU/RAM overhead)";
        }

        _fpsPermissionStatus.Text = stateText;
        _fpsPermissionStatus.SetTextColor(canDraw
            ? ((fpsRunning || tempRunning) ? UiHelper.SecondaryColor(this) : UiHelper.OnSurfaceVariantColor(this))
            : UiHelper.ErrorColor(this));

        _fpsCornerValue.Text = $"Current: {FormatCornerName(_settings.OverlayCorner)}";
        _tempCornerValue.Text = $"Current: {FormatCornerName(_settings.TempOverlayCorner)}";
        _fpsTextSizeValue.Text = $"Pill text size: {_settings.FpsOverlayTextSizeSp} sp";
        _fpsOpacityValue.Text = $"Pill opacity: {_settings.FpsOverlayOpacityPercent}%";
    }

    private async Task RefreshEngineStatusAsync()
    {
        try
        {
            ShellStatusInfo status = await _adbRunner.GetStatusAsync();
            if (IsFinishing || IsDestroyed)
                return;

            RunOnUiThread(() =>
            {
                _engineStatusTitle.Text = status.Summary;
                _engineStatusTitle.SetTextColor(status.IsAvailable
                    ? UiHelper.SecondaryColor(this)
                    : UiHelper.ErrorColor(this));

                (string? host, int port) = _adbRunner.GetLastConnectEndpoint();
                string endpointNote = !string.IsNullOrWhiteSpace(host) && port > 0
                    ? $"\nLast ADB endpoint: {host}:{port}"
                    : string.Empty;
                string keyNote = _adbRunner.KeyManager.HasStoredKey()
                    ? "\nRSA-2048 ADB identity: Stored"
                    : "\nRSA-2048 ADB identity: Generated on first pair";

                _engineStatusDetails.Text = $"{status.Details}{endpointNote}{keyNote}";
            });
        }
        catch (Exception ex)
        {
            if (!IsFinishing && !IsDestroyed)
            {
                RunOnUiThread(() =>
                {
                    _engineStatusTitle.Text = "Engine Check Failed";
                    _engineStatusDetails.Text = ex.Message;
                });
            }
        }
    }

    private LinearLayout BuildCornerPickerRow(string title, bool isTemp, out TextView valueView)
    {
        var cornerRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        cornerRow.SetGravity(GravityFlags.CenterVertical);
        cornerRow.SetPadding(0, UiHelper.Dp(this, 8), 0, UiHelper.Dp(this, 8));

        var cornerCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var cornerTitle = new TextView(this) { Text = title, TextSize = 14.5f };
        cornerTitle.SetTextColor(UiHelper.OnSurfaceColor(this));
        cornerTitle.SetTypeface(cornerTitle.Typeface, TypefaceStyle.Bold);
        cornerCol.AddView(cornerTitle);

        valueView = new TextView(this) { TextSize = 12.5f };
        valueView.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        cornerCol.AddView(valueView);

        cornerRow.AddView(cornerCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        MaterialButton pickCornerBtn = UiHelper.CreateOutlinedButton(this, "Change Corner", verticalPaddingDp: 7);
        pickCornerBtn.Click += (_, _) => ShowCornerPickerDialog(isTemp);
        cornerRow.AddView(pickCornerBtn);
        return cornerRow;
    }

    private void ShowCornerPickerDialog(bool isTemp)
    {
        (FpsOverlayCorner Corner, string Label)[] options =
        {
            (FpsOverlayCorner.TopLeft, "Top Left"),
            (FpsOverlayCorner.TopCenter, "Top Center"),
            (FpsOverlayCorner.TopRight, "Top Right"),
            (FpsOverlayCorner.BottomLeft, "Bottom Left"),
            (FpsOverlayCorner.BottomCenter, "Bottom Center"),
            (FpsOverlayCorner.BottomRight, "Bottom Right")
        };

        string[] labels = options.Select(o => o.Label).ToArray();
        FpsOverlayCorner currentCorner = isTemp ? _settings.TempOverlayCorner : _settings.OverlayCorner;
        int current = Array.FindIndex(options, o => o.Corner == currentCorner);
        if (current < 0)
            current = 0;

        new MaterialAlertDialogBuilder(this)
            .SetTitle(isTemp ? "Temperature Pill Position" : "FPS Pill Position")
            ?.SetSingleChoiceItems(labels, current, (sender, args) =>
            {
                if (args.Which < 0 || args.Which >= options.Length)
                    return;

                FpsOverlayCorner corner = options[args.Which].Corner;
                if (isTemp)
                {
                    _settings.TempOverlayCorner = corner;
                }
                else
                {
                    _settings.OverlayCorner = corner;
                }

                FpsOverlayService.RefreshAppearance(this);
                RefreshFpsStatusText();
                if (sender is AndroidX.AppCompat.App.AlertDialog dlg)
                    dlg.Dismiss();
            })
            ?.SetNegativeButton("Cancel", (_, _) => { })
            ?.Show();
    }

    private void ShowOverlayPermissionPrompt()
    {
        new MaterialAlertDialogBuilder(this)
            .SetTitle("Overlay Permission Required")
            ?.SetMessage("Grant 'Display over other apps' permission to show the floating FPS counter over games.")
            ?.SetNegativeButton("Cancel", (_, _) => { })
            ?.SetPositiveButton("Open Permission Settings", (_, _) =>
            {
                FpsOverlayService.RequestOverlayPermission(this);
            })
            ?.Show();
    }

    private void ConfirmResetAdbKeys()
    {
        new MaterialAlertDialogBuilder(this)
            .SetTitle("Reset ADB Keys?")
            ?.SetMessage("This stops the running ShellUserService daemon and deletes the saved RSA-2048 Wireless ADB key. You will need to pair Wireless Debugging again.")
            ?.SetNegativeButton("Cancel", (_, _) => { })
            ?.SetPositiveButton("Reset Keys", async (_, _) =>
            {
                await _adbRunner.ResetAdbKeysAsync();
                RefreshAllUi();
                Toast.MakeText(this, "Saved ADB keys cleared.", ToastLength.Short)?.Show();
            })
            ?.Show();
    }

    private LinearLayout.LayoutParams CreateCardLayoutParams()
        => new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 10)
        };

    private static string FormatCornerName(FpsOverlayCorner corner) => corner switch
    {
        FpsOverlayCorner.TopLeft => "Top Left",
        FpsOverlayCorner.TopCenter => "Top Center",
        FpsOverlayCorner.TopRight => "Top Right",
        FpsOverlayCorner.BottomLeft => "Bottom Left",
        FpsOverlayCorner.BottomCenter => "Bottom Center",
        FpsOverlayCorner.BottomRight => "Bottom Right",
        _ => "Top Right"
    };
}
