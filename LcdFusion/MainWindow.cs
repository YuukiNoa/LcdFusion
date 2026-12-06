using Microsoft.Win32;
using LibUsbDotNet;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using LcdFusion.Drivers;
using LcdFusion.UI;

namespace LcdFusion
{
    internal sealed class MainWindow : Window
    {
        private readonly ContentEngine _engine;
        private readonly AppSettings _settings;
        private readonly List<ScreenViewModel> _screens = new List<ScreenViewModel>();
        private readonly Dictionary<string, ScreenViewModel> _screenMap =
            new Dictionary<string, ScreenViewModel>(StringComparer.OrdinalIgnoreCase);

        private Border _windowShell;
        private Button _settingsBtn;
        private Button _maxRestoreBtn;
        private OverviewStageView _overviewStage;
        private FocusStageView _focusStage;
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
        private bool _isFirstLaunchNoProfile;
        private DeviceSnapshot _snapshot;
        private bool _lastMythRunning;
        private bool _lastTrccRunning;

        private List<GpuAdapterInfo> _availableGpus = new List<GpuAdapterInfo>();
        private ScreenOffBehavior _screenOffBehavior = ScreenOffBehavior.RunNormally;
        private int _wallpaperMaxFps;
        private int _wallpaperRenderScale = 100;
        private bool _autoStart;
        private volatile bool _valkProbedThisSession;
        private volatile bool _refreshing;

        private bool _renderingHooked;
        private bool _windowOccluded;
        private long _lastStatusRefreshMs = -10000;
        private readonly Stopwatch _uiClock = Stopwatch.StartNew();
        private readonly DispatcherTimer _statusTimer;
        private readonly DispatcherTimer _autoSaveTimer;

        private HwndSource _hwndSource;
        private IntPtr _displayPowerNotifyHandle;
        private System.Windows.Forms.NotifyIcon _tray;
        private System.Drawing.Icon _trayIcon;
        private TrayMenuWindow _trayMenu;
        private bool _trayHinted;

