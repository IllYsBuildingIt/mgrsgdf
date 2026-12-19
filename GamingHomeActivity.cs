using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using Android.Window;
using AndroidX.AppCompat.App;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.Chip;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using MGRSGDF.Adb;
using ColorStateList = Android.Content.Res.ColorStateList;

namespace MGRSGDF;

[Activity(
    Label = "MGRSGDF Home",
    LaunchMode = LaunchMode.SingleTask,
    StateNotNeeded = true,
    Exported = true,
    ExcludeFromRecents = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden,
    Theme = "@style/Theme.MGRSGDF")]
[IntentFilter(
    new[] { Intent.ActionMain },
    Categories = new[] { Intent.CategoryHome, Intent.CategoryDefault })]
public sealed class GamingHomeActivity : AppCompatActivity
{
    private enum DrawerFilter
    {
        All,
        Games,
        Frozen,
        Active
    }

    private AppSettings _settings = null!;
    private AdbShellRunner _shellRunner = null!;
    private FreezeManager _freezeManager = null!;
    private GameProfileManager _profileManager = null!;
    private ThermalMonitor _thermalMonitor = null!;
    private AudioReactiveController _audioController = null!;

    private readonly Handler _handler = new(Looper.MainLooper!);
    private Action? _countdownTickAction;
    private int _countdownRemainingSec;

    private GestureDetector _homeGestureDetector = null!;
    private View _drawerOverlay = null!;
    private bool _isDrawerOpen;
    private DrawerFilter _activeFilter = DrawerFilter.All;

    private readonly List<DrawerAppInfo> _allDrawerApps = new();
    private readonly List<DrawerAppInfo> _filteredDrawerApps = new();
    private DrawerAppAdapter _drawerAdapter = null!;

    private ImageView _gameIconView = null!;
    private TextView _statusStripView = null!;
    private TextView _sessionInfoView = null!;
    private TextView _feedbackView = null!;
    private LinearLayout _quickGamesStrip = null!;
    private MaterialButton _launchGameButton = null!;
    private MaterialButton _exitGamingButton = null!;
    private MaterialSwitch _fpsSwitch = null!;
    private MaterialSwitch _tempSwitch = null!;

    // Temporary unfrozen auto-freeze countdown banner
    private MaterialCardView _tempBannerCard = null!;
    private TextView _tempBannerText = null!;

    // Drawer controls
    private EditText _drawerSearchInput = null!;
    private ListView _drawerListView = null!;
    private readonly Dictionary<DrawerFilter, Chip> _drawerFilterChips = new();

    private IOnBackInvokedCallback? _backCallback;
    private bool _suppressFpsSwitch;
    private bool _suppressTempSwitch;
    private bool _isRestoring;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AppBootstrap.EnsureInitialized(this);

        _settings = new AppSettings(this);
        _shellRunner = new AdbShellRunner(this, _settings);
        _freezeManager = new FreezeManager(this, _shellRunner, _settings);
        _profileManager = new GameProfileManager(this, _settings);
        _thermalMonitor = new ThermalMonitor(this, _settings);
        _audioController = new AudioReactiveController(this, _settings, _shellRunner);
        _audioController.SetEnabled(_settings.AudioReactiveEnabled);

        FpsOverlayService.RunningStateChanged += OnFpsStateChanged;
        _thermalMonitor.SnapshotUpdated += OnThermalUpdated;
        UiHelper.ApplySystemBars(this, UiHelper.BackgroundColor(this));

        _homeGestureDetector = new GestureDetector(this, new SwipeGestureListener(
            onSwipeUp: () =>
            {
                if (!_isDrawerOpen)
                    SetDrawerOpen(true);
            },
            onSwipeDown: () =>
            {
                if (_isDrawerOpen)
                    SetDrawerOpen(false);
            }));

        SetContentView(BuildLayout());
        RegisterBackCallback();

        if (_settings.AutoStartFpsOverlayOnGamingMode &&
            Settings.CanDrawOverlays(this) &&
            !FpsOverlayService.IsRunning &&
            _freezeManager.GetSavedSessionState() != null)
        {
            FpsOverlayService.StartIfPermitted(this);
        }

