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
using Google.Android.Material.AppBar;
using Google.Android.Material.BottomNavigation;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.CheckBox;
using Google.Android.Material.Chip;
using Google.Android.Material.Dialog;
using Google.Android.Material.FloatingActionButton;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.Slider;
using MGRSGDF.Adb;
using ColorStateList = Android.Content.Res.ColorStateList;
using ContextThemeWrapper = AndroidX.AppCompat.View.ContextThemeWrapper;

namespace MGRSGDF;

[Activity(
    Label = "My Game Runs So GodDamn Fast",
    Exported = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden,
    Theme = "@style/Theme.MGRSGDF")]
[IntentFilter(
    new[] { Intent.ActionMain },
    Categories = new[] { Intent.CategoryLauncher })]
public sealed class MainActivity : AppCompatActivity
{
    private const int ShizukuPermissionRequestCode = 2001;
    private const int MenuRefreshId = 1001;
    private const int MenuSettingsId = 1002;
    private const int MenuTutorialId = 1003;
    private const int TabBoostId = 2001;
    private const int TabAppsId = 2002;
    private const int TabFpsId = 2003;
    private const int TabMonitorId = 2004;

    private AppSettings _settings = null!;
    private AdbShellRunner _adbRunner = null!;
    private FreezeManager _freezeManager = null!;
    private GameProfileManager _profileManager = null!;
    private ThermalMonitor _thermalMonitor = null!;
    private AudioReactiveController _audioController = null!;

    private readonly HashSet<string> _selectedPackages = new(StringComparer.Ordinal);
    private IReadOnlyList<FreezableAppInfo> _allApps = Array.Empty<FreezableAppInfo>();
    private readonly List<FreezableAppInfo> _filteredApps = new();

    private MaterialToolbar _toolbar = null!;
    private BottomNavigationView _bottomNav = null!;
    private ExtendedFloatingActionButton _boostFab = null!;
    private ScrollView _boostTabContainer = null!;
    private LinearLayout _appsTabContainer = null!;
    private ScrollView _fpsTabContainer = null!;
    private ScrollView _monitorTabContainer = null!;
    private int _activeTabId = TabBoostId;

    // Boost dashboard controls
    private MaterialCardView _engineCard = null!;
    private TextView _engineTitleView = null!;
    private TextView _engineDetailView = null!;
    private ImageView _engineIconView = null!;
    private MaterialButton _pairEngineButton = null!;
    private MaterialButton _startEngineButton = null!;
    private MaterialButton _devOptionsButton = null!;

    private ImageView _targetGameIconView = null!;
    private TextView _targetGameTitleView = null!;
    private TextView _targetGamePkgView = null!;
    private MaterialButton _pickTargetGameButton = null!;
    private MaterialButton _launchTargetGameButton = null!;

    private MaterialCardView _boostFpsPod = null!;
    private TextView _quickFpsStatusView = null!;
    private MaterialCardView _boostTempPod = null!;
    private TextView _quickTempStatusView = null!;

    private MaterialCardView _sessionCard = null!;
    private TextView _sessionTitleView = null!;
    private TextView _sessionSummaryView = null!;
    private MaterialButton _restoreButton = null!;

    // Apps tab controls
    private EditText _searchInput = null!;
    private Chip _oemBloatChip = null!;
    private Chip _selectAllChip = null!;
    private Chip _selectionCountChip = null!;
    private ListView _appsListView = null!;
    private AppListAdapter _appAdapter = null!;

    // Overlays tab controls (FPS + Temp)
    private TextView _fpsTabStatusTitle = null!;
    private TextView _fpsTabStatusDetail = null!;
    private MaterialSwitch _fpsTabSwitch = null!;
    private MaterialSwitch _tempTabSwitch = null!;
    private MaterialButton _fpsTabPermButton = null!;
    private TextView _fpsBatteryStatusView = null!;
    private MaterialButton _fpsBatteryButton = null!;
    private MaterialSwitch _fpsKeepExitSwitch = null!;
    private MaterialSwitch _fpsBootResumeSwitch = null!;
    private MaterialSwitch _fpsLockTouchSwitch = null!;
    private MaterialSwitch _fpsAutoStartSwitch = null!;
    private readonly Dictionary<FpsOverlayCorner, Chip> _cornerChips = new();
    private readonly Dictionary<FpsOverlayCorner, Chip> _tempCornerChips = new();
    private TextView _fpsSizeLabel = null!;
    private Slider _fpsSizeSlider = null!;
    private TextView _fpsOpacityLabel = null!;
    private Slider _fpsOpacitySlider = null!;

    // Monitor tab controls (Thermal, Audio-Reactive, Game Profiles, Live Log)
    private TextView _thermalHeroTempView = null!;
    private TextView _thermalStatusTitle = null!;
    private TextView _thermalStatusDetail = null!;
    private TextView _thermalZonesView = null!;
    private MaterialSwitch _monitorTempPillSwitch = null!;
    private MaterialSwitch _thermalAlertsSwitch = null!;
    private TextView _thermalTempLabel = null!;
    private Slider _thermalTempSlider = null!;

    private TextView _audioStateDetail = null!;
    private MaterialSwitch _audioReactiveSwitch = null!;
    private MaterialSwitch _audioGovernorSwitch = null!;

    private TextView _profilesSummaryView = null!;
    private MaterialSwitch _liveToastsSwitch = null!;
    private TextView _logOutputView = null!;
    private ScrollView _logScrollView = null!;

    private bool _suppressUiCallbacks;
    private bool _isBusy;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AppBootstrap.EnsureInitialized(this);

        _settings = new AppSettings(this);
        _adbRunner = new AdbShellRunner(this, _settings);
        _freezeManager = new FreezeManager(this, _adbRunner, _settings);
        _profileManager = new GameProfileManager(this, _settings);
        _thermalMonitor = new ThermalMonitor(this, _settings);
        _audioController = new AudioReactiveController(this, _settings, _adbRunner);
        _audioController.SetEnabled(_settings.AudioReactiveEnabled);

        foreach (string pkg in _settings.GetSelectedFreezePackages())
        {
            _selectedPackages.Add(pkg);
        }

        _adbRunner.StatusChanged += OnExternalStatusChanged;
        AdbPairingService.PairingStateChanged += OnExternalStatusChanged;
        FpsOverlayService.RunningStateChanged += OnOverlayStatusChanged;
        _thermalMonitor.SnapshotUpdated += OnThermalSnapshotUpdated;
        _audioController.BoostStateChanged += OnAudioBoostStateChanged;
        MgrsgdfEventLog.EntryAdded += OnLogEntryAdded;
        MgrsgdfEventLog.Cleared += OnLogCleared;

        UiHelper.ApplySystemBars(this, UiHelper.SurfaceColor(this));
        SetContentView(BuildMainLayout());
        _boostTabContainer.Post(() => _boostTabContainer.ScrollTo(0, 0));

        LoadAppsList();
        RefreshDashboardUi();
        RefreshMonitorUi();
        _ = RefreshEngineStatusAsync();
        _ = _thermalMonitor.SampleAsync(_adbRunner);
        CheckIntentForManualPairing(Intent);

        if (!_settings.HasCompletedTutorial && string.IsNullOrWhiteSpace(_settings.PrimaryTargetGame))
        {
            StartActivity(new Intent(this, typeof(TutorialActivity)));
        }
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        CheckIntentForManualPairing(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();

        if (_bottomNav.SelectedItemId != _activeTabId)
        {
            _bottomNav.SelectedItemId = _activeTabId;
        }

        LoadAppsList();
        RefreshDashboardUi();
        RefreshMonitorUi();
        _audioController.SetEnabled(_settings.AudioReactiveEnabled);
        _ = RefreshEngineStatusAsync();
        _ = _thermalMonitor.SampleAsync(_adbRunner);
    }

    protected override void OnDestroy()
    {
        _adbRunner.StatusChanged -= OnExternalStatusChanged;
        AdbPairingService.PairingStateChanged -= OnExternalStatusChanged;
        FpsOverlayService.RunningStateChanged -= OnOverlayStatusChanged;
        _thermalMonitor.SnapshotUpdated -= OnThermalSnapshotUpdated;
        _audioController.BoostStateChanged -= OnAudioBoostStateChanged;
        MgrsgdfEventLog.EntryAdded -= OnLogEntryAdded;
        MgrsgdfEventLog.Cleared -= OnLogCleared;
        _audioController.Dispose();
        _thermalMonitor.Dispose();
        _adbRunner.Dispose();
        base.OnDestroy();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == ShizukuPermissionRequestCode)
        {
            RefreshDashboardUi();
            _ = RefreshEngineStatusAsync();
            return;
        }