        public MainWindow()
        {
            Resources.MergedDictionaries.Add(Theme.Build());

            _settings = ProfileService.LoadSettings();
            if (!string.IsNullOrEmpty(_settings.Lang) && Array.IndexOf(Loc.Codes, _settings.Lang) >= 0)
                Loc.Lang = _settings.Lang;
            if (_settings.RecentLocalFiles == null) _settings.RecentLocalFiles = new List<string>();
            if (_settings.ScreenSettings == null) _settings.ScreenSettings = new List<ScreenSettingEntry>();

            _settings.ValkyriePanel = string.IsNullOrWhiteSpace(_settings.ValkyriePanel) ? "auto" : _settings.ValkyriePanel;
            _settings.BoWeiBrightness = _settings.BoWeiBrightness >= 0 && _settings.BoWeiBrightness <= 100
                ? _settings.BoWeiBrightness
                : BoWeiDirectService.DefaultBrightness;
            _settings.WallpaperGpu = GpuCatalog.NormalizeKey(_settings.WallpaperGpu);
            _screenOffBehavior = ContentEngine.ParseScreenOffBehavior(_settings.ScreenOffBehavior);
            _wallpaperMaxFps = ContentEngine.NormalizeWallpaperMaxFps(_settings.WallpaperMaxFps);
            _wallpaperRenderScale = ContentEngine.NormalizeWallpaperRenderScale(_settings.WallpaperRenderScale);
            _availableGpus = GpuCatalog.EnumerateGpus();
            _autoStart = AutoStartService.IsEnabled();

            ValkyrieDirectService.ConfigurePanel(_settings.ValkyriePanel, _settings.LastDetectedValkyriePanel ?? "");
            BoWeiDirectService.SetBrightness(_settings.BoWeiBrightness);
            if (ValkyrieDirectService.IsAutoMode && !VendorService.IsMythCoolRunning())
            {
                try
                {
                    if (ValkyrieDirectService.TryProbePanel())
                    {
                        _settings.LastDetectedValkyriePanel = ValkyrieDirectService.CurrentPanelKey;
                        _valkProbedThisSession = true;
                    }
                    else if (!string.IsNullOrEmpty(ValkyrieDirectService.DetectedSerial))
                    {
                        _valkProbedThisSession = true;
                    }
                }
                catch { }
            }

            _engine = new ContentEngine(_settings.ValkyrieRotation, _settings.BoWeiRotation, _settings.ThermalrightRotation);
            _engine.ConfigureWallpaper(_settings.WallpaperRendererPath ?? "", _settings.WallpaperAssetsDir ?? "");
            _engine.SetWallpaperGpu(_settings.WallpaperGpu, _availableGpus);
            _engine.SetScreenOffBehavior(_screenOffBehavior);
            _engine.SetWallpaperPerformance(_wallpaperMaxFps, _wallpaperRenderScale);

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

            // Restore last session (falling back cleanly to legacy named profile if present)
            ProfileData startupProfile = ProfileService.LoadLast();
            if (startupProfile == null && !string.IsNullOrEmpty(_settings.LastProfile))
                startupProfile = ProfileService.Load(_settings.LastProfile);

            bool autoStream = startupProfile == null || startupProfile.Streaming;
            if (startupProfile != null)
            {
                _engine.Apply(startupProfile);
                _engine.SetTargets(startupProfile.TargetValk, startupProfile.TargetBoWei, startupProfile.TargetThermal);
            }
            else
            {
                _isFirstLaunchNoProfile = true;
                _engine.SetTargets(true, BoWeiDirectService.IsDevicePresent(), false);
                _engine.Edit(ScreenId.Valkyrie, s => s.RoundMask = _settings.GetRoundMask(ScreenKeys.Valkyrie));
                _engine.Edit(ScreenId.BoWei, s => s.RoundMask = _settings.GetRoundMask(ScreenKeys.BoWei));
                _engine.Edit(ScreenId.Thermalright, s => s.RoundMask = _settings.GetRoundMask(ScreenKeys.Thermalright));
            }

            Content = BuildWindowUi();

            if (autoStream) _engine.StartStreaming();
            else _engine.Start();

            _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _autoSaveTimer.Tick += delegate
            {
                _autoSaveTimer.Stop();
                FlushAutoSave();
            };

            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _statusTimer.Tick += OnStatusTimerTick;
            _statusTimer.Start();

            ValkyrieDirectService.PanelChanged += OnHardwarePanelChanged;
            BoWeiDirectService.PanelChanged += OnHardwarePanelChanged;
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
            RefreshStatus();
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
            _focusStage.TransformChanged += delegate { ScheduleAutoSave(); };
            stageHost.Children.Add(_focusStage);

            body.Children.Add(stageHost);

            // Right Slide-in Drawer Host (320px)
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
                Visibility = Visibility.Collapsed,
                BorderThickness = new Thickness(1, 0, 0, 0),
                RenderTransform = _drawerTranslate,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 32,
                    ShadowDepth = 0,
                    Opacity = 0.45
                }
            };
            _rightDrawerHost.SetResourceReference(Border.BackgroundProperty, "DrawerBg");
            _rightDrawerHost.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");
            Grid.SetColumn(_rightDrawerHost, 1);
            body.Children.Add(_rightDrawerHost);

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
            _rightDrawerHost.BeginAnimation(OpacityProperty, null);
            _drawerTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            _rightDrawerHost.Opacity = 1.0;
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
                if (seq != _transitionSeq || !string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                    return;

                _overviewStage.Visibility = Visibility.Collapsed;
                ResetOverviewTransformAndOpacity();

                _focusStage.Bind(vm, _engine);
                _editDrawer.Bind(vm, _engine, _settings.RecentLocalFiles, autoSelectTab: true);
                _rightDrawerHost.Child = _editDrawer;

                ResetFocusTransformAndOpacity();
                _focusStage.Opacity = 0.0;
                _focusScale.ScaleX = 0.92;
                _focusScale.ScaleY = 0.92;
                _focusStage.Visibility = Visibility.Visible;

                ResetDrawerTransformAndOpacity();
                _rightDrawerHost.Opacity = 0.0;
                _drawerTranslate.X = 28.0;
                _rightDrawerHost.Visibility = Visibility.Visible;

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
                _rightDrawerHost.BeginAnimation(OpacityProperty, drawerFade);
                _drawerTranslate.BeginAnimation(TranslateTransform.XProperty, drawerSlide);

                SyncEnginePreviewTargets();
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
                _editDrawer.FlushPendingWpeProps();
                _editDrawer.CancelPendingThumbDecodes();
            }
            _editingScreenKey = "";
            _transitioning = false;
            int seq = ++_transitionSeq;

