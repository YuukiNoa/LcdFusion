using Microsoft.Win32;
using LibUsbDotNet;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using LcdFusion.Drivers;
using LcdFusion.UI;

namespace LcdFusion
{
    internal sealed class MainWindow : Window
    {
        private static readonly LinearGradientBrush DrawerEdgeShadowBrush = CreateDrawerEdgeShadowBrush();

        private static LinearGradientBrush CreateDrawerEdgeShadowBrush()
        {
            var b = new LinearGradientBrush(
                Color.FromArgb(0, 0, 0, 0),
                Color.FromArgb(108, 0, 0, 0),
                new Point(0, 0),
                new Point(1, 0));
            b.Freeze();
            return b;
        }

        private readonly ContentEngine _engine;
        private readonly AppSettings _settings;
        private readonly List<ScreenViewModel> _screens = new List<ScreenViewModel>();
        private readonly Dictionary<string, ScreenViewModel> _screenMap =
            new Dictionary<string, ScreenViewModel>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<IDynamicPanelDriver> _panelDriverSubs = new HashSet<IDynamicPanelDriver>();

        private Border _windowShell;
        private Button _settingsBtn;
        private Button _maxRestoreBtn;
        private OverviewStageView _overviewStage;
        private FocusStageView _focusStage;
        private Grid _rightDrawerWrapper;
        private Border _rightDrawerHost;
        private EditDrawerView _editDrawer;
        private SettingsDrawerView _settingsDrawer;
        private Window _settingsWindow;

        private ScaleTransform _overviewScale;
        private TranslateTransform _overviewTranslate;
        private ScaleTransform _focusScale;
        private TranslateTransform _drawerTranslate;

        private string _editingScreenKey = "";
        private bool _transitioning;
        private int _transitionSeq;
        private bool _hasInitialScan;
        private volatile bool _startupProfileLoaded;
        private bool _isFirstLaunchNoProfile;
        private DeviceSnapshot _snapshot;
        private string _lastSnapshotUiSig = "";
        private bool _lastMythRunning;
        private bool _lastTrccRunning;

        private List<GpuAdapterInfo> _availableGpus = new List<GpuAdapterInfo>();
        private ScreenOffBehavior _screenOffBehavior = ScreenOffBehavior.RunNormally;
        private int _wallpaperMaxFps;
        private int _wallpaperRenderScale = 100;
        private bool _autoStart;
        private volatile bool _valkProbedThisSession;
        private volatile bool _refreshing;
        private volatile bool _disposed;

        // Event-driven preview updates (0 Hz when static or powered off)
        private volatile bool _previewActive;
        private int _previewDispatchPending;
        private bool _windowOccluded;
        private long _lastStatusRefreshMs = -10000;
        private readonly Stopwatch _uiClock = Stopwatch.StartNew();
        private readonly DispatcherTimer _statusTimer;
        private readonly DispatcherTimer _deviceChangeDebounce;
        private readonly DispatcherTimer _autoSaveTimer;

        // Throttled single-flight off-UI-thread brightness writes (preserves latest value per screen)
        private readonly DispatcherTimer _brightnessTimer;
        private readonly Dictionary<string, int> _pendingBrightness =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly object _brightnessQueueLock = new object();
        private readonly Dictionary<string, int> _queuedBrightnessWrites =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private bool _brightnessWorkerRunning;
        private readonly ManualResetEventSlim _brightnessWorkerIdle = new ManualResetEventSlim(true);

        // Single-flight power toggle queue (prevents UI freeze and guarantees latest state per screen)
        private readonly object _powerQueueLock = new object();
        private readonly Dictionary<string, bool> _queuedPowerToggles =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private bool _powerWorkerRunning;
        private readonly ManualResetEventSlim _powerWorkerIdle = new ManualResetEventSlim(true);

        // Serializes off-UI-thread engine runtime configuration updates
        private readonly object _engineConfigLock = new object();
        private readonly CancellationTokenSource _lifecycleCts = new CancellationTokenSource();
        private Task _startupInitTask;
        private bool _pawnIoInstalled;
        private string _pawnIoVersion = "";

        // Split & serialized single-flight auto-save state
        private bool _profileDirty;
        private bool _settingsDirty;
        private readonly object _saveQueueLock = new object();
        private readonly object _saveIoLock = new object();
        private ProfileData _queuedProfileSave;
        private AppSettings _queuedSettingsSave;
        private bool _saveWorkerRunning;

        private HwndSource _hwndSource;
        private IntPtr _displayPowerNotifyHandle;
        private System.Windows.Forms.NotifyIcon _tray;
        private System.Drawing.Icon _trayIcon;
        private TrayMenuWindow _trayMenu;
        private bool _trayHinted;