        EngineUiHelper.HandleNotificationPermissionResult(this, requestCode, _adbRunner, () =>
        {
            RefreshDashboardUi();
            _ = RefreshEngineStatusAsync();
        });
    }

    private void CheckIntentForManualPairing(Intent? intent)
    {
        if (intent?.GetBooleanExtra(AdbPairingService.ExtraManualPairingDialog, false) != true)
            return;

        intent.RemoveExtra(AdbPairingService.ExtraManualPairingDialog);
        EngineUiHelper.ShowPairWirelessDebuggingDialog(this, _adbRunner, () =>
        {
            RefreshDashboardUi();
            _ = RefreshEngineStatusAsync();
        });
    }

    private void OnOverlayStatusChanged(object? sender, EventArgs e)
    {
        if (IsFinishing || IsDestroyed)
            return;

        RunOnUiThread(RefreshFpsUi);
    }

    private void OnExternalStatusChanged(object? sender, EventArgs e)
    {
        if (IsFinishing || IsDestroyed)
            return;

        RunOnUiThread(() =>
        {
            RefreshFpsUi();
            _ = RefreshEngineStatusAsync();
        });
    }

    private View BuildMainLayout()
    {
        var root = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        root.SetBackgroundColor(UiHelper.BackgroundColor(this));
        UiHelper.ApplySystemBarInsetsPadding(root, 0);

        _toolbar = new MaterialToolbar(this)
        {
            Title = "MGRSGDF",
            Subtitle = "My Game Runs So GodDamn Fast"
        };
        _toolbar.SetBackgroundColor(UiHelper.SurfaceColor(this));
        _toolbar.SetTitleTextColor(UiHelper.OnSurfaceColor(this));
        _toolbar.SetSubtitleTextColor(UiHelper.OnSurfaceVariantColor(this));

        IMenu? topMenu = _toolbar.Menu;
        IMenuItem? tutorialItem = topMenu?.Add(IMenu.None, MenuTutorialId, 0, "Tutorial");
        tutorialItem?.SetIcon(Resource.Drawable.ic_bolt_24);
        tutorialItem?.SetShowAsAction(ShowAsAction.IfRoom);

        IMenuItem? refreshItem = topMenu?.Add(IMenu.None, MenuRefreshId, 1, "Refresh");
        refreshItem?.SetIcon(Resource.Drawable.ic_refresh_24);
        refreshItem?.SetShowAsAction(ShowAsAction.IfRoom);

        IMenuItem? settingsItem = topMenu?.Add(IMenu.None, MenuSettingsId, 2, "Settings");
        settingsItem?.SetIcon(Resource.Drawable.ic_tune_24);
        settingsItem?.SetShowAsAction(ShowAsAction.Always);

        _toolbar.MenuItemClick += (_, args) =>
        {
            int itemId = args.Item?.ItemId ?? 0;
            if (itemId == MenuTutorialId)
            {
                StartActivity(new Intent(this, typeof(TutorialActivity)));
            }
            else if (itemId == MenuRefreshId)
            {
                LoadAppsList();
                RefreshDashboardUi();
                _ = RefreshEngineStatusAsync();
                Toast.MakeText(this, "Refreshed status and app list.", ToastLength.Short)?.Show();
            }
            else if (itemId == MenuSettingsId)
            {
                StartActivity(new Intent(this, typeof(SettingsActivity)));
            }
        };

        root.AddView(_toolbar, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        var stage = new FrameLayout(this);

        _boostTabContainer = BuildBoostTabView();
        stage.AddView(_boostTabContainer, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));

        _appsTabContainer = BuildAppsTabView();
        _appsTabContainer.Visibility = ViewStates.Gone;
        stage.AddView(_appsTabContainer, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));

        _fpsTabContainer = BuildFpsTabView();
        _fpsTabContainer.Visibility = ViewStates.Gone;
        stage.AddView(_fpsTabContainer, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));

        _monitorTabContainer = BuildMonitorTabView();
        _monitorTabContainer.Visibility = ViewStates.Gone;
        stage.AddView(_monitorTabContainer, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));

        _boostFab = new ExtendedFloatingActionButton(this)
        {
            Text = "Boost & Launch",
            BackgroundTintList = ColorStateList.ValueOf(UiHelper.PrimaryContainerColor(this))
        };
        _boostFab.SetIconResource(Resource.Drawable.ic_play_arrow_24);
        _boostFab.SetTextColor(UiHelper.OnPrimaryContainerColor(this));
        _boostFab.IconTint = ColorStateList.ValueOf(UiHelper.OnPrimaryContainerColor(this));
        _boostFab.Click += async (_, _) => await BoostAndLaunchAsync();

        var fabParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.End,
            RightMargin = UiHelper.Dp(this, 16),
            BottomMargin = UiHelper.Dp(this, 16)
        };
        stage.AddView(_boostFab, fabParams);

        root.AddView(stage, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            0,
            1f));

        _bottomNav = new BottomNavigationView(this);
        _bottomNav.SetBackgroundColor(UiHelper.SurfaceContainerColor(this));

        IMenu navMenu = _bottomNav.Menu;
        navMenu.Add(IMenu.None, TabBoostId, 0, "Boost")?.SetIcon(Resource.Drawable.ic_bolt_24);
        navMenu.Add(IMenu.None, TabAppsId, 1, "Apps")?.SetIcon(Resource.Drawable.ic_apps_24);
        navMenu.Add(IMenu.None, TabFpsId, 2, "Overlays")?.SetIcon(Resource.Drawable.ic_speed_24);
        navMenu.Add(IMenu.None, TabMonitorId, 3, "Monitor")?.SetIcon(Resource.Drawable.ic_thermostat_24);

        _bottomNav.SelectedItemId = TabBoostId;
        _bottomNav.ItemSelected += (_, args) =>
        {
            SwitchToTab(args.Item.ItemId);
            args.Handled = true;
        };

        root.AddView(_bottomNav, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        return root;
    }

    private void SwitchToTab(int tabId)
    {
        _activeTabId = tabId;
        _boostTabContainer.Visibility = tabId == TabBoostId ? ViewStates.Visible : ViewStates.Gone;
        _appsTabContainer.Visibility = tabId == TabAppsId ? ViewStates.Visible : ViewStates.Gone;
        _fpsTabContainer.Visibility = tabId == TabFpsId ? ViewStates.Visible : ViewStates.Gone;
        _monitorTabContainer.Visibility = tabId == TabMonitorId ? ViewStates.Visible : ViewStates.Gone;

        if (tabId == TabFpsId)
        {
            _boostFab.Hide();
            RefreshFpsUi();
            _fpsTabContainer.Post(() => _fpsTabContainer.ScrollTo(0, 0));
        }
        else if (tabId == TabMonitorId)
        {
            _boostFab.Hide();
            RefreshMonitorUi();
            _ = _thermalMonitor.SampleAsync(_adbRunner);
            _monitorTabContainer.Post(() => _monitorTabContainer.ScrollTo(0, 0));
        }
        else
        {
            _boostFab.Show();
            if (tabId == TabBoostId)
            {
                _boostTabContainer.Post(() => _boostTabContainer.ScrollTo(0, 0));
            }
        }
    }

    private ScrollView BuildBoostTabView()
    {
        ScrollView scroll = UiHelper.CreateTopAnchoredScrollView(this);
        var content = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            FocusableInTouchMode = true
        };
        int pad = UiHelper.Dp(this, 16);
        int gap = UiHelper.Dp(this, 10);
        content.SetPadding(pad, UiHelper.Dp(this, 8), pad, UiHelper.Dp(this, 78));

        // 1. Expressive Material You Target Game Card (28dp + squircle action button)
        MaterialCardView gameCard = UiHelper.CreateCard(
            this,
            paddingDp: 16,
            cornerRadiusDp: 28,
            backgroundColor: UiHelper.SurfaceContainerHighColor(this));
        var gameBody = new LinearLayout(this) { Orientation = Orientation.Vertical };

        var gameHeader = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        gameHeader.SetGravity(GravityFlags.CenterVertical);

        int iconSize = UiHelper.Dp(this, 48);
        _targetGameIconView = new ImageView(this);
        _targetGameIconView.SetScaleType(ImageView.ScaleType.FitCenter);
        gameHeader.AddView(_targetGameIconView, new LinearLayout.LayoutParams(iconSize, iconSize)
        {
            RightMargin = UiHelper.Dp(this, 14)
        });

        var gameCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _targetGameTitleView = new TextView(this) { TextSize = 18f };
        _targetGameTitleView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _targetGameTitleView.SetTextColor(UiHelper.OnSurfaceColor(this));
        gameCol.AddView(_targetGameTitleView);

        _targetGamePkgView = new TextView(this) { TextSize = 12f };
        _targetGamePkgView.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        _targetGamePkgView.SetPadding(0, UiHelper.Dp(this, 2), 0, 0);
        gameCol.AddView(_targetGamePkgView);

        gameHeader.AddView(gameCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 8)
        });

        _launchTargetGameButton = UiHelper.CreateSquircleActionButton(
            this,
            Resource.Drawable.ic_play_arrow_24,
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            "Launch Target Game");
        _launchTargetGameButton.Click += (_, _) =>
        {
            string? pkg = _settings.PrimaryTargetGame;
            if (string.IsNullOrWhiteSpace(pkg) || !LauncherHelper.LaunchAppAndTrimMemory(this, pkg))
            {
                UiHelper.ShowAlert(this, "Target Game", "Select an installed game first.");
            }
        };
        gameHeader.AddView(_launchTargetGameButton);
        gameBody.AddView(gameHeader);

        var gameBtnRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        gameBtnRow.SetPadding(0, UiHelper.Dp(this, 12), 0, 0);

        _pickTargetGameButton = UiHelper.CreateTonalButton(
            this,
            "Pick Target Game",
            verticalPaddingDp: 9,
            iconResId: Resource.Drawable.ic_sports_esports_24);
        _pickTargetGameButton.Click += (_, _) =>
        {
            EngineUiHelper.ShowPrimaryTargetGameDialog(this, _freezeManager, _settings, () =>
            {
                LoadAppsList();
                RefreshDashboardUi();
            });
        };
        gameBtnRow.AddView(_pickTargetGameButton, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 8)
        });

        MaterialButton profileBtn = UiHelper.CreateFilledButton(
            this,
            "Tune Profile",
            UiHelper.TertiaryContainerColor(this),
            UiHelper.OnTertiaryContainerColor(this),
            verticalPaddingDp: 9,
            iconResId: Resource.Drawable.ic_tune_24);
        profileBtn.Click += (_, _) =>
        {
            string? pkg = _settings.PrimaryTargetGame;
            if (string.IsNullOrWhiteSpace(pkg))
            {
                UiHelper.ShowAlert(this, "Target Game", "Select a game first to tune its profile.");
                return;
            }
            GameProfileDialogHelper.ShowEditor(this, _freezeManager, _profileManager, pkg, RefreshMonitorUi);
        };
        gameBtnRow.AddView(profileBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        gameBody.AddView(gameBtnRow);
        gameCard.AddView(gameBody);
        content.AddView(gameCard, CardParams(gap));

        // 2. Shell Engine Status Card (28dp + scalloped badge + pastel buttons)
        _engineCard = UiHelper.CreateCard(this, paddingDp: 16, cornerRadiusDp: 28);
        var engineBody = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout engineHeader, ImageView engineIcon, TextView engineTitle, TextView engineDetail) =
            UiHelper.CreateCardIconHeader(
                this,
                Resource.Drawable.ic_terminal_24,
                UiHelper.TertiaryContainerColor(this),
                UiHelper.OnTertiaryContainerColor(this),
                "Checking built-in ADB engine...",
                "Inspecting local daemon and saved identity...",
                scalloped: true);
        _engineIconView = engineIcon;
        _engineTitleView = engineTitle;
        _engineDetailView = engineDetail;
        engineBody.AddView(engineHeader);

        var engineBtnRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        engineBtnRow.SetPadding(0, UiHelper.Dp(this, 10), 0, 0);

        _pairEngineButton = UiHelper.CreateFilledButton(
            this,
            "Pair ADB",
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            verticalPaddingDp: 9);
        _pairEngineButton.Click += (_, _) =>
        {
            EngineUiHelper.StartWirelessPairingFlow(this, _adbRunner, () =>
            {
                RefreshDashboardUi();
                _ = RefreshEngineStatusAsync();
            });
        };
        engineBtnRow.AddView(_pairEngineButton, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 8)
        });

        _startEngineButton = UiHelper.CreateTonalButton(this, "Start Engine", 9);
        _startEngineButton.Click += async (_, _) => await StartEngineClickedAsync();
        engineBtnRow.AddView(_startEngineButton, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        engineBody.AddView(engineBtnRow);

        var devAndPcRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        devAndPcRow.SetPadding(0, UiHelper.Dp(this, 8), 0, 0);

        _devOptionsButton = UiHelper.CreateOutlinedButton(
            this,
            "Wireless Settings",
            verticalPaddingDp: 8,
            iconResId: Resource.Drawable.ic_tune_24);
        _devOptionsButton.Click += (_, _) =>
        {
            if (!AdbShellRunner.OpenWirelessDebuggingSettings(this))
            {
                UiHelper.ShowAlert(this, "Developer Options", "Enable Developer Options in Android Settings -> About phone -> Build number.");
            }
        };
        devAndPcRow.AddView(_devOptionsButton, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 6)
        });

        MaterialButton pcSetupBtn = UiHelper.CreateOutlinedButton(
            this,
            "PC USB (No Wi-Fi)",
            UiHelper.OutlineColor(this),
            UiHelper.TertiaryColor(this),
            verticalPaddingDp: 8,
            iconResId: Resource.Drawable.ic_terminal_24);
        pcSetupBtn.Click += (_, _) =>
        {
            EngineUiHelper.ShowPcUsbSetupDialog(this, _adbRunner, () =>
            {
                RefreshDashboardUi();
                _ = RefreshEngineStatusAsync();
            });
        };
        devAndPcRow.AddView(pcSetupBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            LeftMargin = UiHelper.Dp(this, 6)
        });

        engineBody.AddView(devAndPcRow);

        _engineCard.AddView(engineBody);
        content.AddView(_engineCard, CardParams(gap));

        // 3. Connected Material You Dual-Pod Overlay Pill (FPS + Temp side-by-side)
        MaterialCardView dualPillOuter = UiHelper.CreateCard(
            this,
            paddingDp: 8,
            cornerRadiusDp: 32,
            backgroundColor: UiHelper.SurfaceContainerColor(this),
            outlined: true);
        var dualRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };

        (_boostFpsPod, _quickFpsStatusView) = BuildOverlayPod(
            Resource.Drawable.ic_speed_24,
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            "FPS Pill",
            "Off",
            () => OnFpsToggleChanged(!FpsOverlayService.IsRunning));
        dualRow.AddView(_boostFpsPod, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 6)
        });

        (_boostTempPod, _quickTempStatusView) = BuildOverlayPod(
            Resource.Drawable.ic_thermostat_24,
            UiHelper.TertiaryContainerColor(this),
            UiHelper.OnTertiaryContainerColor(this),
            "Temp Pill",
            "Off",
            () => OnTempToggleChanged(!FpsOverlayService.IsTempRunning));
        dualRow.AddView(_boostTempPod, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            LeftMargin = UiHelper.Dp(this, 6)
        });

        dualPillOuter.AddView(dualRow);
        content.AddView(dualPillOuter, CardParams(gap));

        // 4. Session & Emergency Restore Card
        _sessionCard = UiHelper.CreateCard(this, paddingDp: 16, cornerRadiusDp: 28);
        var sessionBody = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout sessHeader, _, TextView sessTitle, TextView sessSub) = UiHelper.CreateCardIconHeader(
            this,
            Resource.Drawable.ic_restore_24,
            UiHelper.SurfaceContainerHighColor(this),
            UiHelper.OnSurfaceVariantColor(this),
            "Session Recovery",
            "No active frozen session.");
        _sessionTitleView = sessTitle;
        _sessionSummaryView = sessSub;
        sessionBody.AddView(sessHeader);

        _restoreButton = UiHelper.CreateOutlinedButton(
            this,
            "Unfreeze All & Restore Permissions",
            UiHelper.OutlineVariantColor(this),
            UiHelper.OnSurfaceColor(this),
            verticalPaddingDp: 9,
            iconResId: Resource.Drawable.ic_restore_24);
        _restoreButton.Click += async (_, _) => await EmergencyRestoreAsync();
        sessionBody.AddView(_restoreButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = UiHelper.Dp(this, 10)
        });

        _sessionCard.AddView(sessionBody);
        content.AddView(_sessionCard, CardParams(0));

        scroll.AddView(content);
        return scroll;
    }

    private LinearLayout BuildAppsTabView()
    {
        var tabRoot = new LinearLayout(this) { Orientation = Orientation.Vertical };
        int padH = UiHelper.Dp(this, 16);

        var header = new LinearLayout(this) { Orientation = Orientation.Vertical };
        header.SetPadding(padH, UiHelper.Dp(this, 10), padH, UiHelper.Dp(this, 6));

        (MaterialCardView searchBar, EditText searchInput, _) =
            UiHelper.CreateSearchBar(this, "Search apps to freeze...");
        _searchInput = searchInput;
        _searchInput.TextChanged += (_, _) => ApplyFilter();
        header.AddView(searchBar, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        var chipScroll = new HorizontalScrollView(this)
        {
            HorizontalScrollBarEnabled = false
        };
        chipScroll.SetPadding(0, UiHelper.Dp(this, 8), 0, UiHelper.Dp(this, 4));

        var chipGroup = new ChipGroup(this) { SingleLine = true };
        chipGroup.ChipSpacingHorizontal = UiHelper.Dp(this, 8);

        _oemBloatChip = UiHelper.CreateFilterChip(this, "OEM bloat", _settings.IncludeUpdatedSystemApps, value =>
        {
            if (_suppressUiCallbacks)
                return;
            _settings.IncludeUpdatedSystemApps = value;
            LoadAppsList();
        });
        chipGroup.AddView(_oemBloatChip);

        _selectAllChip = UiHelper.CreateFilterChip(this, "Select all", false, OnSelectAllChipChanged);
        chipGroup.AddView(_selectAllChip);

        _selectionCountChip = new Chip(new ContextThemeWrapper(this, Resource.Style.Widget_Material3_Chip_Assist))
        {
            Text = "0 selected",
            Clickable = false,
            Checkable = false,
            ChipBackgroundColor = ColorStateList.ValueOf(UiHelper.SecondaryContainerColor(this))
        };
        _selectionCountChip.SetTextColor(UiHelper.OnSecondaryContainerColor(this));
        chipGroup.AddView(_selectionCountChip);

        chipScroll.AddView(chipGroup);
        header.AddView(chipScroll);
        tabRoot.AddView(header);

        _appsListView = new ListView(this)
        {
            DividerHeight = 0,
            Divider = null
        };
        _appsListView.SetClipToPadding(false);

        var footerSpacer = new View(this)
        {
            LayoutParameters = new AbsListView.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                UiHelper.Dp(this, 96))
        };
        _appsListView.AddFooterView(footerSpacer, null, false);

        _appAdapter = new AppListAdapter(this, _filteredApps, _selectedPackages);
        _appsListView.Adapter = _appAdapter;

        _appsListView.ItemClick += (_, args) =>
        {
            int dataIndex = args.Position - _appsListView.HeaderViewsCount;
            if (dataIndex < 0 || dataIndex >= _filteredApps.Count)
                return;

            string pkg = _filteredApps[dataIndex].PackageName;
            if (!_selectedPackages.Add(pkg))
                _selectedPackages.Remove(pkg);

            _settings.SetSelectedFreezePackages(_selectedPackages);
            UpdateSelectionCounterAndSelectAll();
            _appAdapter.NotifyDataSetChanged();
        };

        tabRoot.AddView(_appsListView, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            0,
            1f));

        return tabRoot;
    }

    private ScrollView BuildFpsTabView()
    {
        ScrollView scroll = UiHelper.CreateTopAnchoredScrollView(this);
        var content = new LinearLayout(this) { Orientation = Orientation.Vertical };
        int pad = UiHelper.Dp(this, 16);
        int gap = UiHelper.Dp(this, 12);
        content.SetPadding(pad, UiHelper.Dp(this, 12), pad, UiHelper.Dp(this, 28));

        // 1. Live Floating Overlays Card (FPS + Temp)
        MaterialCardView statusCard = UiHelper.CreateCard(this, paddingDp: 18, cornerRadiusDp: 28);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout heroHeader, _, TextView fpsTitle, TextView fpsDetail) = UiHelper.CreateCardIconHeader(
            this,
            Resource.Drawable.ic_speed_24,
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            "Floating Overlays",
            "FPS & Temperature counters",
            scalloped: true);
        _fpsTabStatusTitle = fpsTitle;
        _fpsTabStatusDetail = fpsDetail;
        body.AddView(heroHeader);

        body.AddView(MarginTop(UiHelper.CreateDivider(this), 12));

        MaterialSwitch toggleSwitch = null!;
        (LinearLayout toggleRow, toggleSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Floating FPS Pill",
            "Choreographer FPS counter over games and apps.",
            FpsOverlayService.IsRunning,
            OnFpsToggleChanged);
        _fpsTabSwitch = toggleSwitch;
        body.AddView(toggleRow);

        body.AddView(UiHelper.CreateDivider(this));

        (LinearLayout tempToggleRow, MaterialSwitch tempSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Floating Temperature Pill",
            "Live device °C pill right over your game alongside FPS.",
            FpsOverlayService.IsTempRunning,
            OnTempToggleChanged);
        _tempTabSwitch = tempSwitch;
        body.AddView(tempToggleRow);

        _fpsTabPermButton = UiHelper.CreateFilledButton(
            this,
            "Grant Display Over Other Apps",
            verticalPaddingDp: 10,
            iconResId: Resource.Drawable.ic_shield_24);
        _fpsTabPermButton.Click += (_, _) => FpsOverlayService.RequestOverlayPermission(this);
        body.AddView(_fpsTabPermButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = UiHelper.Dp(this, 8)
        });

        statusCard.AddView(body);
        content.AddView(statusCard, CardParams(gap));

        // 2. Persistence ("Never Go Away") Card
        MaterialCardView persistCard = UiHelper.CreateCard(this, paddingDp: 16, cornerRadiusDp: 20);
        var pBody = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout pHeader, _, _, TextView pSub) = UiHelper.CreateCardIconHeader(
            this,
            Resource.Drawable.ic_shield_24,
            UiHelper.SecondaryContainerColor(this),
            UiHelper.OnSecondaryContainerColor(this),
            "Keep Overlay Alive",
            "Background survival & automatic revival");
        _fpsBatteryStatusView = pSub;
        pBody.AddView(pHeader);

        _fpsBatteryButton = UiHelper.CreateTonalButton(
            this,
            "Allow Unrestricted Battery Usage",
            10,
            Resource.Drawable.ic_shield_24);
        _fpsBatteryButton.Click += (_, _) => FpsOverlayService.RequestIgnoreBatteryOptimizations(this);
        pBody.AddView(_fpsBatteryButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = UiHelper.Dp(this, 12)
        });

        pBody.AddView(MarginTop(UiHelper.CreateDivider(this), 12));

        (LinearLayout keepExitRow, _fpsKeepExitSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Stay active after Gaming Mode exit",
            "Keep the FPS pill visible after unfreezing apps.",
            _settings.KeepFpsAcrossGamingExit,
            v =>
            {
                if (!_suppressUiCallbacks)
                    _settings.KeepFpsAcrossGamingExit = v;
            });
        pBody.AddView(keepExitRow);

        pBody.AddView(UiHelper.CreateDivider(this));

        (LinearLayout bootRow, _fpsBootResumeSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Auto-resume after device reboot",
            "Restart FPS overlay automatically on boot while enabled.",
            _settings.AutoResumeFpsOnBoot,
            v =>
            {
                if (!_suppressUiCallbacks)
                    _settings.AutoResumeFpsOnBoot = v;
            });
        pBody.AddView(bootRow);

        persistCard.AddView(pBody);
        content.AddView(persistCard, CardParams(gap));

        // 3. Appearance & Corner Card
        MaterialCardView styleCard = UiHelper.CreateCard(this, paddingDp: 18, cornerRadiusDp: 28);
        var sBody = new LinearLayout(this) { Orientation = Orientation.Vertical };

        var cornerLabel = new TextView(this) { Text = "FPS Pill Corner", TextSize = 15f };
        cornerLabel.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        cornerLabel.SetTextColor(UiHelper.OnSurfaceColor(this));
        sBody.AddView(cornerLabel);

        sBody.AddView(BuildCornerSelector(_cornerChips, _settings.OverlayCorner, corner =>
        {
            _settings.OverlayCorner = corner;
            FpsOverlayService.RefreshAppearance(this);
            RefreshFpsUi();
        }));

        var tempCornerLabel = new TextView(this) { Text = "Temp Pill Corner", TextSize = 15f };
        tempCornerLabel.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        tempCornerLabel.SetTextColor(UiHelper.OnSurfaceColor(this));
        tempCornerLabel.SetPadding(0, UiHelper.Dp(this, 8), 0, 0);
        sBody.AddView(tempCornerLabel);

        sBody.AddView(BuildCornerSelector(_tempCornerChips, _settings.TempOverlayCorner, corner =>
        {
            _settings.TempOverlayCorner = corner;
            FpsOverlayService.RefreshAppearance(this);
            RefreshFpsUi();
        }));

        sBody.AddView(MarginTop(UiHelper.CreateDivider(this), 8));

        (LinearLayout lockRow, _fpsLockTouchSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Lock overlay touch (pass-through)",
            "Turn OFF briefly to drag the pill anywhere on screen.",
            _settings.LockFpsOverlayTouch,
            v =>
            {
                if (_suppressUiCallbacks)
                    return;
                _settings.LockFpsOverlayTouch = v;
                FpsOverlayService.RefreshAppearance(this);
                RefreshFpsUi();
            });
        sBody.AddView(lockRow);

        sBody.AddView(UiHelper.CreateDivider(this));

        (LinearLayout autoStartRow, _fpsAutoStartSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Auto-start on Boost / Gaming Home",
            "Ensure FPS pill is on whenever Boost starts.",
            _settings.AutoStartFpsOverlayOnGamingMode,
            v =>
            {
                if (!_suppressUiCallbacks)
                    _settings.AutoStartFpsOverlayOnGamingMode = v;
            });
        sBody.AddView(autoStartRow);

        sBody.AddView(UiHelper.CreateDivider(this));

        _fpsSizeLabel = new TextView(this) { TextSize = 13.5f };
        _fpsSizeLabel.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _fpsSizeLabel.SetTextColor(UiHelper.OnSurfaceColor(this));
        _fpsSizeLabel.SetPadding(0, UiHelper.Dp(this, 10), 0, 0);
        sBody.AddView(_fpsSizeLabel);

        _fpsSizeSlider = new Slider(this)
        {
            ValueFrom = 10f,
            ValueTo = 22f,
            StepSize = 1f,
            Value = _settings.FpsOverlayTextSizeSp
        };
        _fpsSizeSlider.Change += (_, args) =>
        {
            if (_suppressUiCallbacks || !args.P2)
                return;
            int sp = (int)MathF.Round(args.P1);
            _settings.FpsOverlayTextSizeSp = sp;
            _fpsSizeLabel.Text = $"Pill text size: {sp} sp";
            FpsOverlayService.RefreshAppearance(this);
        };
        sBody.AddView(_fpsSizeSlider);

        _fpsOpacityLabel = new TextView(this) { TextSize = 13.5f };
        _fpsOpacityLabel.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _fpsOpacityLabel.SetTextColor(UiHelper.OnSurfaceColor(this));
        _fpsOpacityLabel.SetPadding(0, UiHelper.Dp(this, 6), 0, 0);
        sBody.AddView(_fpsOpacityLabel);

        int initOpacity = ((_settings.FpsOverlayOpacityPercent + 2) / 5) * 5;
        _fpsOpacitySlider = new Slider(this)
        {
            ValueFrom = 20f,
            ValueTo = 100f,
            StepSize = 5f,
            Value = Math.Clamp(initOpacity, 20, 100)
        };
        _fpsOpacitySlider.Change += (_, args) =>
        {
            if (_suppressUiCallbacks || !args.P2)
                return;
            int pct = (int)MathF.Round(args.P1);
            _settings.FpsOverlayOpacityPercent = pct;
            _fpsOpacityLabel.Text = $"Pill opacity: {pct}%";
            FpsOverlayService.RefreshAppearance(this);
        };
        sBody.AddView(_fpsOpacitySlider);

        styleCard.AddView(sBody);
        content.AddView(styleCard, CardParams(0));

        scroll.AddView(content);
        return scroll;
    }

    private ScrollView BuildMonitorTabView()
    {
        ScrollView scroll = UiHelper.CreateTopAnchoredScrollView(this);
        var content = new LinearLayout(this) { Orientation = Orientation.Vertical };
        int pad = UiHelper.Dp(this, 16);
        int gap = UiHelper.Dp(this, 12);
        content.SetPadding(pad, UiHelper.Dp(this, 12), pad, UiHelper.Dp(this, 28));

        // 1. Material You Hero Thermal Monitoring Card (62°-inspired big temp pod + floating pill toggle)
        MaterialCardView thermalCard = UiHelper.CreateCard(this, paddingDp: 18, cornerRadiusDp: 28);
        var tBody = new LinearLayout(this) { Orientation = Orientation.Vertical };

        var heroTempRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        heroTempRow.SetGravity(GravityFlags.CenterVertical);

        var tempPod = UiHelper.CreateCard(
            this,
            paddingDp: 14,
            cornerRadiusDp: 32,
            backgroundColor: UiHelper.TertiaryContainerColor(this));
        _thermalHeroTempView = new TextView(this)
        {
            Text = "--°",
            TextSize = 31f,
            Gravity = GravityFlags.Center,
            LetterSpacing = -0.02f
        };
        _thermalHeroTempView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _thermalHeroTempView.SetTextColor(UiHelper.OnTertiaryContainerColor(this));
        tempPod.AddView(_thermalHeroTempView);
        heroTempRow.AddView(tempPod, new LinearLayout.LayoutParams(
            UiHelper.Dp(this, 104),
            ViewGroup.LayoutParams.WrapContent)
        {
            RightMargin = UiHelper.Dp(this, 14)
        });

        var tMetaCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _thermalStatusTitle = new TextView(this) { Text = "Thermal: Sampling...", TextSize = 17f };
        _thermalStatusTitle.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _thermalStatusTitle.SetTextColor(UiHelper.OnSurfaceColor(this));
        tMetaCol.AddView(_thermalStatusTitle);

        _thermalStatusDetail = new TextView(this) { Text = "Battery & PowerManager", TextSize = 12.5f };
        _thermalStatusDetail.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        _thermalStatusDetail.SetPadding(0, UiHelper.Dp(this, 2), 0, 0);
        tMetaCol.AddView(_thermalStatusDetail);
        heroTempRow.AddView(tMetaCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 8)
        });

        MaterialButton sampleSqBtn = UiHelper.CreateSquircleActionButton(
            this,
            Resource.Drawable.ic_refresh_24,
            UiHelper.SecondaryContainerColor(this),
            UiHelper.OnSecondaryContainerColor(this),
            "Sample Temperatures Now");
        sampleSqBtn.Click += async (_, _) => await _thermalMonitor.SampleAsync(_adbRunner);
        heroTempRow.AddView(sampleSqBtn);
        tBody.AddView(heroTempRow);

        _thermalZonesView = new TextView(this)
        {
            Text = "Sampling thermal sensors...",
            TextSize = 12f
        };
        _thermalZonesView.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        _thermalZonesView.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        _thermalZonesView.SetPadding(0, UiHelper.Dp(this, 10), 0, 0);
        tBody.AddView(_thermalZonesView);

        tBody.AddView(MarginTop(UiHelper.CreateDivider(this), 12));

        (LinearLayout monTempRow, _monitorTempPillSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Floating Temperature Pill",
            "Pin live °C pill on top of games just like the FPS pill.",
            FpsOverlayService.IsTempRunning,
            OnTempToggleChanged);
        tBody.AddView(monTempRow);

        tBody.AddView(UiHelper.CreateDivider(this));

        (LinearLayout tAlertRow, _thermalAlertsSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Throttling alert notifications",
            "Warn when status hits Moderate+ or battery crosses threshold.",
            _settings.ThermalAlertsEnabled,
            v =>
            {
                if (!_suppressUiCallbacks)
                    _settings.ThermalAlertsEnabled = v;
            });
        tBody.AddView(tAlertRow);

        _thermalTempLabel = new TextView(this) { TextSize = 13.5f };
        _thermalTempLabel.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _thermalTempLabel.SetTextColor(UiHelper.OnSurfaceColor(this));
        _thermalTempLabel.SetPadding(0, UiHelper.Dp(this, 6), 0, 0);
        tBody.AddView(_thermalTempLabel);

        _thermalTempSlider = new Slider(this)
        {
            ValueFrom = 35f,
            ValueTo = 55f,
            StepSize = 1f,
            Value = _settings.ThermalAlertTempC
        };
        _thermalTempSlider.Change += (_, args) =>
        {
            if (_suppressUiCallbacks || !args.P2)
                return;
            int tempC = (int)MathF.Round(args.P1);
            _settings.ThermalAlertTempC = tempC;
            _thermalTempLabel.Text = $"Alert threshold: {tempC}°C";
        };
        tBody.AddView(_thermalTempSlider);

        thermalCard.AddView(tBody);
        content.AddView(thermalCard, CardParams(gap));

        // 2. Audio-Reactive Profile Card
        MaterialCardView audioCard = UiHelper.CreateCard(this, paddingDp: 16, cornerRadiusDp: 20);
        var aBody = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout aHeader, _, _, TextView aDetail) = UiHelper.CreateCardIconHeader(
            this,
            Resource.Drawable.ic_graphic_eq_24,
            UiHelper.PrimaryContainerColor(this),
            UiHelper.OnPrimaryContainerColor(this),
            "Audio-Reactive Boost",
            "Idle");
        _audioStateDetail = aDetail;
        aBody.AddView(aHeader);

        aBody.AddView(MarginTop(UiHelper.CreateDivider(this), 10));

        (LinearLayout audioEnableRow, _audioReactiveSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Boost dynamically during audio",
            "Enables fixed-performance mode via ADB while game/media audio plays.",
            _settings.AudioReactiveEnabled,
            v =>
            {
                if (_suppressUiCallbacks)
                    return;
                _settings.AudioReactiveEnabled = v;
                _audioController.SetEnabled(v);
                RefreshMonitorUi();
            });
        aBody.AddView(audioEnableRow);

        aBody.AddView(UiHelper.CreateDivider(this));

        (LinearLayout audioGovRow, _audioGovernorSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Attempt CPU governor write",
            "Best-effort cpufreq write (usually denied without root/permissive SELinux).",
            _settings.AudioReactiveAttemptGovernor,
            v =>
            {
                if (!_suppressUiCallbacks)
                    _settings.AudioReactiveAttemptGovernor = v;
            });
        aBody.AddView(audioGovRow);

        audioCard.AddView(aBody);
        content.AddView(audioCard, CardParams(gap));

        // 3. Automated Per-Game Tuning Profiles
        MaterialCardView profileCard = UiHelper.CreateCard(this, paddingDp: 16, cornerRadiusDp: 20);
        var pBody = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout pHeader, _, _, TextView pSub) = UiHelper.CreateCardIconHeader(
            this,
            Resource.Drawable.ic_sports_esports_24,
            UiHelper.SecondaryContainerColor(this),
            UiHelper.OnSecondaryContainerColor(this),
            "Per-Game Tuning Profiles",
            "Configure FPS, animations & power per game");
        _profilesSummaryView = pSub;
        pBody.AddView(pHeader);

        MaterialButton editPrimaryProfileBtn = UiHelper.CreateTonalButton(
            this,
            "Configure Primary Game Profile",
            9,
            Resource.Drawable.ic_tune_24);
        editPrimaryProfileBtn.Click += (_, _) =>
        {
            string? pkg = _settings.PrimaryTargetGame;
            if (string.IsNullOrWhiteSpace(pkg))
            {
                EngineUiHelper.ShowPrimaryTargetGameDialog(this, _freezeManager, _settings, () =>
                {
                    RefreshDashboardUi();
                    RefreshMonitorUi();
                });
                return;
            }
            GameProfileDialogHelper.ShowEditor(this, _freezeManager, _profileManager, pkg, RefreshMonitorUi);
        };
        pBody.AddView(editPrimaryProfileBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = UiHelper.Dp(this, 10)
        });

        profileCard.AddView(pBody);
        content.AddView(profileCard, CardParams(gap));

        // 4. Live System & ADB Event Log Card
        MaterialCardView logCard = UiHelper.CreateCard(this, paddingDp: 16, cornerRadiusDp: 20);
        var lBody = new LinearLayout(this) { Orientation = Orientation.Vertical };

        (LinearLayout lHeader, _, _, _) = UiHelper.CreateCardIconHeader(
            this,
            Resource.Drawable.ic_monitoring_24,
            UiHelper.SurfaceContainerHighColor(this),
            UiHelper.OnSurfaceVariantColor(this),
            "Live State Log",
            "Tracks ADB, overlay, thermal & profile events");
        lBody.AddView(lHeader);

        (LinearLayout toastRow, _liveToastsSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Show live state toasts",
            "Surface ADB/overlay/thermal events briefly on screen.",
            _settings.ShowLiveStateToasts,
            v =>
            {
                if (!_suppressUiCallbacks)
                    _settings.ShowLiveStateToasts = v;
            });
        lBody.AddView(toastRow);

        _logScrollView = new ScrollView(this);
        _logScrollView.Background = UiHelper.CreateRoundedBox(this, UiHelper.SurfaceContainerHighColor(this), radiusDp: 12);
        int logPad = UiHelper.Dp(this, 10);
        _logOutputView = new TextView(this)
        {
            Text = "No events yet.",
            TextSize = 11f
        };
        _logOutputView.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        _logOutputView.SetTextColor(UiHelper.OnSurfaceColor(this));
        _logOutputView.SetPadding(logPad, logPad, logPad, logPad);
        _logScrollView.AddView(_logOutputView);
        lBody.AddView(_logScrollView, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            UiHelper.Dp(this, 180))
        {
            TopMargin = UiHelper.Dp(this, 6),
            BottomMargin = UiHelper.Dp(this, 10)
        });

        var logBtnRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        MaterialButton copyLogBtn = UiHelper.CreateTonalButton(this, "Copy Log", 8, Resource.Drawable.ic_content_copy_24);
        copyLogBtn.Click += (_, _) =>
        {
            if (GetSystemService(ClipboardService) is ClipboardManager cm)
            {
                cm.PrimaryClip = ClipData.NewPlainText("MGRSGDF Log", MgrsgdfEventLog.ExportText());
                Toast.MakeText(this, "Log copied to clipboard.", ToastLength.Short)?.Show();
            }
        };
        logBtnRow.AddView(copyLogBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 8)
        });

        MaterialButton clearLogBtn = UiHelper.CreateOutlinedButton(this, "Clear", verticalPaddingDp: 8, iconResId: Resource.Drawable.ic_delete_sweep_24);
        clearLogBtn.Click += (_, _) => MgrsgdfEventLog.Clear();
        logBtnRow.AddView(clearLogBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        lBody.AddView(logBtnRow);

        logCard.AddView(lBody);
        content.AddView(logCard, CardParams(0));

        scroll.AddView(content);
        return scroll;
    }

    private (MaterialCardView Pod, TextView StatusView) BuildOverlayPod(
        int iconResId,
        Color containerColor,
        Color onContainerColor,
        string label,
        string initialStatus,
        Action onClick)
    {
        MaterialCardView pod = UiHelper.CreateCard(
            this,
            paddingDp: 12,
            cornerRadiusDp: 24,
            backgroundColor: containerColor);
        pod.Clickable = true;
        pod.Click += (_, _) => onClick();

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);

        int iconSize = UiHelper.Dp(this, 32);
        var iconView = new ImageView(this);
        iconView.SetImageResource(iconResId);
        iconView.SetColorFilter(onContainerColor);
        iconView.SetScaleType(ImageView.ScaleType.CenterInside);
        row.AddView(iconView, new LinearLayout.LayoutParams(iconSize, iconSize)
        {
            RightMargin = UiHelper.Dp(this, 10)
        });

        var col = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var title = new TextView(this) { Text = label, TextSize = 14f };
        title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        title.SetTextColor(onContainerColor);
        col.AddView(title);

        var status = new TextView(this) { Text = initialStatus, TextSize = 12f };
        status.SetTextColor(onContainerColor);
        status.Alpha = 0.85f;
        col.AddView(status);

        row.AddView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        pod.AddView(row);
        return (pod, status);
    }

    private ChipGroup BuildCornerSelector(
        Dictionary<FpsOverlayCorner, Chip> targetMap,
        FpsOverlayCorner selectedCorner,
        Action<FpsOverlayCorner> onPicked)
    {
        var group = new ChipGroup(this)
        {
            SingleSelection = true,
            SelectionRequired = true,
            SingleLine = false
        };
        group.SetPadding(0, UiHelper.Dp(this, 8), 0, UiHelper.Dp(this, 4));
        group.ChipSpacingHorizontal = UiHelper.Dp(this, 8);
        group.ChipSpacingVertical = UiHelper.Dp(this, 6);

        (FpsOverlayCorner Corner, string Label)[] options =
        {
            (FpsOverlayCorner.TopLeft, "Top Left"),
            (FpsOverlayCorner.TopCenter, "Top Center"),
            (FpsOverlayCorner.TopRight, "Top Right"),
            (FpsOverlayCorner.BottomLeft, "Bottom Left"),
            (FpsOverlayCorner.BottomCenter, "Bottom Center"),
            (FpsOverlayCorner.BottomRight, "Bottom Right")
        };

        foreach ((FpsOverlayCorner corner, string label) in options)
        {
            Chip chip = UiHelper.CreateFilterChip(this, label, selectedCorner == corner, isChecked =>
            {
                if (_suppressUiCallbacks || !isChecked)
                    return;
                onPicked(corner);
            });
            targetMap[corner] = chip;
            group.AddView(chip);
        }

        return group;
    }

    private void LoadAppsList()
    {
        _allApps = _freezeManager.GetFreezableApps(
            _settings.IncludeUpdatedSystemApps,
            _selectedPackages);

        _suppressUiCallbacks = true;
        _oemBloatChip.Checked = _settings.IncludeUpdatedSystemApps;
        _suppressUiCallbacks = false;

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string query = (_searchInput.Text ?? string.Empty).Trim();
        _filteredApps.Clear();

        foreach (FreezableAppInfo app in _allApps)
        {
            if (string.IsNullOrEmpty(query) ||
                app.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                app.PackageName.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                _filteredApps.Add(app);
            }
        }

        _appAdapter.NotifyDataSetChanged();
        UpdateSelectionCounterAndSelectAll();
    }

    private void OnSelectAllChipChanged(bool selectAll)
    {
        if (_suppressUiCallbacks)
            return;

        if (selectAll)
        {
            foreach (FreezableAppInfo app in _filteredApps)
                _selectedPackages.Add(app.PackageName);
        }
        else
        {
            foreach (FreezableAppInfo app in _filteredApps)
                _selectedPackages.Remove(app.PackageName);
        }

        _settings.SetSelectedFreezePackages(_selectedPackages);
        UpdateSelectionCounterAndSelectAll();
        _appAdapter.NotifyDataSetChanged();
    }

    private void UpdateSelectionCounterAndSelectAll()
    {
        int totalSelected = _selectedPackages.Count;
        _selectionCountChip.Text = $"{totalSelected} selected";

        bool allVisibleSelected = _filteredApps.Count > 0 &&
                                  _filteredApps.All(a => _selectedPackages.Contains(a.PackageName));
        _suppressUiCallbacks = true;
        _selectAllChip.Checked = allVisibleSelected;
        _suppressUiCallbacks = false;
    }

    private void RefreshDashboardUi()
    {
        string? primaryPkg = _settings.PrimaryTargetGame;
        if (string.IsNullOrWhiteSpace(primaryPkg))
        {
            _targetGameIconView.SetImageResource(Resource.Drawable.ic_sports_esports_24);
            _targetGameTitleView.Text = "No Target Game Selected";
            _targetGamePkgView.Text = "Tap Pick Target Game to choose your game";
            _launchTargetGameButton.Enabled = false;
            _launchTargetGameButton.Alpha = 0.5f;
        }
        else
        {
            Drawable? icon = AppIconCache.GetIcon(this, primaryPkg);
            if (icon != null)
                _targetGameIconView.SetImageDrawable(icon);
            else
                _targetGameIconView.SetImageResource(Resource.Drawable.ic_sports_esports_24);

            _targetGameTitleView.Text = _freezeManager.GetAppDisplayName(primaryPkg);
            _targetGamePkgView.Text = $"{primaryPkg} • Never frozen";
            _launchTargetGameButton.Enabled = true;
            _launchTargetGameButton.Alpha = 1f;
        }

        FreezeSessionState? session = _freezeManager.GetSavedSessionState();
        if (session == null)
        {
            _sessionTitleView.Text = "Session Recovery";
            _sessionSummaryView.Text = "No active frozen session. Selected apps stay enabled.";
            _restoreButton.Enabled = true;
        }
        else
        {
            _sessionTitleView.Text = $"Session Active ({session.FrozenPackages.Count} frozen)";
            _sessionSummaryView.Text =
                $"{session.FrozenPackages.Count} frozen • {session.SavedAccessibilityServices.Count} accessibility service(s) backed up.";
            _restoreButton.Enabled = true;
        }

        RefreshFpsUi();
        RefreshMonitorUi();

        if (!_isBusy)
        {
            _boostFab.Text = string.IsNullOrWhiteSpace(primaryPkg)
                ? "Pick Game & Boost"
                : $"Boost & Launch {_freezeManager.GetAppDisplayName(primaryPkg)}";
        }
    }

    private void OnThermalSnapshotUpdated(object? sender, ThermalSnapshot snapshot)
    {
        if (IsFinishing || IsDestroyed)
            return;

        RunOnUiThread(() => ApplyThermalSnapshotToUi(snapshot));
    }

    private void ApplyThermalSnapshotToUi(ThermalSnapshot snapshot)
    {
        string tempText = snapshot.BatteryTempC.HasValue ? $"{snapshot.BatteryTempC.Value:0.0}°" : "--°";
        _thermalHeroTempView.Text = tempText;
        string headroomText = snapshot.HeadroomRatio.HasValue ? $" • Headroom {snapshot.HeadroomRatio.Value:0.00}" : string.Empty;
        _thermalStatusTitle.Text = $"Thermal: {snapshot.StatusLabel}";
        _thermalStatusTitle.SetTextColor(snapshot.IsThrottling ? UiHelper.ErrorColor(this) : UiHelper.OnSurfaceColor(this));
        _thermalStatusDetail.Text = $"Battery {(snapshot.BatteryTempC.HasValue ? $"{snapshot.BatteryTempC.Value:0.0}°C" : "N/A")}{headroomText} • {snapshot.CapturedAt:HH:mm:ss}";

        if (snapshot.Zones.Count > 0)
        {
            _thermalZonesView.Text = string.Join("  •  ", snapshot.Zones.Take(6).Select(z => $"{z.ZoneType}: {z.Celsius:0.0}°C"));
        }
        else if (snapshot.ShellChecked)
        {
            _thermalZonesView.Text = "Battery & PowerManager active (SoC thermal zones restricted on this kernel).";
        }
        else
        {
            _thermalZonesView.Text = "Battery sensor active. Start built-in ADB engine to probe SoC thermal zones.";
        }

        RefreshFpsUi();
    }

    private void OnAudioBoostStateChanged(object? sender, bool active)
    {
        if (!IsFinishing && !IsDestroyed)
            RunOnUiThread(RefreshMonitorUi);
    }

    private void OnLogEntryAdded(object? sender, EventLogEntry entry)
    {
        if (!IsFinishing && !IsDestroyed)
            RunOnUiThread(RefreshLogText);
    }

    private void OnLogCleared(object? sender, EventArgs e)
    {
        if (!IsFinishing && !IsDestroyed)
            RunOnUiThread(RefreshLogText);
    }

    private void RefreshMonitorUi()
    {
        _suppressUiCallbacks = true;
        _thermalAlertsSwitch.Checked = _settings.ThermalAlertsEnabled;
        _thermalTempSlider.Value = _settings.ThermalAlertTempC;
        _thermalTempLabel.Text = $"Alert threshold: {_settings.ThermalAlertTempC}°C";
        _audioReactiveSwitch.Checked = _settings.AudioReactiveEnabled;
        _audioGovernorSwitch.Checked = _settings.AudioReactiveAttemptGovernor;
        _liveToastsSwitch.Checked = _settings.ShowLiveStateToasts;
        _suppressUiCallbacks = false;

        _audioStateDetail.Text = !_settings.AudioReactiveEnabled
            ? "Disabled"
            : (_audioController.IsBoostActive ? "Boosting (audio playing)" : "Armed • Waiting for audio");

        int profileCount = _profileManager.GetAllProfiles().Count;
        string? primary = _settings.PrimaryTargetGame;
        string primaryLabel = string.IsNullOrWhiteSpace(primary) ? "None selected" : _freezeManager.GetAppDisplayName(primary);
        _profilesSummaryView.Text = $"{profileCount} saved profile(s) • Primary: {primaryLabel}";

        RefreshLogText();
    }

    private void RefreshLogText()
    {
        IReadOnlyList<EventLogEntry> entries = MgrsgdfEventLog.GetEntriesSnapshot();
        if (entries.Count == 0)
        {
            _logOutputView.Text = "No events logged yet.";
            return;
        }

        _logOutputView.Text = string.Join("\n", entries.TakeLast(80).Select(e => e.FormatLine()));
        _logScrollView.Post(() => _logScrollView.FullScroll(FocusSearchDirection.Down));
    }

    private void RefreshFpsUi()
    {
        bool canDraw = Settings.CanDrawOverlays(this);
        bool fpsRunning = FpsOverlayService.IsRunning;
        bool tempRunning = FpsOverlayService.IsTempRunning;
        bool ignoringBattery = FpsOverlayService.IsIgnoringBatteryOptimizations(this);

        _suppressUiCallbacks = true;
        _fpsTabSwitch.Checked = fpsRunning;
        _tempTabSwitch.Checked = tempRunning;
        _monitorTempPillSwitch.Checked = tempRunning;
        _fpsKeepExitSwitch.Checked = _settings.KeepFpsAcrossGamingExit;
        _fpsBootResumeSwitch.Checked = _settings.AutoResumeFpsOnBoot;
        _fpsLockTouchSwitch.Checked = _settings.LockFpsOverlayTouch;
        _fpsAutoStartSwitch.Checked = _settings.AutoStartFpsOverlayOnGamingMode;

        FpsOverlayCorner corner = _settings.OverlayCorner;
        foreach ((FpsOverlayCorner key, Chip chip) in _cornerChips)
            chip.Checked = key == corner;

        FpsOverlayCorner tempCorner = _settings.TempOverlayCorner;
        foreach ((FpsOverlayCorner key, Chip chip) in _tempCornerChips)
            chip.Checked = key == tempCorner;

        _fpsSizeSlider.Value = _settings.FpsOverlayTextSizeSp;
        _fpsSizeLabel.Text = $"Pill text size: {_settings.FpsOverlayTextSizeSp} sp";

        int snappedOpacity = Math.Clamp(((_settings.FpsOverlayOpacityPercent + 2) / 5) * 5, 20, 100);
        _fpsOpacitySlider.Value = snappedOpacity;
        _fpsOpacityLabel.Text = $"Pill opacity: {_settings.FpsOverlayOpacityPercent}%";
        _suppressUiCallbacks = false;

        float? liveTemp = _thermalMonitor.ReadBatteryTempCelsius();
        string tempReading = liveTemp.HasValue ? $"{liveTemp.Value:0.0}°C" : "--°C";

        if (!canDraw)
        {
            _quickFpsStatusView.Text = "Perm needed";
            _quickTempStatusView.Text = $"{tempReading} • Perm";

            _fpsTabStatusTitle.Text = "Overlay Permission Required";
            _fpsTabStatusTitle.SetTextColor(UiHelper.ErrorColor(this));
            _fpsTabStatusDetail.Text = "Allow Display over other apps to draw FPS and Temperature pills.";
            _fpsTabPermButton.Visibility = ViewStates.Visible;
        }
        else
        {
            _quickFpsStatusView.Text = fpsRunning ? $"On • {corner}" : "Off • Tap";
            _quickTempStatusView.Text = tempRunning ? $"{tempReading} • On" : $"{tempReading} • Tap";
            _boostFpsPod.Alpha = fpsRunning ? 1f : 0.78f;
            _boostTempPod.Alpha = tempRunning ? 1f : 0.78f;

            if (fpsRunning || tempRunning)
            {
                _fpsTabStatusTitle.Text = (fpsRunning, tempRunning) switch
                {
                    (true, true) => "FPS & Temp Pills Active",
                    (true, false) => "FPS Overlay Active",
                    _ => $"Temp Overlay Active ({tempReading})"
                };
                _fpsTabStatusTitle.SetTextColor(UiHelper.PrimaryColor(this));
                _fpsTabStatusDetail.Text =
                    $"Text: {_settings.FpsOverlayTextSizeSp}sp • {_settings.FpsOverlayOpacityPercent}% opacity • {(_settings.LockFpsOverlayTouch ? "Locked" : "Draggable")}";
            }
            else
            {
                _fpsTabStatusTitle.Text = "Overlays Off";
                _fpsTabStatusTitle.SetTextColor(UiHelper.OnSurfaceColor(this));
                _fpsTabStatusDetail.Text = "Toggle FPS or Temperature pills ON to pin live telemetry over any app.";
            }
            _fpsTabPermButton.Visibility = ViewStates.Gone;
        }

        _fpsBatteryStatusView.Text = ignoringBattery
            ? "Unrestricted battery allowed • Survives Recents & background limits"
            : "Battery optimized • Tap below so Android won't kill the overlay";
        _fpsBatteryStatusView.SetTextColor(ignoringBattery ? UiHelper.PrimaryColor(this) : UiHelper.OnSurfaceVariantColor(this));
        _fpsBatteryButton.Visibility = ignoringBattery ? ViewStates.Gone : ViewStates.Visible;
    }

    private void OnFpsToggleChanged(bool isChecked)
    {
        if (_suppressUiCallbacks)
            return;

        if (isChecked)
        {
            if (!FpsOverlayService.StartFpsIfPermitted(this))
            {
                RefreshFpsUi();
                FpsOverlayService.RequestOverlayPermission(this);
                Toast.MakeText(this, "Grant 'Display over other apps' permission first.", ToastLength.Short)?.Show();
            }
            else
            {
                _quickFpsStatusView.Text = "Starting...";
            }
        }
        else
        {
            FpsOverlayService.StopFps(this);
            RefreshFpsUi();
        }
    }

    private void OnTempToggleChanged(bool isChecked)
    {
        if (_suppressUiCallbacks)
            return;

        if (isChecked)
        {
            if (!FpsOverlayService.StartTempIfPermitted(this))
            {
                RefreshFpsUi();
                FpsOverlayService.RequestOverlayPermission(this);
                Toast.MakeText(this, "Grant 'Display over other apps' permission first.", ToastLength.Short)?.Show();
            }
            else
            {
                _quickTempStatusView.Text = "Starting...";
            }
        }
        else
        {
            FpsOverlayService.StopTemp(this);
            RefreshFpsUi();
        }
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
                _engineTitleView.Text = status.Summary;
                _engineDetailView.Text = status.Details;

                if (status.IsAvailable)
                {
                    _engineTitleView.SetTextColor(UiHelper.PrimaryColor(this));
                    _engineIconView.SetColorFilter(UiHelper.OnSecondaryContainerColor(this));
                    _pairEngineButton.Text = "Re-pair";
                    _startEngineButton.Text = "Restart";
                }
                else
                {
                    _engineTitleView.SetTextColor(_adbRunner.IsPaired ? UiHelper.OnSurfaceColor(this) : UiHelper.ErrorColor(this));
                    _engineIconView.SetColorFilter(_adbRunner.IsPaired ? UiHelper.OnSecondaryContainerColor(this) : UiHelper.ErrorColor(this));
                    _pairEngineButton.Text = _adbRunner.IsPaired ? "Re-pair" : "Pair ADB";
                    _startEngineButton.Text = "Start Engine";
                }
                _boostTabContainer.Post(() => _boostTabContainer.ScrollTo(0, 0));
            });
        }
        catch (Exception ex)
        {
            if (!IsFinishing && !IsDestroyed)
            {
                RunOnUiThread(() =>
                {
                    _engineTitleView.Text = "Engine Status Error";
                    _engineDetailView.Text = ex.Message;
                });
            }
        }
    }

    private async Task StartEngineClickedAsync()
    {
        if (_isBusy)
            return;

        SetBusy(true, "Connecting ADB...");
        try
        {
            ShellResult result = await _adbRunner.StartEngineAsync();
            await RefreshEngineStatusAsync();

            if (!result.IsSuccess)
            {
                if (!_adbRunner.IsPaired)
                {
                    EngineUiHelper.StartWirelessPairingFlow(this, _adbRunner, () =>
                    {
                        RefreshDashboardUi();
                        _ = RefreshEngineStatusAsync();
                    });
                }
                else
                {
                    UiHelper.ShowAlert(this, "Start Engine", result.GetDiagnosticSummary());
                }
            }
            else
            {
                Toast.MakeText(this, result.StandardOutput, ToastLength.Short)?.Show();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task BoostAndLaunchAsync()
    {
        if (_isBusy)
            return;

        if (string.IsNullOrWhiteSpace(_settings.PrimaryTargetGame))
        {
            EngineUiHelper.ShowPrimaryTargetGameDialog(this, _freezeManager, _settings, () =>
            {
                LoadAppsList();
                RefreshDashboardUi();
            });
            return;
        }

        if (_selectedPackages.Count == 0)
        {
            ShowNoAppsSelectedDialog();
            return;
        }

        SetBusy(true, "Boosting...");
        try
        {
            if (!await _adbRunner.IsAvailableAsync())
            {
                if (_adbRunner.IsPaired)
                {
                    ShellResult autoStart = await _adbRunner.StartEngineAsync();
                    await RefreshEngineStatusAsync();
                    if (!autoStart.IsSuccess)
                    {
                        UiHelper.ShowAlert(
                            this,
                            "Built-In Engine Needed",
                            $"Turn ON Wireless Debugging in Developer Options or pair again:\n\n{autoStart.GetDiagnosticSummary()}");
                        return;
                    }
                }
                else
                {
                    EngineUiHelper.StartWirelessPairingFlow(this, _adbRunner, () =>
                    {
                        RefreshDashboardUi();
                        _ = RefreshEngineStatusAsync();
                    });
                    return;
                }
            }

            FreezeOperationResult freezeResult = await _freezeManager.FreezeSelectedAppsAsync(_selectedPackages);
            LoadAppsList();
            RefreshDashboardUi();

            if (!freezeResult.Succeeded)
            {
                UiHelper.ShowAlert(this, "Boost Incomplete", freezeResult.Summary);
                return;
            }

            GameProfile? activeProfile = _profileManager.GetProfile(_settings.PrimaryTargetGame);
            if (activeProfile != null)
            {
                await _profileManager.ApplyProfileAsync(activeProfile, _adbRunner);
            }
            else if (_settings.AutoStartFpsOverlayOnGamingMode &&
                     Settings.CanDrawOverlays(this) &&
                     !FpsOverlayService.IsRunning)
            {
                FpsOverlayService.StartIfPermitted(this);
            }

            HandlePostBoostTransition(freezeResult);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowNoAppsSelectedDialog()
    {
        string targetPkg = _settings.PrimaryTargetGame!;
        string gameName = _freezeManager.GetAppDisplayName(targetPkg);

        new MaterialAlertDialogBuilder(this)
            .SetTitle("No Background Apps Checked")
            ?.SetMessage($"You have 0 apps checked to freeze. Launch {gameName} directly or switch to Gaming Home anyway?")
            ?.SetPositiveButton($"Launch {gameName}", (_, _) => LauncherHelper.LaunchAppAndTrimMemory(this, targetPkg))
            ?.SetNeutralButton("Minimal Home", (_, _) => HandlePostBoostTransition(null))
            ?.SetNegativeButton("Cancel", (_, _) => { })
            ?.Show();
    }

    private void HandlePostBoostTransition(FreezeOperationResult? freezeResult)
    {
        string targetPkg = _settings.PrimaryTargetGame!;
        string gameName = _freezeManager.GetAppDisplayName(targetPkg);
        string summaryPrefix = freezeResult != null ? $"{freezeResult.Summary}\n\n" : string.Empty;

        if (!_settings.SwitchToMinimalHomeOnBoost)
        {
            if (_settings.LaunchTargetGameOnBoost)
            {
                LauncherHelper.LaunchAppAndTrimMemory(this, targetPkg);
                Toast.MakeText(this, freezeResult?.Summary ?? $"Launched {gameName}", ToastLength.Short)?.Show();
            }
            else if (freezeResult != null)
            {
                UiHelper.ShowAlert(this, "Apps Frozen", freezeResult.Summary);
            }
            return;
        }

        if (LauncherHelper.IsGamingHomeDefault(this))
        {
            if (_settings.LaunchTargetGameOnBoost)
            {
                LauncherHelper.LaunchAppAndTrimMemory(this, targetPkg);
            }
            else
            {
                var homeIntent = new Intent(this, typeof(GamingHomeActivity));
                homeIntent.AddFlags(ActivityFlags.NewTask);
                StartActivity(homeIntent);
            }
            return;
        }

        new MaterialAlertDialogBuilder(this)
            .SetTitle("Boost Complete")
            ?.SetMessage($"{summaryPrefix}Set 'MGRSGDF Home' as your temporary Home app to drop your stock launcher from RAM, or launch {gameName} directly.")
            ?.SetPositiveButton("Set Minimal Home", (_, _) => LauncherHelper.OpenHomeSettings(this))
            ?.SetNeutralButton($"Launch {gameName}", (_, _) => LauncherHelper.LaunchAppAndTrimMemory(this, targetPkg))
            ?.SetNegativeButton("Done", (_, _) => { })
            ?.Show();
    }

    private async Task EmergencyRestoreAsync()
    {
        if (_isBusy)
            return;

        SetBusy(true, "Restoring...");
        try
        {
            if (!await _adbRunner.IsAvailableAsync() && _adbRunner.IsPaired)
            {
                _ = await _adbRunner.StartEngineAsync();
                await RefreshEngineStatusAsync();
            }

            RestoreOperationResult result = await _freezeManager.UnfreezeAndRestoreAsync();
            await _profileManager.RestoreTuningAsync(_adbRunner);
            _settings.ClearTemporarilyUnfrozenPackages();
            LoadAppsList();
            RefreshDashboardUi();
            UiHelper.ShowAlert(
                this,
                result.Succeeded ? "Apps & Permissions Restored" : "Restore Needs Attention",
                result.Summary);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy, string? fabLabel = null)
    {
        _isBusy = busy;
        _boostFab.Enabled = !busy;
        _restoreButton.Enabled = !busy;
        _startEngineButton.Enabled = !busy;
        _pairEngineButton.Enabled = !busy;

        if (busy && !string.IsNullOrEmpty(fabLabel))
        {
            _boostFab.Text = fabLabel;
        }
        else if (!busy)
        {
            string? primary = _settings.PrimaryTargetGame;
            _boostFab.Text = string.IsNullOrWhiteSpace(primary)
                ? "Pick Game & Boost"
                : $"Boost & Launch {_freezeManager.GetAppDisplayName(primary)}";
        }
    }

    private LinearLayout.LayoutParams CardParams(int bottomMarginPx)
        => new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = bottomMarginPx
        };

    private static View MarginTop(View view, int topMarginDp)
    {
        if (view.LayoutParameters is LinearLayout.LayoutParams lp)
        {
            lp.TopMargin = UiHelper.Dp(view.Context!, topMarginDp);
        }
        return view;
    }

    private sealed class AppListAdapter : BaseAdapter<FreezableAppInfo>
    {
        private readonly Context _context;
        private readonly IReadOnlyList<FreezableAppInfo> _items;
        private readonly HashSet<string> _selectedPackages;

        public AppListAdapter(
            Context context,
            IReadOnlyList<FreezableAppInfo> items,
            HashSet<string> selectedPackages)
        {
            _context = context;
            _items = items;
            _selectedPackages = selectedPackages;
        }

        public override FreezableAppInfo this[int position] => _items[position];
        public override int Count => _items.Count;
        public override long GetItemId(int position) => position;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            FreezableAppInfo app = _items[position];
            bool isChecked = _selectedPackages.Contains(app.PackageName);

            LinearLayout row;
            ImageView iconView;
            TextView title;
            TextView subtitle;
            TextView badge;
            MaterialCheckBox checkBox;

            if (convertView is LinearLayout existing && existing.Tag is ViewHolder holder)
            {
                row = existing;
                iconView = holder.Icon;
                title = holder.Title;
                subtitle = holder.Subtitle;
                badge = holder.Badge;
                checkBox = holder.CheckBox;
            }
            else
            {
                row = new LinearLayout(_context)
                {
                    Orientation = Orientation.Horizontal
                };
                row.SetGravity(GravityFlags.CenterVertical);
                int padH = UiHelper.Dp(_context, 16);
                int padV = UiHelper.Dp(_context, 10);
                row.SetPadding(padH, padV, UiHelper.Dp(_context, 10), padV);

                int iconSize = UiHelper.Dp(_context, 40);
                iconView = new ImageView(_context);
                iconView.SetScaleType(ImageView.ScaleType.FitCenter);
                row.AddView(iconView, new LinearLayout.LayoutParams(iconSize, iconSize)
                {
                    RightMargin = UiHelper.Dp(_context, 14)
                });

                var textCol = new LinearLayout(_context)
                {
                    Orientation = Orientation.Vertical
                };

                title = new TextView(_context) { TextSize = 15f };
                title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
                title.SetTextColor(UiHelper.OnSurfaceColor(_context));
                title.SetSingleLine(true);
                textCol.AddView(title);

                subtitle = new TextView(_context) { TextSize = 12f };
                subtitle.SetTextColor(UiHelper.OnSurfaceVariantColor(_context));
                subtitle.SetSingleLine(true);
                textCol.AddView(subtitle);

                row.AddView(textCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
                {
                    RightMargin = UiHelper.Dp(_context, 8)
                });

                badge = new TextView(_context) { TextSize = 10.5f };
                badge.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
                int bPadH = UiHelper.Dp(_context, 8);
                int bPadV = UiHelper.Dp(_context, 3);
                badge.SetPadding(bPadH, bPadV, bPadH, bPadV);
                row.AddView(badge, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WrapContent,
                    ViewGroup.LayoutParams.WrapContent)
                {
                    RightMargin = UiHelper.Dp(_context, 4)
                });

                checkBox = new MaterialCheckBox(_context)
                {
                    Focusable = false,
                    FocusableInTouchMode = false,
                    Clickable = false
                };
                row.AddView(checkBox, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WrapContent,
                    ViewGroup.LayoutParams.WrapContent));

                row.Tag = new ViewHolder(iconView, title, subtitle, badge, checkBox);
            }

            Drawable? icon = AppIconCache.GetIcon(_context, app.PackageName);
            if (icon != null)
                iconView.SetImageDrawable(icon);
            else
                iconView.SetImageResource(Resource.Drawable.ic_apps_24);

            checkBox.Checked = isChecked;
            title.Text = app.DisplayName;
            subtitle.Text = app.PackageName;

            if (!app.IsCurrentlyEnabled)
            {
                badge.Text = "FROZEN";
                badge.SetTextColor(UiHelper.OnSecondaryContainerColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.SecondaryContainerColor(_context), radiusDp: 10);
            }
            else if (app.IsUpdatedSystemApp)
            {
                badge.Text = "OEM";
                badge.SetTextColor(UiHelper.OnPrimaryContainerColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.PrimaryContainerColor(_context), radiusDp: 10);
            }
            else if (!app.HasLaunchIntent)
            {
                badge.Text = "SVC";
                badge.SetTextColor(UiHelper.OnSurfaceVariantColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.SurfaceContainerHighColor(_context), radiusDp: 10);
            }
            else
            {
                badge.Text = "USER";
                badge.SetTextColor(UiHelper.OnSurfaceVariantColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.SurfaceContainerHighColor(_context), radiusDp: 10);
            }

            return row;
        }

        private sealed class ViewHolder : Java.Lang.Object
        {
            public ViewHolder(
                ImageView icon,
                TextView title,
                TextView subtitle,
                TextView badge,
                MaterialCheckBox checkBox)
            {
                Icon = icon;
                Title = title;
                Subtitle = subtitle;
                Badge = badge;
                CheckBox = checkBox;
            }

            public ImageView Icon { get; }
            public TextView Title { get; }
            public TextView Subtitle { get; }
            public TextView Badge { get; }
            public MaterialCheckBox CheckBox { get; }
        }
    }
}