            ResetFocusTransformAndOpacity();
            _focusStage.Visibility = Visibility.Collapsed;
            ResetDrawerTransformAndOpacity();
            _rightDrawerHost.Visibility = Visibility.Collapsed;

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
            win.Resources.MergedDictionaries.Add(Theme.Build());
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
            bool nextOn = !_engine.GetTarget(screenKey);
            _engine.SetTarget(screenKey, nextOn);

            ScreenViewModel vm;
            if (_screenMap.TryGetValue(screenKey, out vm))
                vm.IsPoweredOn = nextOn;

            if (string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                _focusStage.Refresh();
            else
                _overviewStage.RefreshAllCards();

            SyncEnginePreviewTargets();
            ScheduleAutoSave();
            return nextOn;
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

            if (string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                _focusStage.Refresh();
            else
                _overviewStage.RefreshAllCards();

            ScheduleAutoSave();
        }

        private void OnToggleRoundMask(string screenKey)
        {
            bool nextMask = !_engine.Scene(screenKey).RoundMask;
            _engine.Edit(screenKey, s => s.RoundMask = nextMask);
            _settings.SetRoundMask(screenKey, nextMask);

            ScreenViewModel vm;
            if (_screenMap.TryGetValue(screenKey, out vm))
                vm.RoundMask = nextMask;

            if (string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                _focusStage.Refresh();
            _overviewStage.RefreshAllCards();
            ScheduleAutoSave();
        }

        private void OnDrawerSceneChanged(string screenKey)
        {
            if (string.Equals(_editingScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                _focusStage.Refresh();
            ScheduleAutoSave();
        }

        private void OnBrightnessChanged(string screenKey, int percent)
        {
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase))
            {
                BoWeiDirectService.SetBrightness(percent);
            }
            else
            {
                ILcdDriver driver = _engine.GetDriver(screenKey);
                if (driver != null)
                {
                    try { driver.SetBrightness(percent); } catch { }
                }
            }
            _settings.SetBrightness(screenKey, percent);
            ScheduleAutoSave();
        }

        private void OnRecentFileAdded(string path)
        {
            _settings.AddRecentLocalFile(path);
            ScheduleAutoSave();
        }

        private void OnBindWinUsb(string screenKey)
        {
            ScreenViewModel vm;
            if (!_screenMap.TryGetValue(screenKey, out vm) || string.IsNullOrEmpty(vm.HardwareId)) return;
            string msg;
            bool ok = Drivers.Common.WinUsbBinder.TryBindWinUsb(vm.HardwareId, out msg);
            MessageBox.Show(msg, "LcdFusion", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            RefreshStatus();
        }

        private void OnReleaseVendorSoftware()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                VendorService.StopConflictingSoftware();
                Dispatcher.BeginInvoke(new Action(RefreshStatus));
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
                PawnIoInstalled = PawnIoInstallerService.IsInstalled(),
                PawnIoVersion = PawnIoInstallerService.GetInstalledVersionString(),
                PawnIoInstalling = PawnIoInstallerService.IsInstalling
            };
        }

        private bool _pawnIoCheckedOnStartup;

        private async void OnMainWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (_pawnIoCheckedOnStartup) return;
            _pawnIoCheckedOnStartup = true;
            if (_settings.PawnIoPromptDismissed) return;
            if (PawnIoInstallerService.IsInstalled()) return;

            await System.Threading.Tasks.Task.Delay(600);
            if (Dispatcher.HasShutdownStarted || !IsVisible || WindowState == WindowState.Minimized) return;
            if (PawnIoInstallerService.IsInstalled()) return;

            MessageBoxResult res = MessageBox.Show(
                this,
                Loc.T("pawnio.prompt"),
                "LCD Fusion",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (res == MessageBoxResult.Yes)
            {
                await RunPawnIoInstallAsync();
            }
            else
            {
                _settings.PawnIoPromptDismissed = true;
                ScheduleAutoSave();
            }
        }

        private async void OnInstallPawnIoRequested()
        {
            await RunPawnIoInstallAsync();
        }

        private async System.Threading.Tasks.Task RunPawnIoInstallAsync()
        {
            if (PawnIoInstallerService.IsInstalling) return;

            var task = PawnIoInstallerService.DownloadAndInstallAsync();
            if (_settingsWindow != null) _settingsDrawer.Bind(BuildSettingsSnapshot());

            PawnIoInstallResult result = await task;
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

            if (_settingsWindow != null) _settingsDrawer.Bind(BuildSettingsSnapshot());

            Window owner = (_settingsWindow != null && _settingsWindow.IsVisible) ? _settingsWindow : this;
            if (result.Success)
            {
                _settings.PawnIoPromptDismissed = false;
                ScheduleAutoSave();
                string msg = result.RebootRequired ? Loc.T("pawnio.reboot") : Loc.T("pawnio.ok");
                MessageBox.Show(owner, msg, "LCD Fusion", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                string msg = Loc.T("pawnio.fail", result.ErrorMessage);
                MessageBox.Show(owner, msg, "LCD Fusion", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnAutoStartToggled(bool enable)
        {
            bool ok = enable ? AutoStartService.Enable() : AutoStartService.Disable();
            _autoStart = ok ? enable : AutoStartService.IsEnabled();
            if (_settingsWindow != null) _settingsDrawer.Bind(BuildSettingsSnapshot());
        }

        private void OnLanguageSelected(string code)
        {
            _settings.Lang = code;
            Loc.Set(code);
            ScheduleAutoSave();
        }

        private void OnLanguageChanged()
        {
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
            _engine.SetScreenOffBehavior(mode);
            ScheduleAutoSave();
        }

        private void OnGpuSelected(string gpuKey)
        {
            _settings.WallpaperGpu = GpuCatalog.NormalizeKey(gpuKey);
            _engine.SetWallpaperGpu(_settings.WallpaperGpu, _availableGpus);
            ScheduleAutoSave();
        }

        private void OnMaxFpsChanged(int fps)
        {
            _wallpaperMaxFps = ContentEngine.NormalizeWallpaperMaxFps(fps);
            _settings.WallpaperMaxFps = _wallpaperMaxFps;
            _engine.SetWallpaperPerformance(_wallpaperMaxFps, _wallpaperRenderScale);
            ScheduleAutoSave();
        }

        private void OnRenderScaleChanged(int scalePct)
        {
            _wallpaperRenderScale = ContentEngine.NormalizeWallpaperRenderScale(scalePct);
            _settings.WallpaperRenderScale = _wallpaperRenderScale;
            _engine.SetWallpaperPerformance(_wallpaperMaxFps, _wallpaperRenderScale);
            ScheduleAutoSave();
        }

        private void OnWallpaperPathsChanged(string rendererPath, string assetsDir)
        {
            _settings.WallpaperRendererPath = rendererPath ?? "";
            _settings.WallpaperAssetsDir = assetsDir ?? "";
            _engine.ConfigureWallpaper(_settings.WallpaperRendererPath, _settings.WallpaperAssetsDir);
            ScheduleAutoSave();
        }

        private void OnValkyriePanelChanged(string panelMode)
        {
            _settings.ValkyriePanel = string.IsNullOrWhiteSpace(panelMode) ? "auto" : panelMode;
            ValkyrieDirectService.ConfigurePanel(_settings.ValkyriePanel, _settings.LastDetectedValkyriePanel ?? "");
            _engine.InvalidateScreen(ScreenId.Valkyrie);
            ScheduleAutoSave();
        }

        private void ScheduleAutoSave()
        {
            _autoSaveTimer.Stop();
            _autoSaveTimer.Start();
        }

        private void FlushAutoSave()
        {
            try
            {
                bool tv = _engine.GetTarget(ScreenKeys.Valkyrie);
                bool tb = _engine.GetTarget(ScreenKeys.BoWei);
                bool tt = _engine.GetTarget(ScreenKeys.Thermalright);
                ProfileService.SaveLast(_engine.Capture(tv, tb, tt, ScreenId.Valkyrie));
            }
            catch { }

            try
            {
                _settings.Lang = Loc.Lang;
                ProfileService.SaveSettings(_settings);
            }
            catch { }
        }

        // ---- Background Device Discovery & Preview Sync -----------------------------

        private void RefreshStatus()
        {
            if (_refreshing) return;
            _refreshing = true;
            _lastStatusRefreshMs = _uiClock.ElapsedMilliseconds;

            ThreadPool.QueueUserWorkItem(delegate
            {
                DeviceSnapshot snap = null;
                bool myth = false, trcc = false;
                try
                {
                    snap = DeviceService.Read();
                    myth = VendorService.IsMythCoolRunning(true);
                    trcc = VendorService.IsTrccRunning(true);
                    if (snap != null && snap.Valkyrie.IsHealthy && !myth && !_valkProbedThisSession && ValkyrieDirectService.IsAutoMode)
                    {
                        ValkyrieDirectService.TryProbePanel();
                        _valkProbedThisSession = true;
                    }
                    else if (snap != null && !snap.Valkyrie.Present)
                    {
                        _valkProbedThisSession = false;
                    }
                }
                catch { }

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _refreshing = false;
                    _hasInitialScan = true;
                    _snapshot = snap;
                    _lastMythRunning = myth;
                    _lastTrccRunning = trcc;
                    if (snap != null) ApplyDeviceSnapshot(snap, myth, trcc);
                }));
            });
        }

        private void ApplyDeviceSnapshot(DeviceSnapshot snap, bool mythRunning, bool trccRunning)
        {
            if (_isFirstLaunchNoProfile)
            {
                _isFirstLaunchNoProfile = false;
                _engine.SetTargets(snap.Valkyrie.Present, snap.BoWei.Present, snap.Thermalright.Present);
            }

            _engine.SyncDynamicScreens(snap, _settings);

            var detected = snap.GetDetected();
            var nextList = new List<ScreenViewModel>(detected.Count);
            var nextMap = new Dictionary<string, ScreenViewModel>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < detected.Count; i++)
            {
                DeviceInfo dev = detected[i];
                ILcdDriver driver = _engine.GetDriver(dev.ScreenKey);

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
                vm.RoundMask = _engine.Scene(dev.ScreenKey).RoundMask;
                vm.SupportsBrightness = ScreenViewModel.ComputeSupportsBrightness(dev.ScreenKey, driver);
                vm.Brightness = string.Equals(dev.ScreenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)
                    ? BoWeiDirectService.Brightness
                    : (driver != null ? driver.Brightness : _settings.GetBrightness(dev.ScreenKey));
                vm.NeedsWinUsbBind = dev.NeedsWinUsbBind;
                vm.IsLegacy = !dev.IsDynamic;
                vm.IsValkyrie = string.Equals(dev.ScreenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase);

                vm.VendorConflictText = "";
                if (vm.IsValkyrie && mythRunning) vm.VendorConflictText = "Myth.Cool";
                else if (string.Equals(dev.ScreenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase) && trccRunning) vm.VendorConflictText = "TRCC";

                nextList.Add(vm);
                nextMap[dev.ScreenKey] = vm;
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

            _overviewStage.SetScreens(_screens, _hasInitialScan, mythRunning || trccRunning);
            if (!string.IsNullOrEmpty(_editingScreenKey))
            {
                _focusStage.Refresh();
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
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (ValkyrieDirectService.IsAutoMode)
                {
                    _settings.LastDetectedValkyriePanel = ValkyrieDirectService.CurrentPanelKey;
                    ScheduleAutoSave();
                }
                _engine.InvalidateScreen(ScreenId.Valkyrie);
                _engine.InvalidateScreen(ScreenId.BoWei);
                if (_snapshot != null) ApplyDeviceSnapshot(_snapshot, _lastMythRunning, _lastTrccRunning);
            }));
        }