        RefreshState();
        _ = _thermalMonitor.SampleAsync(_shellRunner);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _audioController.SetEnabled(_settings.AudioReactiveEnabled);
        RefreshState();
        _ = _thermalMonitor.SampleAsync(_shellRunner);
        CheckTempUnfrozenAutoFreeze();
    }

    protected override void OnPause()
    {
        CancelCountdown();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        CancelCountdown();
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && _backCallback != null)
        {
            OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(_backCallback);
            _backCallback = null;
        }

        FpsOverlayService.RunningStateChanged -= OnFpsStateChanged;
        _thermalMonitor.SnapshotUpdated -= OnThermalUpdated;
        _audioController.Dispose();
        _thermalMonitor.Dispose();
        _shellRunner.Dispose();
        base.OnDestroy();
    }

    public override bool DispatchTouchEvent(MotionEvent? e)
    {
        if (e != null && !_isDrawerOpen)
        {
            _homeGestureDetector.OnTouchEvent(e);
        }
        return base.DispatchTouchEvent(e);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    public override void OnBackPressed()
    {
        if (_isDrawerOpen)
        {
            SetDrawerOpen(false);
        }
        // Otherwise intentional no-op so pressing Back does not leave Home launcher.
    }

    private void OnFpsStateChanged(object? sender, EventArgs e)
    {
        if (!IsFinishing && !IsDestroyed)
            RunOnUiThread(SyncFpsSwitch);
    }

    private void OnThermalUpdated(object? sender, ThermalSnapshot snapshot)
    {
        if (IsFinishing || IsDestroyed)
            return;

        RunOnUiThread(() => UpdateStatusStrip(snapshot));
    }

    private View BuildLayout()
    {
        var rootFrame = new FrameLayout(this);
        rootFrame.SetBackgroundColor(UiHelper.BackgroundColor(this));
        UiHelper.ApplySystemBarInsetsPadding(rootFrame, 0);

        rootFrame.AddView(BuildHomeSurface(), new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));

        _drawerOverlay = BuildAppDrawerSheet();
        _drawerOverlay.Visibility = ViewStates.Gone;
        rootFrame.AddView(_drawerOverlay, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));

        return rootFrame;
    }

    private View BuildHomeSurface()
    {
        int pad = UiHelper.Dp(this, 18);
        var container = new LinearLayout(this) { Orientation = Orientation.Vertical };
        container.SetPadding(pad, UiHelper.Dp(this, 14), pad, UiHelper.Dp(this, 12));

        // Top compact status pill strip
        _statusStripView = new TextView(this)
        {
            Text = "MGRSGDF Daily Home • Checking status...",
            TextSize = 12f,
            Gravity = GravityFlags.Center
        };
        _statusStripView.SetTextColor(UiHelper.OnSecondaryContainerColor(this));
        _statusStripView.Background = UiHelper.CreateRoundedBox(this, UiHelper.SecondaryContainerColor(this), radiusDp: 16);
        _statusStripView.SetPadding(UiHelper.Dp(this, 12), UiHelper.Dp(this, 6), UiHelper.Dp(this, 12), UiHelper.Dp(this, 6));
        container.AddView(_statusStripView, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.CenterHorizontal,
            BottomMargin = UiHelper.Dp(this, 12)
        });

        // Temporary unfrozen auto-freeze countdown banner
        _tempBannerCard = UiHelper.CreateCard(
            this,
            paddingDp: 12,
            cornerRadiusDp: 18,
            backgroundColor: UiHelper.PrimaryContainerColor(this));
        _tempBannerCard.Visibility = ViewStates.Gone;

        var bannerCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _tempBannerText = new TextView(this) { TextSize = 13f };
        _tempBannerText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _tempBannerText.SetTextColor(UiHelper.OnPrimaryContainerColor(this));
        bannerCol.AddView(_tempBannerText);

        var bannerRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bannerRow.SetPadding(0, UiHelper.Dp(this, 8), 0, 0);

        MaterialButton keepBtn = UiHelper.CreateFilledButton(
            this,
            "Keep Open",
            UiHelper.SurfaceColor(this),
            UiHelper.OnSurfaceColor(this),
            verticalPaddingDp: 6);
        keepBtn.Click += (_, _) =>
        {
            CancelCountdown();
            _settings.ClearTemporarilyUnfrozenPackages();
            _tempBannerCard.Visibility = ViewStates.Gone;
            MgrsgdfEventLog.Log("Launcher", "Kept temporary app(s) enabled");
            RefreshDrawerList();
        };
        bannerRow.AddView(keepBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 8)
        });

        MaterialButton freezeNowBtn = UiHelper.CreateFilledButton(
            this,
            "Freeze Now",
            UiHelper.PrimaryColor(this),
            UiHelper.OnPrimaryColor(this),
            verticalPaddingDp: 6);
        freezeNowBtn.Click += async (_, _) => await ExecuteTempRefreezeAsync();
        bannerRow.AddView(freezeNowBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        bannerCol.AddView(bannerRow);
        _tempBannerCard.AddView(bannerCol);
        container.AddView(_tempBannerCard, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 10)
        });

        // Main spacer to center minimal card gracefully
        container.AddView(new View(this), new LinearLayout.LayoutParams(0, 0, 1f));

        MaterialCardView card = UiHelper.CreateCard(
            this,
            paddingDp: 20,
            cornerRadiusDp: 28,
            backgroundColor: UiHelper.SurfaceContainerColor(this));
        var content = new LinearLayout(this) { Orientation = Orientation.Vertical };
        content.SetGravity(GravityFlags.CenterHorizontal);

        int heroIconSize = UiHelper.Dp(this, 56);
        _gameIconView = new ImageView(this);
        _gameIconView.SetScaleType(ImageView.ScaleType.FitCenter);
        content.AddView(_gameIconView, new LinearLayout.LayoutParams(heroIconSize, heroIconSize)
        {
            BottomMargin = UiHelper.Dp(this, 10)
        });

        var header = new TextView(this)
        {
            Text = "Gaming Mode Home",
            TextSize = 20f,
            Gravity = GravityFlags.Center
        };
        header.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        header.SetTextColor(UiHelper.PrimaryColor(this));
        content.AddView(header);

        _sessionInfoView = new TextView(this)
        {
            TextSize = 13f,
            Gravity = GravityFlags.Center
        };
        _sessionInfoView.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        _sessionInfoView.SetPadding(0, UiHelper.Dp(this, 4), 0, UiHelper.Dp(this, 14));
        content.AddView(_sessionInfoView);

        _launchGameButton = UiHelper.CreateFilledButton(
            this,
            "Launch Target Game",
            UiHelper.PrimaryColor(this),
            UiHelper.OnPrimaryColor(this),
            verticalPaddingDp: 13,
            iconResId: Resource.Drawable.ic_play_arrow_24);
        _launchGameButton.TextSize = 15.5f;
        _launchGameButton.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _launchGameButton.Click += OnLaunchGameClicked;
        content.AddView(_launchGameButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 12)
        });

        // Quick-launch horizontal strip for ALL saved Target Games
        var quickScroll = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false };
        _quickGamesStrip = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        quickScroll.AddView(_quickGamesStrip);
        content.AddView(quickScroll, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(this, 10)
        });

        MaterialSwitch fpsSwitch = null!;
        (LinearLayout fpsRow, fpsSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "FPS Overlay Pill",
            "Stays visible above your game until switched off",
            FpsOverlayService.IsRunning,
            enabled =>
            {
                if (_suppressFpsSwitch)
                    return;

                if (enabled && !FpsOverlayService.StartIfPermitted(this))
                {
                    _suppressFpsSwitch = true;
                    fpsSwitch.Checked = false;
                    _suppressFpsSwitch = false;
                    FpsOverlayService.RequestOverlayPermission(this);
                }
                else if (!enabled)
                {
                    FpsOverlayService.Stop(this);
                }
            });
        _fpsSwitch = fpsSwitch;
        fpsRow.SetPadding(UiHelper.Dp(this, 4), UiHelper.Dp(this, 4), UiHelper.Dp(this, 4), UiHelper.Dp(this, 2));
        content.AddView(fpsRow);

        MaterialSwitch tempSwitch = null!;
        (LinearLayout tempRow, tempSwitch, _, _) = UiHelper.CreateSwitchRow(
            this,
            "Temperature Overlay Pill",
            "Floating °C pill over your game until switched off",
            FpsOverlayService.IsTempRunning,
            enabled =>
            {
                if (_suppressTempSwitch)
                    return;

                if (enabled && !FpsOverlayService.StartTempIfPermitted(this))
                {
                    _suppressTempSwitch = true;
                    tempSwitch.Checked = false;
                    _suppressTempSwitch = false;
                    FpsOverlayService.RequestOverlayPermission(this);
                }
                else if (!enabled)
                {
                    FpsOverlayService.StopTemp(this);
                }
            });
        _tempSwitch = tempSwitch;
        tempRow.SetPadding(UiHelper.Dp(this, 4), UiHelper.Dp(this, 2), UiHelper.Dp(this, 4), UiHelper.Dp(this, 8));
        content.AddView(tempRow);

        var bottomBtnRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bottomBtnRow.SetPadding(0, UiHelper.Dp(this, 6), 0, 0);

        MaterialButton openAppBtn = UiHelper.CreateTonalButton(
            this,
            "Optimizer",
            10,
            Resource.Drawable.ic_tune_24);
        openAppBtn.Click += (_, _) =>
        {
            var intent = new Intent(this, typeof(MainActivity));
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop);
            StartActivity(intent);
        };
        bottomBtnRow.AddView(openAppBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = UiHelper.Dp(this, 8)
        });

        _exitGamingButton = UiHelper.CreateFilledButton(
            this,
            "Exit & Restore",
            UiHelper.ErrorContainerColor(this),
            UiHelper.OnErrorContainerColor(this),
            verticalPaddingDp: 10,
            iconResId: Resource.Drawable.ic_restore_24);
        _exitGamingButton.Click += async (_, _) => await ExitGamingModeAsync();
        bottomBtnRow.AddView(_exitGamingButton, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        content.AddView(bottomBtnRow, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        _feedbackView = new TextView(this)
        {
            TextSize = 12.5f,
            Gravity = GravityFlags.Center,
            Visibility = ViewStates.Gone
        };
        _feedbackView.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        _feedbackView.SetPadding(0, UiHelper.Dp(this, 10), 0, 0);
        content.AddView(_feedbackView);

        card.AddView(content);
        container.AddView(card, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        container.AddView(new View(this), new LinearLayout.LayoutParams(0, 0, 1f));

        // Swipe-up handle (also tappable)
        var handleRow = new LinearLayout(this) { Orientation = Orientation.Vertical };
        handleRow.SetGravity(GravityFlags.CenterHorizontal);
        handleRow.SetPadding(0, UiHelper.Dp(this, 10), 0, UiHelper.Dp(this, 6));
        handleRow.Click += (_, _) => SetDrawerOpen(true);

        var arrowIcon = new ImageView(this);
        arrowIcon.SetImageResource(Resource.Drawable.ic_keyboard_arrow_up_24);
        arrowIcon.SetColorFilter(UiHelper.OnSurfaceVariantColor(this));
        handleRow.AddView(arrowIcon, new LinearLayout.LayoutParams(UiHelper.Dp(this, 24), UiHelper.Dp(this, 24)));

        var swipeHint = new TextView(this)
        {
            Text = "Swipe up for all apps (auto-wake & re-freeze)",
            TextSize = 12f,
            Gravity = GravityFlags.Center
        };
        swipeHint.SetTextColor(UiHelper.OnSurfaceVariantColor(this));
        handleRow.AddView(swipeHint);

        container.AddView(handleRow, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        return container;
    }

    private View BuildAppDrawerSheet()
    {
        var sheet = new LinearLayout(this) { Orientation = Orientation.Vertical };
        sheet.SetBackgroundColor(UiHelper.SurfaceColor(this));

        // Grab handle bar (tap or swipe down to dismiss)
        var handleBar = new LinearLayout(this) { Orientation = Orientation.Vertical };
        handleBar.SetGravity(GravityFlags.CenterHorizontal);
        handleBar.SetPadding(0, UiHelper.Dp(this, 10), 0, UiHelper.Dp(this, 8));
        handleBar.Click += (_, _) => SetDrawerOpen(false);
        handleBar.Touch += (_, args) =>
        {
            if (args.Event != null)
                _homeGestureDetector.OnTouchEvent(args.Event);
            args.Handled = false;
        };

        var pill = new View(this);
        pill.Background = UiHelper.CreateRoundedBox(this, UiHelper.OutlineVariantColor(this), radiusDp: 4);
        handleBar.AddView(pill, new LinearLayout.LayoutParams(UiHelper.Dp(this, 40), UiHelper.Dp(this, 4))
        {
            BottomMargin = UiHelper.Dp(this, 8)
        });

        var titleRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        titleRow.SetGravity(GravityFlags.CenterVertical);
        titleRow.SetPadding(UiHelper.Dp(this, 16), 0, UiHelper.Dp(this, 12), 0);

        var drawerTitle = new TextView(this) { Text = "All Apps Drawer", TextSize = 18f };
        drawerTitle.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        drawerTitle.SetTextColor(UiHelper.OnSurfaceColor(this));
        titleRow.AddView(drawerTitle, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        MaterialButton closeBtn = UiHelper.CreateOutlinedButton(this, "Close", verticalPaddingDp: 6);
        closeBtn.Click += (_, _) => SetDrawerOpen(false);
        titleRow.AddView(closeBtn);
        handleBar.AddView(titleRow, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        sheet.AddView(handleBar);

        var header = new LinearLayout(this) { Orientation = Orientation.Vertical };
        header.SetPadding(UiHelper.Dp(this, 16), UiHelper.Dp(this, 4), UiHelper.Dp(this, 16), UiHelper.Dp(this, 6));

        (MaterialCardView searchBar, EditText searchInput, _) =
            UiHelper.CreateSearchBar(this, "Search apps & games...");
        _drawerSearchInput = searchInput;
        _drawerSearchInput.TextChanged += (_, _) => ApplyDrawerFilter();
        header.AddView(searchBar, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        var chipScroll = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false };
        chipScroll.SetPadding(0, UiHelper.Dp(this, 8), 0, UiHelper.Dp(this, 4));
        var chipGroup = new ChipGroup(this) { SingleSelection = true, SelectionRequired = true, SingleLine = true };
        chipGroup.ChipSpacingHorizontal = UiHelper.Dp(this, 8);

        AddDrawerFilterChip(chipGroup, DrawerFilter.All, "All");
        AddDrawerFilterChip(chipGroup, DrawerFilter.Games, "Games");
        AddDrawerFilterChip(chipGroup, DrawerFilter.Frozen, "Frozen");
        AddDrawerFilterChip(chipGroup, DrawerFilter.Active, "Active");
        chipScroll.AddView(chipGroup);
        header.AddView(chipScroll);
        sheet.AddView(header);

        _drawerListView = new ListView(this)
        {
            DividerHeight = 0,
            Divider = null
        };
        _drawerAdapter = new DrawerAppAdapter(this, _filteredDrawerApps);
        _drawerListView.Adapter = _drawerAdapter;

        _drawerListView.ItemClick += async (_, args) =>
        {
            if (args.Position < 0 || args.Position >= _filteredDrawerApps.Count)
                return;
            await LaunchDrawerAppAsync(_filteredDrawerApps[args.Position]);
        };
        _drawerListView.ItemLongClick += (_, args) =>
        {
            if (args.Position < 0 || args.Position >= _filteredDrawerApps.Count)
                return;
            ShowDrawerAppActions(_filteredDrawerApps[args.Position]);
        };

        sheet.AddView(_drawerListView, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            0,
            1f));

        return sheet;
    }

    private void AddDrawerFilterChip(ChipGroup group, DrawerFilter filter, string label)
    {
        Chip chip = UiHelper.CreateFilterChip(this, label, _activeFilter == filter, isChecked =>
        {
            if (!isChecked)
                return;
            _activeFilter = filter;
            ApplyDrawerFilter();
        });
        _drawerFilterChips[filter] = chip;
        group.AddView(chip);
    }

    private void SetDrawerOpen(bool open)
    {
        if (_isDrawerOpen == open)
            return;

        _isDrawerOpen = open;
        if (open)
        {
            RefreshDrawerList();
            _drawerOverlay.Visibility = ViewStates.Visible;
            _drawerOverlay.TranslationY = _drawerOverlay.Height > 0 ? _drawerOverlay.Height * 0.25f : 220f;
            _drawerOverlay.Alpha = 0f;
            _drawerOverlay.Animate()?.TranslationY(0f)?.Alpha(1f)?.SetDuration(220)?.Start();
        }
        else
        {
            _drawerOverlay.Animate()
                ?.TranslationY(_drawerOverlay.Height > 0 ? _drawerOverlay.Height * 0.2f : 180f)
                ?.Alpha(0f)
                ?.SetDuration(180)
                ?.WithEndAction(new Java.Lang.Runnable(() =>
                {
                    if (!_isDrawerOpen)
                        _drawerOverlay.Visibility = ViewStates.Gone;
                }))
                ?.Start();
        }
    }

    private void RefreshDrawerList()
    {
        HashSet<string> tempSet = _settings.GetTemporarilyUnfrozenPackages();
        _allDrawerApps.Clear();
        _allDrawerApps.AddRange(_freezeManager.GetAllDrawerApps(tempSet));
        ApplyDrawerFilter();
    }

    private void ApplyDrawerFilter()
    {
        string q = _drawerSearchInput.Text?.Trim() ?? string.Empty;
        _filteredDrawerApps.Clear();

        foreach (DrawerAppInfo app in _allDrawerApps)
        {
            bool matchesFilter = _activeFilter switch
            {
                DrawerFilter.Games => app.IsGame,
                DrawerFilter.Frozen => !app.IsEnabled,
                DrawerFilter.Active => app.IsEnabled,
                _ => true
            };
            if (!matchesFilter)
                continue;

            if (string.IsNullOrEmpty(q) ||
                app.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                app.PackageName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _filteredDrawerApps.Add(app);
            }
        }

        _drawerAdapter.NotifyDataSetChanged();
    }

    private async Task LaunchDrawerAppAsync(DrawerAppInfo app)
    {
        if (!app.IsEnabled)
        {
            Toast.MakeText(this, $"Waking {app.DisplayName}...", ToastLength.Short)?.Show();
            ShellResult enableRes = await _freezeManager.EnablePackageForTempUseAsync(app.PackageName);
            if (!enableRes.IsSuccess)
            {
                UiHelper.ShowAlert(this, "Could Not Wake App", enableRes.GetDiagnosticSummary());
                return;
            }
        }

        GameProfile? profile = _profileManager.GetProfile(app.PackageName);
        if (profile != null)
        {
            await _profileManager.ApplyProfileAsync(profile, _shellRunner);
        }

        SetDrawerOpen(false);
        if (!LauncherHelper.LaunchApp(this, app.PackageName))
        {
            UiHelper.ShowAlert(this, "Launch Failed", $"Android could not launch {app.DisplayName}.");
        }
    }

    private void ShowDrawerAppActions(DrawerAppInfo app)
    {
        string toggleLabel = app.IsEnabled ? "Freeze Now" : "Wake & Launch";
        string[] options = { "Launch", toggleLabel, "Pin (Always Keep Enabled)", "Configure Game Profile" };

        new MaterialAlertDialogBuilder(this)
            .SetTitle(app.DisplayName)
            ?.SetItems(options, async (_, args) =>
            {
                switch (args.Which)
                {
                    case 0:
                        await LaunchDrawerAppAsync(app);
                        break;
                    case 1:
                        if (app.IsEnabled)
                        {
                            ShellResult res = await _freezeManager.FreezeSinglePackageAsync(app.PackageName);
                            Toast.MakeText(this, res.IsSuccess ? $"Froze {app.DisplayName}" : res.GetDiagnosticSummary(), ToastLength.Short)?.Show();
                            RefreshDrawerList();
                            RefreshState();
                        }
                        else
                        {
                            await LaunchDrawerAppAsync(app);
                        }
                        break;
                    case 2:
                        HashSet<string> whitelist = _settings.GetWhitelistedPackages();
                        whitelist.Add(app.PackageName);
                        _settings.SetWhitelistedPackages(whitelist);
                        _settings.RemoveTemporarilyUnfrozenPackage(app.PackageName);
                        Toast.MakeText(this, $"{app.DisplayName} pinned (won't be auto-frozen).", ToastLength.Short)?.Show();
                        RefreshDrawerList();
                        break;
                    case 3:
                        GameProfileDialogHelper.ShowEditor(this, _freezeManager, _profileManager, app.PackageName, RefreshState);
                        break;
                }
            })
            ?.SetNegativeButton("Cancel", (_, _) => { })
            ?.Show();
    }

    private void CheckTempUnfrozenAutoFreeze()
    {
        CancelCountdown();
        HashSet<string> tempApps = _settings.GetTemporarilyUnfrozenPackages();
        if (tempApps.Count == 0)
        {
            _tempBannerCard.Visibility = ViewStates.Gone;
            return;
        }

        if (!_settings.AutoFreezeTempAppsOnHome)
        {
            _tempBannerText.Text = $"{tempApps.Count} temporary app(s) currently awake";
            _tempBannerCard.Visibility = ViewStates.Visible;
            return;
        }

        int delay = _settings.TempAutoFreezeDelaySeconds;
        if (delay <= 0)
        {
            _ = ExecuteTempRefreezeAsync();
            return;
        }

        _countdownRemainingSec = delay;
        _tempBannerCard.Visibility = ViewStates.Visible;
        UpdateCountdownText(tempApps);

        _countdownTickAction = () =>
        {
            _countdownRemainingSec--;
            HashSet<string> current = _settings.GetTemporarilyUnfrozenPackages();
            if (current.Count == 0)
            {
                _tempBannerCard.Visibility = ViewStates.Gone;
                return;
            }

            if (_countdownRemainingSec <= 0)
            {
                _ = ExecuteTempRefreezeAsync();
            }
            else
            {
                UpdateCountdownText(current);
                _handler.PostDelayed(_countdownTickAction!, 1000);
            }
        };
        _handler.PostDelayed(_countdownTickAction, 1000);
    }

    private void UpdateCountdownText(HashSet<string> tempApps)
    {
        string firstLabel = _freezeManager.GetAppDisplayName(tempApps.First());
        string extra = tempApps.Count > 1 ? $" (+{tempApps.Count - 1})" : string.Empty;
        _tempBannerText.Text = $"Re-freezing {firstLabel}{extra} in {_countdownRemainingSec}s";
    }

    private async Task ExecuteTempRefreezeAsync()
    {
        CancelCountdown();
        HashSet<string> tempApps = _settings.GetTemporarilyUnfrozenPackages();
        if (tempApps.Count == 0)
        {
            _tempBannerCard.Visibility = ViewStates.Gone;
            return;
        }

        int count = await _freezeManager.RefreezeTempPackagesAsync(tempApps);
        _tempBannerCard.Visibility = ViewStates.Gone;
        if (count > 0)
        {
            Toast.MakeText(this, $"Re-froze {count} temporary app(s).", ToastLength.Short)?.Show();
        }
        RefreshState();
        if (_isDrawerOpen)
            RefreshDrawerList();
    }

    private void CancelCountdown()
    {
        if (_countdownTickAction != null)
        {
            _handler.RemoveCallbacks(_countdownTickAction);
            _countdownTickAction = null;
        }
    }

    private void RefreshState()
    {
        SyncFpsSwitch();

        string? primaryPkg = _settings.PrimaryTargetGame;
        if (string.IsNullOrWhiteSpace(primaryPkg))
        {
            _launchGameButton.Text = "Select Target Game";
            _gameIconView.SetImageResource(Resource.Drawable.ic_sports_esports_24);
            _gameIconView.SetColorFilter(UiHelper.PrimaryColor(this));
        }
        else
        {
            string label = _freezeManager.GetAppDisplayName(primaryPkg);
            _launchGameButton.Text = $"Launch {label}";
            Drawable? icon = AppIconCache.GetIcon(this, primaryPkg);
            if (icon != null)
            {
                _gameIconView.ClearColorFilter();
                _gameIconView.SetImageDrawable(icon);
            }
            else
            {
                _gameIconView.SetImageResource(Resource.Drawable.ic_sports_esports_24);
                _gameIconView.SetColorFilter(UiHelper.PrimaryColor(this));
            }
        }

        // Rebuild quick games strip so you can launch ANY saved target game immediately
        _quickGamesStrip.RemoveAllViews();
        foreach (string gamePkg in _settings.GetTargetGames())
        {
            string pkgCopy = gamePkg;
            string gLabel = _freezeManager.GetAppDisplayName(pkgCopy);
            var chip = UiHelper.CreateFilterChip(this, gLabel, string.Equals(pkgCopy, primaryPkg, StringComparison.Ordinal), _ => { });
            chip.Checkable = false;
            chip.Click += (_, _) => _ = LaunchTargetWithProfileAsync(pkgCopy);
            _quickGamesStrip.AddView(chip, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                RightMargin = UiHelper.Dp(this, 8)
            });
        }

        FreezeSessionState? session = _freezeManager.GetSavedSessionState();
        if (session == null || session.FrozenPackages.Count == 0)
        {
            _sessionInfoView.Text = "No apps frozen • Swipe up to launch any app";
        }
        else
        {
            _sessionInfoView.Text =
                $"{session.FrozenPackages.Count} background app(s) frozen • " +
                $"{session.SavedAccessibilityServices.Count} accessibility service(s) backed up";
        }

        UpdateStatusStrip(null);
    }

    private void UpdateStatusStrip(ThermalSnapshot? thermal)
    {
        FreezeSessionState? session = _freezeManager.GetSavedSessionState();
        int frozen = session?.FrozenPackages.Count ?? 0;
        float? batteryTemp = thermal?.BatteryTempC ?? _thermalMonitor.ReadBatteryTempCelsius();
        string temp = batteryTemp.HasValue ? $"{batteryTemp.Value:0.0}°C" : "--°C";
        string thermalTag = thermal?.IsThrottling == true ? $" • {thermal.StatusLabel}" : string.Empty;
        _statusStripView.Text = $"{frozen} frozen  •  {temp}{thermalTag}";
    }

    private void SyncFpsSwitch()
    {
        _suppressFpsSwitch = true;
        _fpsSwitch.Checked = FpsOverlayService.IsRunning;
        _suppressFpsSwitch = false;

        _suppressTempSwitch = true;
        _tempSwitch.Checked = FpsOverlayService.IsTempRunning;
        _suppressTempSwitch = false;
    }

    private async Task LaunchTargetWithProfileAsync(string targetPkg)
    {
        GameProfile? profile = _profileManager.GetProfile(targetPkg);
        if (profile != null)
        {
            await _profileManager.ApplyProfileAsync(profile, _shellRunner);
        }

        if (!LauncherHelper.LaunchAppAndTrimMemory(this, targetPkg))
        {
            _feedbackView.Text = $"Could not launch {targetPkg}. Pick another target game or check if it is enabled.";
            _feedbackView.Visibility = ViewStates.Visible;
        }
    }

    private void OnLaunchGameClicked(object? sender, EventArgs e)
    {
        string? targetPkg = _settings.PrimaryTargetGame;
        if (string.IsNullOrWhiteSpace(targetPkg))
        {
            EngineUiHelper.ShowPrimaryTargetGameDialog(this, _freezeManager, _settings, RefreshState);
            return;
        }

        _ = LaunchTargetWithProfileAsync(targetPkg);
    }

    private async Task ExitGamingModeAsync()
    {
        if (_isRestoring)
            return;

        CancelCountdown();
        _isRestoring = true;
        _exitGamingButton.Enabled = false;
        _launchGameButton.Enabled = false;
        _feedbackView.Text = "Unfreezing background apps and restoring services...";
        _feedbackView.Visibility = ViewStates.Visible;

        try
        {
            RestoreOperationResult result = await _freezeManager.UnfreezeAndRestoreAsync();
            _settings.ClearTemporarilyUnfrozenPackages();
            await _profileManager.RestoreTuningAsync(_shellRunner);

            if (!result.Succeeded)
            {
                _feedbackView.Text = result.Summary;
                ShowRestoreIssueDialog(result.Summary);
                return;
            }

            if (!_settings.KeepFpsAcrossGamingExit && FpsOverlayService.IsRunning)
            {
                FpsOverlayService.StopFps(this);
            }

            if (!_settings.KeepTempAcrossGamingExit && FpsOverlayService.IsTempRunning)
            {
                FpsOverlayService.StopTemp(this);
            }

            _feedbackView.Text = result.Summary;
            LauncherHelper.OpenHomeSettings(this);
            Finish();
        }
        catch (Exception ex)
        {
            _feedbackView.Text = $"Restore error: {ex.Message}";
            ShowRestoreIssueDialog(ex.Message);
        }
        finally
        {
            _isRestoring = false;
            _exitGamingButton.Enabled = true;
            _launchGameButton.Enabled = true;
        }
    }

    private void ShowRestoreIssueDialog(string errorMessage)
    {
        if (IsFinishing || IsDestroyed)
            return;

        new MaterialAlertDialogBuilder(this)
            .SetTitle("Restore Needs Attention")
            ?.SetMessage($"{errorMessage}\n\nYou can restart the built-in ADB engine or still switch back to your default Home launcher.")
            ?.SetPositiveButton("Open Home Settings", (_, _) =>
            {
                LauncherHelper.OpenHomeSettings(this);
                Finish();
            })
            ?.SetNeutralButton("Restart ADB Engine", async (_, _) =>
            {
                await _shellRunner.StartEngineAsync();
                RefreshState();
            })
            ?.SetNegativeButton("Stay Here", (_, _) => { })
            ?.Show();
    }

    private void RegisterBackCallback()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
            return;

        _backCallback = new DrawerAwareBackCallback(() =>
        {
            if (_isDrawerOpen)
                SetDrawerOpen(false);
        });
        OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(
            IOnBackInvokedDispatcher.PriorityDefault,
            _backCallback);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    private sealed class DrawerAwareBackCallback : Java.Lang.Object, IOnBackInvokedCallback
    {
        private readonly Action _onBack;

        public DrawerAwareBackCallback(Action onBack)
        {
            _onBack = onBack;
        }

        public void OnBackInvoked() => _onBack();
    }

    private sealed class SwipeGestureListener : GestureDetector.SimpleOnGestureListener
    {
        private const int SwipeThresholdPx = 100;
        private const int SwipeVelocityThreshold = 200;

        private readonly Action _onSwipeUp;
        private readonly Action _onSwipeDown;

        public SwipeGestureListener(Action onSwipeUp, Action onSwipeDown)
        {
            _onSwipeUp = onSwipeUp;
            _onSwipeDown = onSwipeDown;
        }

        public override bool OnFling(MotionEvent? e1, MotionEvent? e2, float velocityX, float velocityY)
        {
            if (e1 == null || e2 == null)
                return false;

            float diffY = e2.GetY() - e1.GetY();
            float diffX = e2.GetX() - e1.GetX();
            if (MathF.Abs(diffY) > MathF.Abs(diffX) &&
                MathF.Abs(diffY) > SwipeThresholdPx &&
                MathF.Abs(velocityY) > SwipeVelocityThreshold)
            {
                if (diffY < 0)
                    _onSwipeUp();
                else
                    _onSwipeDown();
                return true;
            }

            return false;
        }
    }

    private sealed class DrawerAppAdapter : BaseAdapter<DrawerAppInfo>
    {
        private readonly Context _context;
        private readonly IReadOnlyList<DrawerAppInfo> _items;

        public DrawerAppAdapter(Context context, IReadOnlyList<DrawerAppInfo> items)
        {
            _context = context;
            _items = items;
        }

        public override DrawerAppInfo this[int position] => _items[position];
        public override int Count => _items.Count;
        public override long GetItemId(int position) => position;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            DrawerAppInfo app = _items[position];

            LinearLayout row;
            ImageView iconView;
            TextView title;
            TextView subtitle;
            TextView badge;

            if (convertView is LinearLayout existing && existing.Tag is DrawerHolder holder)
            {
                row = existing;
                iconView = holder.Icon;
                title = holder.Title;
                subtitle = holder.Subtitle;
                badge = holder.Badge;
            }
            else
            {
                row = new LinearLayout(_context) { Orientation = Orientation.Horizontal };
                row.SetGravity(GravityFlags.CenterVertical);
                row.SetPadding(UiHelper.Dp(_context, 16), UiHelper.Dp(_context, 10), UiHelper.Dp(_context, 16), UiHelper.Dp(_context, 10));

                int iconSize = UiHelper.Dp(_context, 42);
                iconView = new ImageView(_context);
                iconView.SetScaleType(ImageView.ScaleType.FitCenter);
                row.AddView(iconView, new LinearLayout.LayoutParams(iconSize, iconSize)
                {
                    RightMargin = UiHelper.Dp(_context, 14)
                });

                var col = new LinearLayout(_context) { Orientation = Orientation.Vertical };
                title = new TextView(_context) { TextSize = 15f };
                title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
                title.SetTextColor(UiHelper.OnSurfaceColor(_context));
                title.SetSingleLine(true);
                col.AddView(title);

                subtitle = new TextView(_context) { TextSize = 12f };
                subtitle.SetTextColor(UiHelper.OnSurfaceVariantColor(_context));
                subtitle.SetSingleLine(true);
                col.AddView(subtitle);

                row.AddView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
                {
                    RightMargin = UiHelper.Dp(_context, 8)
                });

                badge = new TextView(_context) { TextSize = 10.5f };
                badge.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
                badge.SetPadding(UiHelper.Dp(_context, 8), UiHelper.Dp(_context, 3), UiHelper.Dp(_context, 8), UiHelper.Dp(_context, 3));
                row.AddView(badge);

                row.Tag = new DrawerHolder(iconView, title, subtitle, badge);
            }

            Drawable? icon = AppIconCache.GetIcon(_context, app.PackageName);
            if (icon != null)
                iconView.SetImageDrawable(icon);
            else
                iconView.SetImageResource(app.IsGame ? Resource.Drawable.ic_sports_esports_24 : Resource.Drawable.ic_apps_24);

            iconView.Alpha = app.IsEnabled ? 1f : 0.45f;
            title.Text = app.DisplayName;
            title.Alpha = app.IsEnabled ? 1f : 0.72f;
            subtitle.Text = app.PackageName;

            if (!app.IsEnabled)
            {
                badge.Text = "FROZEN";
                badge.SetTextColor(UiHelper.OnSecondaryContainerColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.SecondaryContainerColor(_context), radiusDp: 10);
            }
            else if (app.IsTempUnfrozen)
            {
                badge.Text = "TEMP";
                badge.SetTextColor(UiHelper.OnPrimaryContainerColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.PrimaryContainerColor(_context), radiusDp: 10);
            }
            else if (app.IsGame)
            {
                badge.Text = "GAME";
                badge.SetTextColor(UiHelper.OnPrimaryColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.PrimaryColor(_context), radiusDp: 10);
            }
            else
            {
                badge.Text = "ACTIVE";
                badge.SetTextColor(UiHelper.OnSurfaceVariantColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.SurfaceContainerHighColor(_context), radiusDp: 10);
            }

            return row;
        }

        private sealed class DrawerHolder : Java.Lang.Object
        {
            public DrawerHolder(ImageView icon, TextView title, TextView subtitle, TextView badge)
            {
                Icon = icon;
                Title = title;
                Subtitle = subtitle;
                Badge = badge;
            }

            public ImageView Icon { get; }
            public TextView Title { get; }
            public TextView Subtitle { get; }
            public TextView Badge { get; }
        }
    }
}