        public MainWindow()
        {
            if (Application.Current == null || Application.Current.Resources.MergedDictionaries.Count == 0)
                Resources.MergedDictionaries.Add(Theme.Shared);

            _settings = ProfileService.LoadSettings();
            if (!string.IsNullOrEmpty(_settings.Lang) && Array.IndexOf(Loc.Codes, _settings.Lang) >= 0)
                Loc.Lang = _settings.Lang;
            if (_settings.RecentLocalFiles == null) _settings.RecentLocalFiles = new List<string>();
            if (_settings.ScreenSettings == null) _settings.ScreenSettings = new List<ScreenSettingEntry>();

            _settings.ValkyriePanel = string.IsNullOrWhiteSpace(_settings.ValkyriePanel) ? "auto" : _settings.ValkyriePanel;
            _settings.BoWeiBrightness = _settings.BoWeiBrightness >= 0 && _settings.BoWeiBrightness <= 100
                ? _settings.BoWeiBrightness
                : 100;
            _settings.WallpaperGpu = GpuCatalog.NormalizeKey(_settings.WallpaperGpu);
            _screenOffBehavior = ContentEngine.ParseScreenOffBehavior(_settings.ScreenOffBehavior);
            _wallpaperMaxFps = ContentEngine.NormalizeWallpaperMaxFps(_settings.WallpaperMaxFps);
            _wallpaperRenderScale = ContentEngine.NormalizeWallpaperRenderScale(_settings.WallpaperRenderScale);

            _engine = new ContentEngine(_settings.ValkyrieRotation, _settings.BoWeiRotation, _settings.ThermalrightRotation);
            _engine.ConfigureWallpaper(_settings.WallpaperRendererPath ?? "", _settings.WallpaperAssetsDir ?? "");
            _engine.SetScreenOffBehavior(_screenOffBehavior);
            _engine.SetWallpaperPerformance(_wallpaperMaxFps, _wallpaperRenderScale);
            _engine.PreviewFrameReady += OnEnginePreviewFrameReady;

            Title = "LcdFusion";
            Width = 980;
            Height = 640;
            MinWidth = 760;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(BackgroundProperty, "Bg");
            SetResourceReference(ForegroundProperty, "Text");
            FontFamily = new FontFamily("Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            Icon = BuildWindowIcon();
            Theme.ApplyCustomChrome(this);

            Content = BuildWindowUi();

            _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _autoSaveTimer.Tick += delegate
            {
                _autoSaveTimer.Stop();
                FlushAutoSaveAsync();
            };

            _brightnessTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _brightnessTimer.Tick += delegate
            {
                _brightnessTimer.Stop();
                FlushPendingBrightnessAsync();
            };

            _deviceChangeDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _deviceChangeDebounce.Tick += delegate
            {
                _deviceChangeDebounce.Stop();
                if (!_disposed) RefreshStatus();
            };

            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _statusTimer.Tick += OnStatusTimerTick;
            _statusTimer.Start();

            Loc.Changed += OnLanguageChanged;
            try { SystemEvents.SessionSwitch += OnSessionSwitch; } catch { }

            PreviewKeyDown += OnWindowPreviewKeyDown;
            Loaded += OnMainWindowLoaded;
            Activated += delegate { OnWindowVisibilityOrFocusChanged(true); };
            Deactivated += delegate { OnWindowVisibilityOrFocusChanged(false); };
            IsVisibleChanged += delegate { OnWindowVisibilityOrFocusChanged(false); };
            LocationChanged += delegate { if (!IsActive) UpdatePreviewVisibility(); };
            SizeChanged += delegate { if (!IsActive) UpdatePreviewVisibility(); };

            SetupTray();
            SetPreviewRendering(false);

            // Offload slow GPU enumeration, schtasks auto-start check, USB panel probing, and profile
            // deserialization/wallpaper spawn off the UI thread so the main window appears instantly.
            StartBackgroundInitialization();
        }

        private void StartBackgroundInitialization()
        {
            AppSettings initSettings = _settings.DeepCloneForSave();
            CancellationToken ct = _lifecycleCts.Token;
            _startupInitTask = Task.Run(delegate
            {
                List<GpuAdapterInfo> gpus = null;
                bool autoStart = false;
                bool pawnIoInstalled = false;
                string pawnIoVersion = "";
                bool firstLaunchNoProfile = false;

                if (_disposed || ct.IsCancellationRequested) return;
                try { gpus = GpuCatalog.EnumerateGpus(); }
                catch { gpus = new List<GpuAdapterInfo>(); }

                if (_disposed || ct.IsCancellationRequested) return;
                try { autoStart = AutoStartService.IsEnabled(); }
                catch { autoStart = false; }

                if (_disposed || ct.IsCancellationRequested) return;
                try
                {
                    pawnIoInstalled = PawnIoInstallerService.IsInstalled();
                    pawnIoVersion = pawnIoInstalled ? PawnIoInstallerService.GetInstalledVersionString() : "";
                }
                catch { pawnIoInstalled = false; pawnIoVersion = ""; }

                if (_disposed || ct.IsCancellationRequested) return;

                try
                {
                    lock (_engineConfigLock)
                    {
                        if (_disposed || ct.IsCancellationRequested) return;
                        _engine.SetWallpaperGpu(initSettings.WallpaperGpu, gpus);
                    }
                }
                catch { }

                if (_disposed || ct.IsCancellationRequested) return;

                try
                {
                    ProfileData startupProfile = ProfileService.LoadLast();
                    if (startupProfile == null && !string.IsNullOrEmpty(initSettings.LastProfile))
                        startupProfile = ProfileService.Load(initSettings.LastProfile);

                    if (_disposed || ct.IsCancellationRequested) return;

                    bool autoStream = startupProfile == null || startupProfile.Streaming;
                    if (startupProfile != null)
                    {
                        _engine.Apply(startupProfile);
                        _engine.SetTargets(startupProfile.TargetValk, startupProfile.TargetBoWei, startupProfile.TargetThermal);
                    }
                    else
                    {
                        firstLaunchNoProfile = true;
                        _engine.SetTargets(true, true, true);
                        _engine.Edit(ScreenId.Valkyrie, s => s.RoundMask = initSettings.GetRoundMask(ScreenKeys.Valkyrie));
                        _engine.Edit(ScreenId.BoWei, s => s.RoundMask = initSettings.GetRoundMask(ScreenKeys.BoWei));
                        _engine.Edit(ScreenId.Thermalright, s => s.RoundMask = initSettings.GetRoundMask(ScreenKeys.Thermalright));
                    }

                    _startupProfileLoaded = true;
                    if (!_disposed && !ct.IsCancellationRequested)
                    {
                        if (autoStream) _engine.StartStreaming();
                        else _engine.Start();
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Startup", "Background profile startup failed", ex);
                    _startupProfileLoaded = true;
                    if (!_disposed && !ct.IsCancellationRequested) _engine.StartStreaming();
                }

                if (_disposed || ct.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_disposed) return;
                        _availableGpus = gpus ?? new List<GpuAdapterInfo>();
                        _autoStart = autoStart;
                        _pawnIoInstalled = pawnIoInstalled;
                        _pawnIoVersion = pawnIoVersion;
                        if (firstLaunchNoProfile)
                            _isFirstLaunchNoProfile = true;
                        if (_settingsWindow != null)
                            _settingsDrawer.Bind(BuildSettingsSnapshot());
                        RefreshStatus();
                    }));
                }
                catch { }

                // Low-priority background orphan media blob cleanup after startup settles.
                if (!_disposed && !ct.IsCancellationRequested)
                {
                    Task.Run(delegate
                    {
                        if (_disposed || ct.IsCancellationRequested) return;
                        try { ProfileService.CleanupOrphanedMediaBlobs(); } catch { }
                    });
                }
            });
        }

        // ---- UI Shell Construction --------------------------------------------------

        private UIElement BuildWindowUi()
        {
            var outer = new Grid();
            outer.SetResourceReference(Panel.BackgroundProperty, "Bg");

            // Subtle glacier-blue top-left ambient Mica glow
            var glowLayer = new Border { IsHitTestVisible = false };
            glowLayer.SetResourceReference(Border.BackgroundProperty, "WindowGlowBrush");
            outer.Children.Add(glowLayer);

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            root.Children.Add(BuildTitleBar());

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Left Stage Host (OverviewStageView & FocusStageView)
            var stageHost = new Grid { ClipToBounds = true };

            _overviewStage = new OverviewStageView { RenderTransformOrigin = new Point(0.5, 0.5) };
            _overviewScale = new ScaleTransform(1.0, 1.0);
            _overviewTranslate = new TranslateTransform(0, 0);
            var ovGroup = new TransformGroup();
            ovGroup.Children.Add(_overviewScale);
            ovGroup.Children.Add(_overviewTranslate);
            _overviewStage.RenderTransform = ovGroup;
            _overviewStage.PowerToggled += OnToggleScreenPower;
            _overviewStage.EditClicked += EnterEditMode;
            _overviewStage.WinUsbBindClicked += OnBindWinUsb;
            _overviewStage.ReleaseVendorClicked += OnReleaseVendorSoftware;
            _overviewStage.ViewportChanged += SyncEnginePreviewTargets;
            stageHost.Children.Add(_overviewStage);

            _focusStage = new FocusStageView
            {
                Visibility = Visibility.Collapsed,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            _focusScale = new ScaleTransform(1.0, 1.0);
            _focusStage.RenderTransform = _focusScale;
            _focusStage.BackClicked += ExitEditMode;
            _focusStage.PowerToggled += OnToggleScreenPower;
            _focusStage.RotateClicked += OnRotateScreen;
            _focusStage.RoundMaskToggled += OnToggleRoundMask;
            _focusStage.TransformChanged += delegate { ScheduleAutoSave(profileDirty: true, settingsDirty: false); };
            stageHost.Children.Add(_focusStage);

            body.Children.Add(stageHost);

            // Right Slide-in Drawer Host (320px) with shader-free frozen gradient shadow strip
            _editDrawer = new EditDrawerView();
            _editDrawer.SceneChanged += OnDrawerSceneChanged;
            _editDrawer.BrightnessChanged += OnBrightnessChanged;
            _editDrawer.RecentFileAdded += OnRecentFileAdded;

            _settingsDrawer = new SettingsDrawerView();
            _settingsDrawer.CloseRequested += CloseSettingsDrawer;
            _settingsDrawer.AutoStartToggled += OnAutoStartToggled;
            _settingsDrawer.LanguageSelected += OnLanguageSelected;
            _settingsDrawer.ScreenOffChanged += OnScreenOffChanged;
            _settingsDrawer.GpuSelected += OnGpuSelected;
            _settingsDrawer.MaxFpsChanged += OnMaxFpsChanged;
            _settingsDrawer.RenderScaleChanged += OnRenderScaleChanged;
            _settingsDrawer.WallpaperPathsChanged += OnWallpaperPathsChanged;
            _settingsDrawer.ValkyriePanelChanged += OnValkyriePanelChanged;
            _settingsDrawer.InstallPawnIoRequested += OnInstallPawnIoRequested;
            _settingsDrawer.AboutRequested += ShowAboutDialog;

            _drawerTranslate = new TranslateTransform(0, 0);
            _rightDrawerHost = new Border
            {
                Width = 320,
                BorderThickness = new Thickness(1, 0, 0, 0)
            };
            _rightDrawerHost.SetResourceReference(Border.BackgroundProperty, "DrawerBg");
            _rightDrawerHost.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");

            var shadowStrip = new Border
            {
                Width = 16,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-16, 0, 0, 0),
                Background = DrawerEdgeShadowBrush,
                IsHitTestVisible = false
            };

            _rightDrawerWrapper = new Grid
            {
                Width = 320,
                Visibility = Visibility.Collapsed,
                RenderTransform = _drawerTranslate
            };
            _rightDrawerWrapper.Children.Add(shadowStrip);
            _rightDrawerWrapper.Children.Add(_rightDrawerHost);
            Grid.SetColumn(_rightDrawerWrapper, 1);
            body.Children.Add(_rightDrawerWrapper);

            Grid.SetRow(body, 1);
            root.Children.Add(body);
            outer.Children.Add(root);

            _windowShell = new Border { Child = outer };
            UpdateWindowChromeState();
            return _windowShell;
        }

        private UIElement BuildTitleBar()
        {
            var bar = new Border
            {
                Height = 44,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            bar.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Left: Minimal Logo + App Title
            var brand = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0)
            };
            brand.Children.Add(UiIcons.CreateAppLogo());
            brand.Children.Add(new TextBlock
            {
                Text = "LcdFusion",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiIcons.FreezeBrush("#F1F5F9"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 0, 0)
            });
            grid.Children.Add(brand);

            // Right: Ghost Settings Gear + Divider + Caption Buttons
            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            _settingsBtn = new Button
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(0, 0, 6, 0),
                Content = UiIcons.CreateIcon(UiIcons.SettingsGear, 15.5)
            };
            _settingsBtn.SetResourceReference(StyleProperty, "GhostIconBtn");
            WindowChrome.SetIsHitTestVisibleInChrome(_settingsBtn, true);
            UiIcons.ApplyFastTooltip(_settingsBtn, Loc.T("tip.settings"));
            _settingsBtn.Click += delegate { ToggleSettingsDrawer(); };
            right.Children.Add(_settingsBtn);

            right.Children.Add(new Border
            {
                Width = 1,
                Height = 16,
                Background = UiIcons.FreezeBrush("#14FFFFFF"),
                Margin = new Thickness(2, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            var minBtn = CaptionButton("─", "WinCaptionBtn", delegate { WindowState = WindowState.Minimized; });
            _maxRestoreBtn = CaptionButton("□", "WinCaptionBtn", delegate
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            });
            var closeBtn = CaptionButton("✕", "WinCloseBtn", delegate { Close(); });

            right.Children.Add(minBtn);
            right.Children.Add(_maxRestoreBtn);
            right.Children.Add(closeBtn);

            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            bar.Child = grid;
            return bar;
        }

        private Button CaptionButton(string glyph, string styleKey, Action onClick)
        {
            var btn = new Button
            {
                Content = glyph,
                Style = (Style)FindResource(styleKey)
            };
            WindowChrome.SetIsHitTestVisibleInChrome(btn, true);
            btn.Click += delegate { if (onClick != null) onClick(); };
            return btn;
        }

        // ---- Mode Transitions & Animations ------------------------------------------

        private void ResetOverviewTransformAndOpacity()
        {
            _overviewStage.BeginAnimation(OpacityProperty, null);
            _overviewScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _overviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _overviewTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            _overviewStage.Opacity = 1.0;
            _overviewScale.ScaleX = 1.0;
            _overviewScale.ScaleY = 1.0;
            _overviewTranslate.Y = 0.0;
        }

        private void ResetFocusTransformAndOpacity()
        {
            _focusStage.BeginAnimation(OpacityProperty, null);
            _focusScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _focusScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _focusStage.Opacity = 1.0;
            _focusScale.ScaleX = 1.0;
            _focusScale.ScaleY = 1.0;
        }

        private void ResetDrawerTransformAndOpacity()
        {
            _rightDrawerWrapper.BeginAnimation(OpacityProperty, null);
            _drawerTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            _rightDrawerWrapper.Opacity = 1.0;
            _drawerTranslate.X = 0.0;
        }

        private void EnterEditMode(string screenKey)
        {
            if (_transitioning || string.IsNullOrEmpty(screenKey)) return;
            ScreenViewModel vm;
            if (!_screenMap.TryGetValue(screenKey, out vm)) return;

            _editingScreenKey = screenKey;
            _transitioning = true;
            int seq = ++_transitionSeq;

            ResetOverviewTransformAndOpacity();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease };
            var scaleOut = new DoubleAnimation(1.0, 0.94, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease };

            fadeOut.Completed += delegate
            {
                if (_disposed || seq != _transitionSeq || !string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                    return;

                // Re-verify device didn't unplug during the 170ms fade-out animation.
                ScreenViewModel liveVm;
                if (!_screenMap.TryGetValue(screenKey, out liveVm))
                {
                    _transitioning = false;
                    _editingScreenKey = "";
                    _overviewStage.Visibility = Visibility.Visible;
                    ResetOverviewTransformAndOpacity();
                    SyncEnginePreviewTargets();
                    return;
                }

                _overviewStage.Visibility = Visibility.Collapsed;
                ResetOverviewTransformAndOpacity();

                _focusStage.Bind(liveVm, _engine);
                _editDrawer.Bind(liveVm, _engine, _settings.RecentLocalFiles, autoSelectTab: true);
                _rightDrawerHost.Child = _editDrawer;

                ResetFocusTransformAndOpacity();
                _focusStage.Opacity = 0.0;
                _focusScale.ScaleX = 0.92;
                _focusScale.ScaleY = 0.92;
                _focusStage.Visibility = Visibility.Visible;

                ResetDrawerTransformAndOpacity();
                _rightDrawerWrapper.Opacity = 0.0;
                _drawerTranslate.X = 28.0;
                _rightDrawerWrapper.Visibility = Visibility.Visible;

                var focusFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
                var focusZoom = new DoubleAnimation(0.92, 1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
                var drawerFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
                var drawerSlide = new DoubleAnimation(28.0, 0.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };

                focusFade.Completed += delegate
                {
                    if (seq != _transitionSeq) return;
                    _transitioning = false;
                    ResetFocusTransformAndOpacity();
                    ResetDrawerTransformAndOpacity();
                };
                _focusStage.BeginAnimation(OpacityProperty, focusFade);
                _focusScale.BeginAnimation(ScaleTransform.ScaleXProperty, focusZoom);
                _focusScale.BeginAnimation(ScaleTransform.ScaleYProperty, focusZoom);
                _rightDrawerWrapper.BeginAnimation(OpacityProperty, drawerFade);
                _drawerTranslate.BeginAnimation(TranslateTransform.XProperty, drawerSlide);

                SyncEnginePreviewTargets();
                SchedulePreviewPump();
            };

            _overviewStage.BeginAnimation(OpacityProperty, fadeOut);
            _overviewScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleOut);
            _overviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleOut);
        }

        private void ExitEditMode()
        {
            if (string.IsNullOrEmpty(_editingScreenKey)) return;
            if (_editDrawer != null)
            {
                _editDrawer.Unbind();
            }
            if (_focusStage != null)
            {
                _focusStage.Unbind();
            }
            _rightDrawerHost.Child = null;

            _editingScreenKey = "";
            _transitioning = false;
            int seq = ++_transitionSeq;

            ResetFocusTransformAndOpacity();
            _focusStage.Visibility = Visibility.Collapsed;
            ResetDrawerTransformAndOpacity();
            _rightDrawerWrapper.Visibility = Visibility.Collapsed;

            _overviewStage.RefreshAllCards();
            ResetOverviewTransformAndOpacity();
            _overviewStage.Opacity = 0.0;
            _overviewScale.ScaleX = 0.95;
            _overviewScale.ScaleY = 0.95;
            _overviewTranslate.Y = 10.0;
            _overviewStage.Visibility = Visibility.Visible;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var ovFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
            var scAnim = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
            var trAnim = new DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
            ovFade.Completed += delegate
            {
                if (seq == _transitionSeq) ResetOverviewTransformAndOpacity();
            };
            _overviewStage.BeginAnimation(OpacityProperty, ovFade);
            _overviewScale.BeginAnimation(ScaleTransform.ScaleXProperty, scAnim);
            _overviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, scAnim);
            _overviewTranslate.BeginAnimation(TranslateTransform.YProperty, trAnim);

            SyncEnginePreviewTargets();
            SchedulePreviewPump();
        }

        private void ToggleSettingsDrawer()
        {
            if (_settingsWindow != null)
            {
                if (_settingsWindow.WindowState == WindowState.Minimized)
                    _settingsWindow.WindowState = WindowState.Normal;
                _settingsWindow.Activate();
                return;
            }

            _settingsDrawer.Bind(BuildSettingsSnapshot());
            RefreshPawnIoStatusAsync();

            var outer = new Grid();
            outer.SetResourceReference(Panel.BackgroundProperty, "Bg");
            var glow = new Border { IsHitTestVisible = false };
            glow.SetResourceReference(Border.BackgroundProperty, "WindowGlowBrush");
            outer.Children.Add(glow);
            outer.Children.Add(_settingsDrawer);

            var frame = new Border
            {
                BorderThickness = new Thickness(1),
                Child = outer
            };
            frame.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");

            var win = new Window
            {
                Title = Loc.T("settings.title"),
                Owner = this,
                Width = 420,
                Height = 500,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.None,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Background = Brushes.Transparent,
                Content = frame
            };
            if (Application.Current == null || Application.Current.Resources.MergedDictionaries.Count == 0)
                win.Resources.MergedDictionaries.Add(Theme.Shared);
            WindowChrome.SetWindowChrome(win, new WindowChrome
            {
                CaptionHeight = 46,
                ResizeBorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                GlassFrameThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            });
            win.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    win.Close();
                }
            };
            win.Closed += delegate
            {
                outer.Children.Remove(_settingsDrawer);
                if (object.ReferenceEquals(_settingsWindow, win))
                    _settingsWindow = null;
            };

            _settingsWindow = win;
            win.Show();
        }

        private void CloseSettingsDrawer()
        {
            if (_settingsWindow != null)
            {
                _settingsWindow.Close();
            }
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (!string.IsNullOrEmpty(_editingScreenKey))
            {
                e.Handled = true;
                ExitEditMode();
            }
        }

        // ---- Screen Actions & Auto-Save ---------------------------------------------

        private void OnToggleScreenPower(string screenKey)
        {
            ToggleScreenPowerInternal(screenKey);
        }

        private bool ToggleScreenPowerInternal(string screenKey)
        {
            ScreenViewModel vm;
            bool curOn = _screenMap.TryGetValue(screenKey, out vm) ? vm.IsPoweredOn : _engine.GetTarget(screenKey);
            bool nextOn = !curOn;

            if (vm != null)
                vm.IsPoweredOn = nextOn;

            _lastSnapshotUiSig = "";
            if (string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                _focusStage.Refresh();
            else
                _overviewStage.RefreshAllCards();

            SyncEnginePreviewTargets();

            // Enqueue into a single-flight coalescing worker so rapid clicks preserve the latest state
            // per screen in strict order without blocking the UI thread.
            bool startWorker = false;
            lock (_powerQueueLock)
            {
                _queuedPowerToggles[screenKey] = nextOn;
                if (!_powerWorkerRunning)
                {
                    _powerWorkerRunning = true;
                    _powerWorkerIdle.Reset();
                    startWorker = true;
                }
            }
            if (startWorker)
            {
                Task.Run(RunSerializedPowerWorker);
            }
            return nextOn;
        }

        private void RunSerializedPowerWorker()
        {
            try
            {
                while (true)
                {
                    List<KeyValuePair<string, bool>> batch;
                    lock (_powerQueueLock)
                    {
                        if (_queuedPowerToggles.Count == 0)
                        {
                            _powerWorkerRunning = false;
                            _powerWorkerIdle.Set();
                            return;
                        }
                        batch = new List<KeyValuePair<string, bool>>(_queuedPowerToggles);
                        _queuedPowerToggles.Clear();
                    }

                    bool anyTurnedOn = false;
                    for (int i = 0; i < batch.Count; i++)
                    {
                        if (_disposed) break;
                        try { _engine.SetTarget(batch[i].Key, batch[i].Value); } catch { }
                        if (batch[i].Value) anyTurnedOn = true;
                    }

                    if (!_disposed && !Dispatcher.HasShutdownStarted)
                    {
                        bool pump = anyTurnedOn;
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(delegate
                            {
                                if (_disposed) return;
                                ScheduleAutoSave(profileDirty: true, settingsDirty: false);
                                if (pump) SchedulePreviewPump();
                            }));
                        }
                        catch { }
                    }
                }
            }
            finally
            {
                lock (_powerQueueLock)
                {
                    _powerWorkerRunning = false;
                    _powerWorkerIdle.Set();
                }
            }
        }

        private void DrainPendingPowerTogglesSync()
        {
            // Wait briefly for any in-flight worker turn to finish, then apply any remaining queued items synchronously.
            try { _powerWorkerIdle.Wait(1500); } catch { }
            List<KeyValuePair<string, bool>> remaining = null;
            lock (_powerQueueLock)
            {
                if (_queuedPowerToggles.Count > 0)
                {
                    remaining = new List<KeyValuePair<string, bool>>(_queuedPowerToggles);
                    _queuedPowerToggles.Clear();
                }
            }
            if (remaining != null)
            {
                for (int i = 0; i < remaining.Count; i++)
                {
                    try { _engine.SetTarget(remaining[i].Key, remaining[i].Value); } catch { }
                }
            }
        }

        private void OnRotateScreen(string screenKey)
        {
            int cur = _engine.EffectiveRotation(screenKey);
            int next = (cur + 90) % 360;
            _engine.SetScreenRotation(screenKey, next);
            _settings.SetRotation(screenKey, next);

            ScreenViewModel vm;
            if (_screenMap.TryGetValue(screenKey, out vm))
            {
                vm.Rotation = next;
                int cw, ch;
                _engine.CanvasSize(screenKey, out cw, out ch);
                vm.CanvasWidth = cw;
                vm.CanvasHeight = ch;
                vm.LastPreviewSeq = 0;
            }

            _lastSnapshotUiSig = "";
            if (string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                _focusStage.Refresh();
            else
                _overviewStage.RefreshAllCards();

            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
        }

        private void OnToggleRoundMask(string screenKey)
        {
            bool nextMask = !_engine.GetSceneSnapshot(screenKey).RoundMask;
            _engine.Edit(screenKey, s => s.RoundMask = nextMask);
            _settings.SetRoundMask(screenKey, nextMask);

            ScreenViewModel vm;
            if (_screenMap.TryGetValue(screenKey, out vm))
                vm.RoundMask = nextMask;

            _lastSnapshotUiSig = "";
            if (string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                _focusStage.Refresh();
            _overviewStage.RefreshAllCards();
            ScheduleAutoSave(profileDirty: true, settingsDirty: true);
        }

        private void OnDrawerSceneChanged(string screenKey)
        {
            if (string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                _focusStage.Refresh();
            ScheduleAutoSave(profileDirty: true, settingsDirty: false);
        }

        private void OnBrightnessChanged(string screenKey, int percent)
        {
            _settings.SetBrightness(screenKey, percent);
            _pendingBrightness[screenKey] = percent;
            if (!_brightnessTimer.IsEnabled)
                _brightnessTimer.Start();
            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
        }

        private void FlushPendingBrightnessAsync()
        {
            if (_pendingBrightness.Count == 0) return;
            bool startWorker = false;
            lock (_brightnessQueueLock)
            {
                foreach (KeyValuePair<string, int> kv in _pendingBrightness)
                    _queuedBrightnessWrites[kv.Key] = kv.Value;
                _pendingBrightness.Clear();
                if (!_brightnessWorkerRunning)
                {
                    _brightnessWorkerRunning = true;
                    _brightnessWorkerIdle.Reset();
                    startWorker = true;
                }
            }

            if (startWorker)
            {
                Task.Run(RunSerializedBrightnessWorker);
            }
        }

        private void RunSerializedBrightnessWorker()
        {
            try
            {
                while (true)
                {
                    List<KeyValuePair<string, int>> batch;
                    lock (_brightnessQueueLock)
                    {
                        if (_queuedBrightnessWrites.Count == 0)
                        {
                            _brightnessWorkerRunning = false;
                            _brightnessWorkerIdle.Set();
                            return;
                        }
                        batch = new List<KeyValuePair<string, int>>(_queuedBrightnessWrites);
                        _queuedBrightnessWrites.Clear();
                    }

                    for (int i = 0; i < batch.Count; i++)
                    {
                        if (_disposed) break;
                        ApplyBrightnessToHardware(batch[i].Key, batch[i].Value);
                    }
                }
            }
            finally
            {
                lock (_brightnessQueueLock)
                {
                    _brightnessWorkerRunning = false;
                    _brightnessWorkerIdle.Set();
                }
            }
        }

        private void DrainPendingBrightnessSync()
        {
            if (_pendingBrightness.Count > 0)
            {
                lock (_brightnessQueueLock)
                {
                    foreach (KeyValuePair<string, int> kv in _pendingBrightness)
                        _queuedBrightnessWrites[kv.Key] = kv.Value;
                    _pendingBrightness.Clear();
                }
            }
            try { _brightnessWorkerIdle.Wait(1000); } catch { }
            List<KeyValuePair<string, int>> remaining = null;
            lock (_brightnessQueueLock)
            {
                if (_queuedBrightnessWrites.Count > 0)
                {
                    remaining = new List<KeyValuePair<string, int>>(_queuedBrightnessWrites);
                    _queuedBrightnessWrites.Clear();
                }
            }
            if (remaining != null)
            {
                for (int i = 0; i < remaining.Count; i++)
                    ApplyBrightnessToHardware(remaining[i].Key, remaining[i].Value);
            }
        }

        private void ApplyBrightnessToHardware(string screenKey, int percent)
        {
            try
            {
                ILcdDriver driver = _engine.GetDriver(screenKey);
                if (driver != null) driver.SetBrightness(percent);
            }
            catch { }
        }

        private void OnRecentFileAdded(string path)
        {
            _settings.AddRecentLocalFile(path);
            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
        }

        private void OnBindWinUsb(string screenKey)
        {
            ScreenViewModel vm;
            if (!_screenMap.TryGetValue(screenKey, out vm) || string.IsNullOrEmpty(vm.HardwareId)) return;
            string hwId = vm.HardwareId;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg;
                bool ok = Drivers.Common.WinUsbBinder.TryBindWinUsb(hwId, out msg);
                if (_disposed || Dispatcher.HasShutdownStarted) return;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_disposed) return;
                        ShowOwnedMessageBox(msg, "LcdFusion", ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
                        RefreshStatus();
                    }));
                }
                catch { }
            });
        }

        private void OnReleaseVendorSoftware()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                VendorService.StopConflictingSoftware();
                if (_disposed || Dispatcher.HasShutdownStarted) return;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (!_disposed) RefreshStatus();
                    }));
                }
                catch { }
            });
        }

        // ---- Settings Callbacks -----------------------------------------------------

        private SettingsStateSnapshot BuildSettingsSnapshot()
        {
            bool hasValk = _screenMap.ContainsKey(ScreenKeys.Valkyrie);
            return new SettingsStateSnapshot
            {
                AutoStart = _autoStart,
                LangCode = Loc.Lang,
                ScreenOff = _screenOffBehavior,
                WallpaperGpuKey = _settings.WallpaperGpu ?? GpuCatalog.AutoKey,
                AvailableGpus = _availableGpus,
                WallpaperMaxFps = _wallpaperMaxFps,
                WallpaperRenderScale = _wallpaperRenderScale,
                RendererExePath = _settings.WallpaperRendererPath ?? "",
                ResolvedRendererExe = _engine.ResolvedWallpaperRendererPath(),
                AssetsDirPath = _settings.WallpaperAssetsDir ?? "",
                ResolvedAssetsDir = _engine.ResolvedWallpaperAssetsDir(),
                HasValkyrie = hasValk,
                ValkyriePanelMode = _settings.ValkyriePanel ?? "auto",
                PawnIoInstalled = _pawnIoInstalled,
                PawnIoVersion = _pawnIoVersion,
                PawnIoInstalling = PawnIoInstallerService.IsInstalling
            };
        }

        private void RefreshPawnIoStatusAsync()
        {
            CancellationToken ct = _lifecycleCts.Token;
            Task.Run(delegate
            {
                if (_disposed || ct.IsCancellationRequested) return;
                bool installed = false;
                string ver = "";
                try
                {
                    installed = PawnIoInstallerService.IsInstalled();
                    ver = installed ? PawnIoInstallerService.GetInstalledVersionString() : "";
                }
                catch { installed = false; ver = ""; }

                if (_disposed || ct.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_disposed) return;
                        bool changed = _pawnIoInstalled != installed || !string.Equals(_pawnIoVersion, ver, StringComparison.Ordinal);
                        _pawnIoInstalled = installed;
                        _pawnIoVersion = ver;
                        if (changed && _settingsWindow != null)
                            _settingsDrawer.Bind(BuildSettingsSnapshot());
                    }));
                }
                catch { }
            });
        }

        private bool _pawnIoCheckedOnStartup;

        private async void OnMainWindowLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_pawnIoCheckedOnStartup) return;
                _pawnIoCheckedOnStartup = true;
                if (_settings.PawnIoPromptDismissed) return;

                CancellationToken ct = _lifecycleCts.Token;
                bool installed = await Task.Run(() => PawnIoInstallerService.IsInstalled(), ct);
                if (_disposed || ct.IsCancellationRequested) return;
                _pawnIoInstalled = installed;
                if (installed) return;

                await Task.Delay(600, ct);
                if (_disposed || ct.IsCancellationRequested || Dispatcher.HasShutdownStarted || !IsVisible || WindowState == WindowState.Minimized) return;

                installed = await Task.Run(() => PawnIoInstallerService.IsInstalled(), ct);
                if (_disposed || ct.IsCancellationRequested) return;
                _pawnIoInstalled = installed;
                if (installed) return;

                MessageBoxResult res = MessageBox.Show(
                    this,
                    Loc.T("pawnio.prompt"),
                    "LCD Fusion",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (_disposed) return;
                if (res == MessageBoxResult.Yes)
                {
                    await RunPawnIoInstallAsync();
                }
                else
                {
                    _settings.PawnIoPromptDismissed = true;
                    ScheduleAutoSave(profileDirty: false, settingsDirty: true);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLogger.Error("UI", "OnMainWindowLoaded failed", ex);
            }
        }

        private async void OnInstallPawnIoRequested()
        {
            try
            {
                await RunPawnIoInstallAsync();
            }
            catch (Exception ex)
            {
                AppLogger.Error("UI", "OnInstallPawnIoRequested failed", ex);
            }
        }

        private async Task RunPawnIoInstallAsync()
        {
            if (PawnIoInstallerService.IsInstalling) return;

            var task = PawnIoInstallerService.DownloadAndInstallAsync();
            if (_settingsWindow != null) _settingsDrawer.Bind(BuildSettingsSnapshot());

            PawnIoInstallResult result = await task;
            if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

            try
            {
                bool installed = await Task.Run(() => PawnIoInstallerService.IsInstalled());
                string ver = installed ? await Task.Run(() => PawnIoInstallerService.GetInstalledVersionString()) : "";
                if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                _pawnIoInstalled = installed;
                _pawnIoVersion = ver;
            }
            catch { }

            if (_settingsWindow != null) _settingsDrawer.Bind(BuildSettingsSnapshot());

            if (result.Success)
            {
                _settings.PawnIoPromptDismissed = false;
                ScheduleAutoSave(profileDirty: false, settingsDirty: true);
                string msg = result.RebootRequired ? Loc.T("pawnio.reboot") : Loc.T("pawnio.ok");
                ShowOwnedMessageBox(msg, "LCD Fusion", MessageBoxImage.Information);
            }
            else
            {
                string msg = Loc.T("pawnio.fail", result.ErrorMessage);
                ShowOwnedMessageBox(msg, "LCD Fusion", MessageBoxImage.Warning);
            }
        }

        private void ShowOwnedMessageBox(string message, string title, MessageBoxImage icon)
        {
            Window owner = (_settingsWindow != null && _settingsWindow.IsVisible)
                ? _settingsWindow
                : (IsVisible ? this : null);
            if (owner != null)
                MessageBox.Show(owner, message, title, MessageBoxButton.OK, icon);
            else
                MessageBox.Show(message, title, MessageBoxButton.OK, icon);
        }

        private void OnAutoStartToggled(bool enable)
        {
            _autoStart = enable;
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = enable ? AutoStartService.Enable() : AutoStartService.Disable();
                bool actual = ok ? enable : AutoStartService.IsEnabled();
                if (_disposed || Dispatcher.HasShutdownStarted) return;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_disposed) return;
                        _autoStart = actual;
                        if (_settingsWindow != null) _settingsDrawer.Bind(BuildSettingsSnapshot());
                    }));
                }
                catch { }
            });
        }

        private void OnLanguageSelected(string code)
        {
            _settings.Lang = code;
            Loc.Set(code);
            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
        }

        private void OnLanguageChanged()
        {
            _lastSnapshotUiSig = "";
            UiIcons.ApplyFastTooltip(_settingsBtn, Loc.T("tip.settings"));
            _overviewStage.SetScreens(_screens, _hasInitialScan, _lastMythRunning || _lastTrccRunning);
            if (!string.IsNullOrEmpty(_editingScreenKey))
            {
                _focusStage.Refresh();
                _editDrawer.Refresh();
            }
            if (_settingsWindow != null)
            {
                _settingsWindow.Title = Loc.T("settings.title");
                _settingsDrawer.Bind(BuildSettingsSnapshot());
            }
            CloseTrayMenu();
        }

        private void OnScreenOffChanged(ScreenOffBehavior mode)
        {
            _screenOffBehavior = mode;
            _settings.ScreenOffBehavior = ContentEngine.ScreenOffBehaviorToSetting(mode);
            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
            Task.Run(delegate
            {
                lock (_engineConfigLock)
                {
                    if (_disposed) return;
                    try { _engine.SetScreenOffBehavior(mode); } catch { }
                }
            });
        }

        private void OnGpuSelected(string gpuKey)
        {
            string normalized = GpuCatalog.NormalizeKey(gpuKey);
            _settings.WallpaperGpu = normalized;
            List<GpuAdapterInfo> gpusSnap = _availableGpus != null ? new List<GpuAdapterInfo>(_availableGpus) : new List<GpuAdapterInfo>();
            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
            Task.Run(delegate
            {
                lock (_engineConfigLock)
                {
                    if (_disposed) return;
                    try { _engine.SetWallpaperGpu(normalized, gpusSnap); } catch { }
                }
            });
        }

        private void OnMaxFpsChanged(int fps)
        {
            _wallpaperMaxFps = ContentEngine.NormalizeWallpaperMaxFps(fps);
            _settings.WallpaperMaxFps = _wallpaperMaxFps;
            int targetFps = _wallpaperMaxFps;
            int targetScale = _wallpaperRenderScale;
            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
            Task.Run(delegate
            {
                lock (_engineConfigLock)
                {
                    if (_disposed) return;
                    try { _engine.SetWallpaperPerformance(targetFps, targetScale); } catch { }
                }
            });
        }

        private void OnRenderScaleChanged(int scalePct)
        {
            _wallpaperRenderScale = ContentEngine.NormalizeWallpaperRenderScale(scalePct);
            _settings.WallpaperRenderScale = _wallpaperRenderScale;
            int targetFps = _wallpaperMaxFps;
            int targetScale = _wallpaperRenderScale;
            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
            Task.Run(delegate
            {
                lock (_engineConfigLock)
                {
                    if (_disposed) return;
                    try { _engine.SetWallpaperPerformance(targetFps, targetScale); } catch { }
                }
            });
        }

        private void OnWallpaperPathsChanged(string rendererPath, string assetsDir)
        {
            string rPath = rendererPath ?? "";
            string aDir = assetsDir ?? "";
            _settings.WallpaperRendererPath = rPath;
            _settings.WallpaperAssetsDir = aDir;
            if (_editDrawer != null) _editDrawer.InvalidateWallpaperCatalog();
            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
            Task.Run(delegate
            {
                lock (_engineConfigLock)
                {
                    if (_disposed) return;
                    try { _engine.ConfigureWallpaper(rPath, aDir); } catch { }
                }
            });
        }

        private void OnValkyriePanelChanged(string panelMode)
        {
            string mode = string.IsNullOrWhiteSpace(panelMode) ? "auto" : panelMode;
            _settings.ValkyriePanel = mode;
            if (string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase))
                _valkProbedThisSession = false;

            string fallback = _settings.LastDetectedValkyriePanel ?? "";
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (_disposed) return;
                try
                {
                    IPanelConfigurableDriver valkPanel = _engine.GetDriver(ScreenKeys.Valkyrie).AsCapability<IPanelConfigurableDriver>();
                    if (valkPanel != null)
                        valkPanel.ConfigurePanel(mode, fallback);
                }
                catch { }
                if (!_disposed)
                    _engine.InvalidateScreen(ScreenKeys.Valkyrie);
            });
            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
        }

        private void ScheduleAutoSave(bool profileDirty = true, bool settingsDirty = true)
        {
            if (profileDirty) _profileDirty = true;
            if (settingsDirty) _settingsDirty = true;
            _autoSaveTimer.Stop();
            _autoSaveTimer.Start();
        }

        private void FlushAutoSaveAsync()
        {
            ProfileData profileSnap = null;
            AppSettings settingsSnap = null;

            if (_profileDirty && _startupProfileLoaded)
            {
                _profileDirty = false;
                try
                {
                    bool tv = _engine.GetTarget(ScreenKeys.Valkyrie);
                    bool tb = _engine.GetTarget(ScreenKeys.BoWei);
                    bool tt = _engine.GetTarget(ScreenKeys.Thermalright);
                    profileSnap = _engine.Capture(tv, tb, tt, ScreenId.Valkyrie);
                }
                catch { }
            }

            if (_settingsDirty)
            {
                _settingsDirty = false;
                _settings.Lang = Loc.Lang;
                settingsSnap = _settings.DeepCloneForSave();
            }

            if (profileSnap == null && settingsSnap == null) return;

            bool startWorker = false;
            lock (_saveQueueLock)
            {
                if (profileSnap != null) _queuedProfileSave = profileSnap;
                if (settingsSnap != null) _queuedSettingsSave = settingsSnap;
                if (!_saveWorkerRunning)
                {
                    _saveWorkerRunning = true;
                    startWorker = true;
                }
            }

            if (startWorker)
            {
                Task.Run(RunSerializedSaveWorker);
            }
        }

        private void RunSerializedSaveWorker()
        {
            while (true)
            {
                ProfileData p;
                AppSettings s;
                lock (_saveQueueLock)
                {
                    p = _queuedProfileSave;
                    s = _queuedSettingsSave;
                    _queuedProfileSave = null;
                    _queuedSettingsSave = null;
                    if (p == null && s == null)
                    {
                        _saveWorkerRunning = false;
                        return;
                    }
                }

                lock (_saveIoLock)
                {
                    if (p != null) { try { ProfileService.SaveLast(p); } catch { } }
                    if (s != null) { try { ProfileService.SaveSettings(s); } catch { } }
                }
            }
        }

        private void FlushAutoSaveSync()
        {
            ProfileData profileSnap = null;
            if (_startupProfileLoaded)
            {
                try
                {
                    bool tv = _engine.GetTarget(ScreenKeys.Valkyrie);
                    bool tb = _engine.GetTarget(ScreenKeys.BoWei);
                    bool tt = _engine.GetTarget(ScreenKeys.Thermalright);
                    profileSnap = _engine.Capture(tv, tb, tt, ScreenId.Valkyrie);
                }
                catch { }
            }
            _settings.Lang = Loc.Lang;
            AppSettings settingsSnap = _settings.DeepCloneForSave();
            _profileDirty = false;
            _settingsDirty = false;

            // Drop any stale queued snapshots and write latest synchronously under _saveIoLock.
            lock (_saveQueueLock)
            {
                _queuedProfileSave = null;
                _queuedSettingsSave = null;
            }
            lock (_saveIoLock)
            {
                if (profileSnap != null) { try { ProfileService.SaveLast(profileSnap); } catch { } }
                try { ProfileService.SaveSettings(settingsSnap); } catch { }
            }
        }

        // ---- Background Device Discovery & Preview Sync -----------------------------

        private void RefreshStatus()
        {
            if (_refreshing || _disposed) return;
            _refreshing = true;
            _lastStatusRefreshMs = _uiClock.ElapsedMilliseconds;
            AppSettings settingsSnap = _settings.DeepCloneForSave();

            ThreadPool.QueueUserWorkItem(delegate
            {
                DeviceSnapshot snap = null;
                bool myth = false, trcc = false;
                string detectedValkPanel = null;
                try
                {
                    snap = DeviceService.Read();
                    myth = VendorService.IsMythCoolRunning(true);
                    trcc = VendorService.IsTrccRunning(true);

                    // Sync all drivers OFF the UI thread so creation/configuration/teardown never stalls WPF.
                    if (snap != null && !_disposed)
                    {
                        _engine.SyncScreens(snap, settingsSnap);
                    }

                    if (snap != null && snap.Valkyrie.IsHealthy && !myth && !_valkProbedThisSession)
                    {
                        IPanelConfigurableDriver valkPanel = _engine.GetDriver(ScreenKeys.Valkyrie).AsCapability<IPanelConfigurableDriver>();
                        if (valkPanel != null && valkPanel.IsAutoMode)
                        {
                            try
                            {
                                if (valkPanel.TryProbePanel())
                                {
                                    detectedValkPanel = valkPanel.CurrentPanelKey;
                                    _valkProbedThisSession = true;
                                }
                                else if (!string.IsNullOrEmpty(valkPanel.DetectedSerial))
                                {
                                    _valkProbedThisSession = true;
                                }
                            }
                            catch { }
                        }
                    }
                    else if (snap != null && !snap.Valkyrie.Present)
                    {
                        _valkProbedThisSession = false;
                    }
                }
                catch { }

                if (_disposed || Dispatcher.HasShutdownStarted)
                {
                    _refreshing = false;
                    return;
                }
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _refreshing = false;
                        if (_disposed) return;
                        _hasInitialScan = true;
                        _snapshot = snap;
                        _lastMythRunning = myth;
                        _lastTrccRunning = trcc;
                        if (!string.IsNullOrEmpty(detectedValkPanel) &&
                            !string.Equals(_settings.LastDetectedValkyriePanel, detectedValkPanel, StringComparison.OrdinalIgnoreCase))
                        {
                            _settings.LastDetectedValkyriePanel = detectedValkPanel;
                            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
                        }
                        if (snap != null) ApplyDeviceSnapshot(snap, myth, trcc);
                    }));
                }
                catch { _refreshing = false; }
            });
        }

        private void ApplyDeviceSnapshot(DeviceSnapshot snap, bool mythRunning, bool trccRunning)
        {
            if (_isFirstLaunchNoProfile)
            {
                _isFirstLaunchNoProfile = false;
                _engine.SetTargets(snap.Valkyrie.Present, snap.BoWei.Present, snap.Thermalright.Present);
            }

            var detected = snap.GetDetected();
            var nextList = new List<ScreenViewModel>(detected.Count);
            var nextMap = new Dictionary<string, ScreenViewModel>(StringComparer.OrdinalIgnoreCase);
            var sigBuilder = new StringBuilder(256);
            sigBuilder.Append(_hasInitialScan ? '1' : '0')
                      .Append(mythRunning ? '1' : '0')
                      .Append(trccRunning ? '1' : '0')
                      .Append('|');

            var activePanelDrivers = new HashSet<IDynamicPanelDriver>();
            for (int i = 0; i < detected.Count; i++)
            {
                DeviceInfo dev = detected[i];
                ILcdDriver driver = _engine.GetDriver(dev.ScreenKey);

                // Subscribe uniformly to dynamic panel dimension changes across all drivers
                // (Valkyrie, BoWei, Thermalright Trofeo, BeadaPanel, Hongtai, TuringRevC).
                var dynPanel = driver as IDynamicPanelDriver;
                if (dynPanel != null)
                {
                    activePanelDrivers.Add(dynPanel);
                    if (_panelDriverSubs.Add(dynPanel))
                        dynPanel.PanelChanged += OnHardwarePanelChanged;
                }

                ScreenViewModel vm;
                if (!_screenMap.TryGetValue(dev.ScreenKey, out vm))
                    vm = new ScreenViewModel { ScreenKey = dev.ScreenKey };

                int cw, ch;
                _engine.CanvasSize(dev.ScreenKey, out cw, out ch);

                vm.ShortName = ScreenViewModel.DeriveShortName(dev, driver);
                vm.HardwareId = dev.HardwareId ?? "";
                vm.CanvasWidth = cw;
                vm.CanvasHeight = ch;
                vm.IsPoweredOn = _engine.GetTarget(dev.ScreenKey);
                vm.Rotation = _engine.EffectiveRotation(dev.ScreenKey);
                vm.RoundMask = _engine.GetSceneSnapshot(dev.ScreenKey).RoundMask;
                vm.SupportsBrightness = ScreenViewModel.ComputeSupportsBrightness(dev.ScreenKey, driver);
                vm.Brightness = driver != null ? driver.Brightness : _settings.GetBrightness(dev.ScreenKey);
                vm.NeedsWinUsbBind = dev.NeedsWinUsbBind;
                vm.IsLegacy = !dev.IsDynamic;
                vm.IsValkyrie = string.Equals(dev.ScreenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase);

                vm.VendorConflictText = "";
                if ((vm.IsValkyrie || string.Equals(dev.ScreenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) && mythRunning)
                    vm.VendorConflictText = "Myth.Cool";
                else if (string.Equals(dev.ScreenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase) && trccRunning)
                    vm.VendorConflictText = "TRCC";

                sigBuilder.Append(vm.ScreenKey).Append(':')
                          .Append(vm.ShortName).Append(':')
                          .Append(vm.CanvasWidth).Append('x').Append(vm.CanvasHeight).Append(':')
                          .Append(vm.IsPoweredOn ? '1' : '0')
                          .Append(vm.Rotation).Append(':')
                          .Append(vm.RoundMask ? '1' : '0')
                          .Append(vm.SupportsBrightness ? '1' : '0')
                          .Append(vm.Brightness).Append(':')
                          .Append(vm.NeedsWinUsbBind ? '1' : '0')
                          .Append(vm.VendorConflictText).Append(';');

                nextList.Add(vm);
                nextMap[dev.ScreenKey] = vm;
            }

            // Prune subscriptions for unplugged/disposed drivers so hot-plug cycles never leak references.
            if (_panelDriverSubs.Count > activePanelDrivers.Count)
            {
                var stale = new List<IDynamicPanelDriver>();
                foreach (IDynamicPanelDriver sub in _panelDriverSubs)
                {
                    if (!activePanelDrivers.Contains(sub)) stale.Add(sub);
                }
                for (int i = 0; i < stale.Count; i++)
                {
                    try { stale[i].PanelChanged -= OnHardwarePanelChanged; } catch { }
                    _panelDriverSubs.Remove(stale[i]);
                }
            }

            _screens.Clear();
            _screens.AddRange(nextList);
            _screenMap.Clear();
            foreach (KeyValuePair<string, ScreenViewModel> kv in nextMap)
                _screenMap[kv.Key] = kv.Value;

            // If currently editing a screen that was unplugged, return cleanly to overview
            if (!string.IsNullOrEmpty(_editingScreenKey) && !_screenMap.ContainsKey(_editingScreenKey))
            {
                ExitEditMode();
            }

            string nextSig = sigBuilder.ToString();
            if (!string.Equals(nextSig, _lastSnapshotUiSig, StringComparison.Ordinal))
            {
                _lastSnapshotUiSig = nextSig;
                _overviewStage.SetScreens(_screens, _hasInitialScan, mythRunning || trccRunning);
                if (!string.IsNullOrEmpty(_editingScreenKey))
                {
                    _focusStage.Refresh();
                }
            }

            SyncEnginePreviewTargets();
            UpdatePreviewVisibility();
        }

        private void SyncEnginePreviewTargets()
        {
            if (!string.IsNullOrEmpty(_editingScreenKey))
            {
                _engine.SetVisiblePreviewKeys(new[] { _editingScreenKey }, isFocusedMode: true);
            }
            else
            {
                List<string> keys = _overviewStage != null ? _overviewStage.GetVisibleScreenKeys() : null;
                if (keys == null || keys.Count == 0)
                {
                    keys = new List<string>(_screens.Count);
                    for (int i = 0; i < _screens.Count; i++) keys.Add(_screens[i].ScreenKey);
                }
                _engine.SetVisiblePreviewKeys(keys, isFocusedMode: false);
            }
        }

        private void OnHardwarePanelChanged()
        {
            if (_disposed || Dispatcher.HasShutdownStarted) return;
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_disposed) return;
                    IPanelConfigurableDriver valkPanel = _engine.GetDriver(ScreenKeys.Valkyrie).AsCapability<IPanelConfigurableDriver>();
                    if (valkPanel != null && valkPanel.IsAutoMode && !string.IsNullOrEmpty(valkPanel.CurrentPanelKey))
                    {
                        if (!string.Equals(_settings.LastDetectedValkyriePanel, valkPanel.CurrentPanelKey, StringComparison.OrdinalIgnoreCase))
                        {
                            _settings.LastDetectedValkyriePanel = valkPanel.CurrentPanelKey;
                            ScheduleAutoSave(profileDirty: false, settingsDirty: true);
                        }
                    }
                    _lastSnapshotUiSig = "";
                    _engine.InvalidateAllScreens();
                    if (_snapshot != null) ApplyDeviceSnapshot(_snapshot, _lastMythRunning, _lastTrccRunning);
                }));
            }
            catch { }
        }

        private void OnEnginePreviewFrameReady(string screenKey)
        {
            if (_disposed || !_previewActive) return;
            SchedulePreviewPump();
        }

        private void SchedulePreviewPump()
        {
            if (_disposed || !_previewActive || Dispatcher.HasShutdownStarted) return;
            if (Interlocked.CompareExchange(ref _previewDispatchPending, 1, 0) != 0) return;
            try
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(PumpPreviewFrames));
            }
            catch
            {
                Volatile.Write(ref _previewDispatchPending, 0);
            }
        }

        private void PumpPreviewFrames()
        {
            Volatile.Write(ref _previewDispatchPending, 0);
            if (_disposed || !_previewActive || _windowOccluded || !IsVisible || WindowState == WindowState.Minimized)
                return;
            if (!string.IsNullOrEmpty(_editingScreenKey))
                _focusStage.UpdatePreviewFrame(_engine);
            else
                _overviewStage.UpdatePreviewFrames(_engine);
        }

        private void SetPreviewRendering(bool active)
        {
            bool wasActive = _previewActive;
            _previewActive = active;
            _engine.SetPreviewEnabled(active);
            if (active && !wasActive)
                SchedulePreviewPump();
        }

        private void OnWindowVisibilityOrFocusChanged(bool becameActive)
        {
            UpdatePreviewVisibility();
            if (becameActive && (_uiClock.ElapsedMilliseconds - _lastStatusRefreshMs >= 2000))
                RefreshStatus();
        }

        private void UpdatePreviewVisibility()
        {
            if (!IsVisible || WindowState == WindowState.Minimized)
            {
                _windowOccluded = true;
                SetPreviewRendering(false);
                return;
            }
            bool hasScreens = _screens.Count > 0;
            if (IsActive)
            {
                _windowOccluded = false;
                SetPreviewRendering(hasScreens);
                return;
            }
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            _windowOccluded = hwnd != IntPtr.Zero && IsWindowCompletelyOccluded(hwnd);
            SetPreviewRendering(!_windowOccluded && hasScreens);
        }

        private void OnStatusTimerTick(object sender, EventArgs e)
        {
            UpdatePreviewVisibility();
            // Decouple preview pausing from hardware hot-plug / tray state sync:
            // when minimized/occluded, keep a slow fallback device sync (10s) alongside instant WM_DEVICECHANGE.
            bool backgroundMode = !IsVisible || WindowState == WindowState.Minimized || _windowOccluded;
            long minIntervalMs = backgroundMode ? 10000 : 3000;
            if (_uiClock.ElapsedMilliseconds - _lastStatusRefreshMs < minIntervalMs) return;
            RefreshStatus();
        }

        // ---- System Tray ------------------------------------------------------------

        private void SetupTray()
        {
            try
            {
                string exePath = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exePath))
                {
                    using (Process proc = Process.GetCurrentProcess())
                        exePath = proc.MainModule != null ? proc.MainModule.FileName : null;
                }
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                    _trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
            }
            catch { _trayIcon = null; }

            _tray = new System.Windows.Forms.NotifyIcon { Text = "LcdFusion", Visible = false };
            if (_trayIcon != null) _tray.Icon = _trayIcon;
            _tray.DoubleClick += delegate { RestoreFromTray(); };
            _tray.MouseUp += OnTrayMouseUp;
            StateChanged += OnWindowStateChanged;
        }

        private void OnTrayMouseUp(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (_disposed || e.Button != System.Windows.Forms.MouseButtons.Right) return;
            if (Dispatcher.CheckAccess()) ShowTrayMenu();
            else Dispatcher.BeginInvoke(new Action(delegate { if (!_disposed) ShowTrayMenu(); }));
        }

        private void ShowTrayMenu()
        {
            CloseTrayMenu();
            var items = new List<TrayScreenItem>(_screens.Count);
            for (int i = 0; i < _screens.Count; i++)
            {
                items.Add(new TrayScreenItem
                {
                    ScreenKey = _screens[i].ScreenKey,
                    ShortName = _screens[i].ShortName,
                    IsPoweredOn = _screens[i].IsPoweredOn
                });
            }

            var menu = new TrayMenuWindow(
                items,
                ToggleScreenPowerInternal,
                RestoreFromTray,
                Close);
            menu.Closed += delegate { if (_trayMenu == menu) _trayMenu = null; };
            _trayMenu = menu;
            menu.Show();
        }

        private void CloseTrayMenu()
        {
            if (_trayMenu == null) return;
            TrayMenuWindow menu = _trayMenu;
            _trayMenu = null;
            menu.SafeClose();
        }

        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            UpdateWindowChromeState();
            if (WindowState != WindowState.Minimized || _tray == null)
            {
                UpdatePreviewVisibility();
                return;
            }
            _windowOccluded = true;
            SetPreviewRendering(false);
            Hide();
            _tray.Visible = true;
            if (!_trayHinted)
            {
                _trayHinted = true;
                try { _tray.ShowBalloonTip(2500, "LcdFusion", Loc.T("tray.hint"), System.Windows.Forms.ToolTipIcon.Info); }
                catch { }
            }
        }

        private void RestoreFromTray()
        {
            if (_disposed) return;
            CloseTrayMenu();
            if (_tray != null) _tray.Visible = false;
            Show();
            WindowState = WindowState.Normal;
            Activate();
            if (!_statusTimer.IsEnabled) _statusTimer.Start();
            UpdatePreviewVisibility();
            RefreshStatus();
        }

        private void UpdateWindowChromeState()
        {
            if (_windowShell != null)
            {
                if (WindowState == WindowState.Maximized)
                {
                    Thickness pad = SystemParameters.WindowResizeBorderThickness;
                    _windowShell.Padding = new Thickness(pad.Left + 2, pad.Top + 2, pad.Right + 2, pad.Bottom + 2);
                }
                else
                {
                    _windowShell.Padding = new Thickness(0);
                }
            }
            if (_maxRestoreBtn != null)
                _maxRestoreBtn.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        }

        // ---- About & Open Source Licenses Dialog ------------------------------------

        private void ShowAboutDialog()
        {
            var dlg = new Window
            {
                Title = Loc.T("about.title"),
                Width = 720,
                Height = 560,
                MinWidth = 560,
                MinHeight = 420,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                FontFamily = new FontFamily("Segoe UI"),
                Icon = Icon ?? BuildWindowIcon()
            };
            if (Application.Current == null || Application.Current.Resources.MergedDictionaries.Count == 0)
                dlg.Resources.MergedDictionaries.Add(Theme.Shared);
            dlg.SetResourceReference(BackgroundProperty, "Bg");
            dlg.SetResourceReference(ForegroundProperty, "Text");
            Theme.ApplyDarkTitleBar(dlg);

            var root = new Grid { Margin = new Thickness(20) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new StackPanel();
            head.Children.Add(new TextBlock { Text = "LcdFusion", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = UiIcons.FreezeBrush("#ECF0F8") });
            head.Children.Add(new TextBlock { Text = Loc.T("about.subtitle"), FontSize = 12, Foreground = UiIcons.FreezeBrush("#94A3B8"), Margin = new Thickness(0, 4, 0, 0) });
            root.Children.Add(head);

            string notices =
                Loc.T("about.version") + ": " + AppVersionText() + Environment.NewLine +
                Loc.T("about.license") + ": MIT" + Environment.NewLine +
                Loc.T("about.opensource") + Environment.NewLine +
                Loc.T("about.vendorDisclaimer") + Environment.NewLine + Environment.NewLine +
                ReadLegalFile("THIRD_PARTY_NOTICES.md", Path.Combine("LcdFusion", "THIRD_PARTY_NOTICES.md")) + Environment.NewLine + Environment.NewLine +
                ReadLegalFile("LICENSE.txt", "LICENSE");

            var box = new TextBox
            {
                Text = notices,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 14, 0, 14),
                Padding = new Thickness(12),
                FontSize = 12
            };
            Grid.SetRow(box, 1);
            root.Children.Add(box);

            var close = new Button
            {
                Content = Loc.T("dlg.close"),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            close.SetResourceReference(StyleProperty, "BtnPrimary");
            close.Click += delegate { dlg.Close(); };
            Grid.SetRow(close, 2);
            root.Children.Add(close);

            dlg.Content = root;
            dlg.ShowDialog();
        }

        private static string AppVersionText()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            object[] attrs = asm.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
            if (attrs.Length > 0)
            {
                string info = ((AssemblyInformationalVersionAttribute)attrs[0]).InformationalVersion;
                if (!string.IsNullOrEmpty(info)) return info;
            }
            Version v = asm.GetName().Version;
            return v == null ? "2.0.0" : v.Major + "." + v.Minor + "." + v.Build;
        }

        private static string ReadLegalFile(params string[] relativePaths)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < relativePaths.Length; i++)
            {
                string p = Path.Combine(baseDir, relativePaths[i]);
                try { if (File.Exists(p)) return File.ReadAllText(p); } catch { }
            }
            string cwd = Directory.GetCurrentDirectory();
            for (int i = 0; i < relativePaths.Length; i++)
            {
                string p = Path.Combine(cwd, relativePaths[i]);
                try { if (File.Exists(p)) return File.ReadAllText(p); } catch { }
            }
            return Loc.T("legal.fileMissing");
        }

        private static ImageSource BuildWindowIcon()
        {
            const int s = 64;
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawRoundedRectangle(UiIcons.FreezeBrush("#5E8BFF"), null, new Rect(0, 0, s, s), s * 0.22, s * 0.22);
                var screen = new Rect(s * 0.17, s * 0.19, s * 0.66, s * 0.62);
                dc.DrawRoundedRectangle(UiIcons.FreezeBrush("#0B0D12"), null, screen, s * 0.10, s * 0.10);
                double bx = screen.X + screen.Width * 0.16, bw = screen.Width * 0.68;
                double bh = screen.Height * 0.15, gap = screen.Height * 0.20;
                double by = screen.Y + screen.Height * 0.26;
                dc.DrawRoundedRectangle(UiIcons.FreezeBrush("#34D399"), null, new Rect(bx, by, bw, bh), bh / 2, bh / 2);
                dc.DrawRoundedRectangle(UiIcons.FreezeBrush("#FBBF24"), null, new Rect(bx, by + bh + gap, bw * 0.62, bh), bh / 2, bh / 2);
            }
            var rtb = new RenderTargetBitmap(s, s, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        // ---- Win32 Power Notifications & Occlusion Detection ------------------------

        private static readonly Guid GuidConsoleDisplayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        private const int WM_POWERBROADCAST = 0x0218;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVNODES_CHANGED = 0x0007;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
        private const int PBT_APMSUSPEND = 0x0004;
        private const int PBT_APMRESUMESUSPEND = 0x0007;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;
        private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;

        private const uint GW_HWNDPREV = 3;
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TRANSPARENT = 0x00000020L;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;
        private const long WS_EX_LAYERED = 0x00080000L;
        private const int DWMWA_CLOAKED = 14;

        [StructLayout(LayoutKind.Sequential)]
        private struct WinRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, uint flags);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out WinRect lpRect);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                _hwndSource = HwndSource.FromHwnd(hwnd);
                if (_hwndSource != null) _hwndSource.AddHook(WndProcHook);
                Guid guid = GuidConsoleDisplayState;
                _displayPowerNotifyHandle = RegisterPowerSettingNotification(hwnd, ref guid, DEVICE_NOTIFY_WINDOW_HANDLE);
            }
            catch { }
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (Program.ShowMainWindowMessage != 0 && msg == Program.ShowMainWindowMessage)
            {
                RestoreFromTray();
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == WM_DEVICECHANGE)
            {
                int wp = unchecked((int)wParam.ToInt64());
                if (wp == DBT_DEVNODES_CHANGED || wp == DBT_DEVICEARRIVAL || wp == DBT_DEVICEREMOVECOMPLETE)
                {
                    if (!_disposed)
                    {
                        _deviceChangeDebounce.Stop();
                        _deviceChangeDebounce.Start();
                    }
                }
                return IntPtr.Zero;
            }

            if (msg == WM_POWERBROADCAST)
            {
                int wp = unchecked((int)wParam.ToInt64());
                if (wp == PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
                {
                    try
                    {
                        byte[] guidBytes = new byte[16];
                        Marshal.Copy(lParam, guidBytes, 0, 16);
                        if (new Guid(guidBytes) == GuidConsoleDisplayState)
                        {
                            int dataLen = Marshal.ReadInt32(lParam, 16);
                            int displayState = dataLen >= 4 ? Marshal.ReadInt32(lParam, 20) : Marshal.ReadByte(lParam, 20);
                            AppLogger.Info("Power", "GUID_CONSOLE_DISPLAY_STATE=" + displayState);
                            _engine.SetDisplayOff(displayState == 0);
                        }
                    }
                    catch { }
                }
                else if (wp == PBT_APMSUSPEND)
                {
                    AppLogger.Info("Power", "PBT_APMSUSPEND");
                    _engine.SetDisplayOff(true);
                }
                else if (wp == PBT_APMRESUMESUSPEND)
                {
                    AppLogger.Info("Power", "PBT_APMRESUMESUSPEND");
                    _engine.SetDisplayOff(false);
                    if (!_disposed)
                    {
                        _deviceChangeDebounce.Stop();
                        _deviceChangeDebounce.Start();
                    }
                }
            }
            return IntPtr.Zero;
        }

        private static bool IsWindowCloaked(IntPtr hwnd)
        {
            int cloaked = 0;
            try { return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0; }
            catch { return false; }
        }

        private static bool IsWindowCompletelyOccluded(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsWindowCloaked(hwnd))
                return true;

            WinRect selfRect;
            if (!GetWindowRect(hwnd, out selfRect) || selfRect.Right <= selfRect.Left || selfRect.Bottom <= selfRect.Top)
                return true;

            IntPtr cur = GetWindow(hwnd, GW_HWNDPREV);
            int guard = 0;
            while (cur != IntPtr.Zero && guard++ < 256)
            {
                if (IsWindowVisible(cur) && !IsIconic(cur) && !IsWindowCloaked(cur))
                {
                    long exStyle = GetWindowLongPtr64(cur, GWL_EXSTYLE).ToInt64();
                    if ((exStyle & (WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW)) == 0)
                    {
                        WinRect other;
                        if (GetWindowRect(cur, out other) &&
                            other.Left <= selfRect.Left && other.Top <= selfRect.Top &&
                            other.Right >= selfRect.Right && other.Bottom >= selfRect.Bottom)
                        {
                            return true;
                        }
                    }
                }
                cur = GetWindow(cur, GW_HWNDPREV);
            }
            return false;
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            AppLogger.Info("Session", "SessionSwitch reason=" + e.Reason + " " + AppLogger.DescribeSessionContext());
        }

        protected override void OnClosed(EventArgs e)
        {
            _previewActive = false;
            _engine.PreviewFrameReady -= OnEnginePreviewFrameReady;

            if (_editDrawer != null)
            {
                _editDrawer.FlushPendingWpeProps();
                _editDrawer.CancelPendingThumbDecodes();
            }
            _autoSaveTimer.Stop();
            _brightnessTimer.Stop();
            _deviceChangeDebounce.Stop();
            _statusTimer.Stop();

            // Drain latest queued power toggles & brightness writes before capturing final profile state.
            DrainPendingPowerTogglesSync();
            DrainPendingBrightnessSync();

            _disposed = true;
            try { _lifecycleCts.Cancel(); } catch { }

            // Serialize startup initialization with shutdown so _engine.Apply/Start never race _engine.Shutdown().
            Task initTask = _startupInitTask;
            if (initTask != null && !initTask.IsCompleted)
            {
                try { initTask.Wait(1500); } catch { }
            }

            FlushAutoSaveSync();

            if (_displayPowerNotifyHandle != IntPtr.Zero)
            {
                try { UnregisterPowerSettingNotification(_displayPowerNotifyHandle); } catch { }
                _displayPowerNotifyHandle = IntPtr.Zero;
            }
            if (_hwndSource != null)
            {
                try { _hwndSource.RemoveHook(WndProcHook); } catch { }
                _hwndSource = null;
            }
            CloseTrayMenu();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            if (_trayIcon != null) { _trayIcon.Dispose(); _trayIcon = null; }

            foreach (IDynamicPanelDriver sub in _panelDriverSubs)
            {
                try { sub.PanelChanged -= OnHardwarePanelChanged; } catch { }
            }
            _panelDriverSubs.Clear();
            Loc.Changed -= OnLanguageChanged;
            try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }

            AppLogger.Info("Shutdown", "MainWindow OnClosed");
            _engine.Shutdown();
            SensorService.Close();
            UsbDevice.Exit();
            base.OnClosed(e);
        }
    }
}