        private void OnRenderingTick(object sender, EventArgs e)
        {
            if (_windowOccluded || !IsVisible || WindowState == WindowState.Minimized) return;
            if (!string.IsNullOrEmpty(_editingScreenKey))
                _focusStage.UpdatePreviewFrame(_engine);
            else
                _overviewStage.UpdatePreviewFrames(_engine);
        }

        private void SetRenderingHooked(bool hooked)
        {
            if (_renderingHooked == hooked) return;
            _renderingHooked = hooked;
            if (hooked) CompositionTarget.Rendering += OnRenderingTick;
            else CompositionTarget.Rendering -= OnRenderingTick;
        }

        private void SetPreviewRendering(bool active)
        {
            _engine.SetPreviewEnabled(active);
            SetRenderingHooked(active);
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
            if (!IsVisible || WindowState == WindowState.Minimized || _windowOccluded) return;
            if (_uiClock.ElapsedMilliseconds - _lastStatusRefreshMs < 3000) return;
            RefreshStatus();
        }

        // ---- System Tray ------------------------------------------------------------

        private void SetupTray()
        {
            try { _trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); }
            catch { _trayIcon = null; }

            _tray = new System.Windows.Forms.NotifyIcon { Text = "LcdFusion", Visible = false };
            if (_trayIcon != null) _tray.Icon = _trayIcon;
            _tray.DoubleClick += delegate { RestoreFromTray(); };
            _tray.MouseUp += OnTrayMouseUp;
            StateChanged += OnWindowStateChanged;
        }

        private void OnTrayMouseUp(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (e.Button != System.Windows.Forms.MouseButtons.Right) return;
            if (Dispatcher.CheckAccess()) ShowTrayMenu();
            else Dispatcher.BeginInvoke(new Action(ShowTrayMenu));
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
            _statusTimer.Stop();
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
            CloseTrayMenu();
            if (_tray != null) _tray.Visible = false;
            Show();
            WindowState = WindowState.Normal;
            Activate();
            _statusTimer.Start();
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
                Icon = BuildWindowIcon()
            };
            dlg.Resources.MergedDictionaries.Add(Theme.Build());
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
            if (msg == WM_POWERBROADCAST)
            {
                int wp = wParam.ToInt32();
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
            if (_editDrawer != null)
            {
                _editDrawer.FlushPendingWpeProps();
                _editDrawer.CancelPendingThumbDecodes();
            }
            _autoSaveTimer.Stop();
            _statusTimer.Stop();
            FlushAutoSave();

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

            ValkyrieDirectService.PanelChanged -= OnHardwarePanelChanged;
            BoWeiDirectService.PanelChanged -= OnHardwarePanelChanged;
            Loc.Changed -= OnLanguageChanged;
            try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }

            AppLogger.Info("Shutdown", "MainWindow OnClosed");
            SetRenderingHooked(false);
            _engine.Shutdown();
            SensorService.Close();
            UsbDevice.Exit();
            base.OnClosed(e);
        }
    }
}
