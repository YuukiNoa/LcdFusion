using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LcdFusion.UI
{
    // Right slide-in drawer (320px) for single-screen content selection and contextual parameters.
    internal sealed class EditDrawerView : Grid
    {
        private enum ContentTab { Builtin, Wallpaper, Local }

        private sealed class ThumbCacheEntry
        {
            public string Key;
            public BitmapSource Bitmap;
        }

        private sealed class DashThumbRequest
        {
            public string CacheKey;
            public string PresetId;
            public System.Drawing.Color Accent;
            public Border TargetBox;
        }

        private sealed class WallpaperSlotItem
        {
            public bool IsBrowseCard;
            public string Title;
            public string Directory;
            public string PreviewPath;
            public bool IsActive;
        }

        private sealed class WallpaperRowItem
        {
            public EditDrawerView Owner;
            public int Generation;
            public WallpaperSlotItem Left;
            public WallpaperSlotItem Right;
        }

        private sealed class WallpaperRowPresenter : Grid
        {
            private Border _leftHost;
            private Border _rightHost;

            public WallpaperRowPresenter()
            {
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                _leftHost = new Border();
                _rightHost = new Border();
                Grid.SetColumn(_rightHost, 1);
                Children.Add(_leftHost);
                Children.Add(_rightHost);

                DataContextChanged += OnRowDataContextChanged;
            }

            private void OnRowDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
            {
                var row = e.NewValue as WallpaperRowItem;
                if (row == null || row.Owner == null)
                {
                    _leftHost.Child = null;
                    _rightHost.Child = null;
                    return;
                }
                _leftHost.Child = row.Owner.BuildWallpaperSlotVisual(row.Left, row.Generation);
                _rightHost.Child = row.Owner.BuildWallpaperSlotVisual(row.Right, row.Generation);
            }
        }

        private static readonly string[] AccentSwatches =
            { "#5E8BFF", "#38BDF8", "#34D399", "#FBBF24", "#F87171", "#E2E8F0" };

        private static readonly DoubleCollection DashedStrokePattern = CreateFrozenDashPattern();

        private static DoubleCollection CreateFrozenDashPattern()
        {
            var dc = new DoubleCollection { 4, 3 };
            dc.Freeze();
            return dc;
        }

        private static readonly LinearGradientBrush CustomSwatchBrush = CreateFrozenCustomSwatchBrush();

        private static LinearGradientBrush CreateFrozenCustomSwatchBrush()
        {
            var b = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#5E8BFF"),
                (Color)ColorConverter.ConvertFromString("#F472B6"),
                45);
            b.Freeze();
            return b;
        }

        private readonly Button _tabBuiltin;
        private readonly Button _tabWallpaper;
        private readonly Button _tabLocal;
        private readonly Grid _searchWrap;
        private readonly TextBox _searchBox;
        private readonly TextBlock _searchPlaceholder;
        private readonly ScrollViewer _contentScroll;
        private readonly StackPanel _contentHost;
        private readonly ItemsControl _wallpaperList;
        private readonly TextBlock _errorBanner;
        private readonly StackPanel _paramsHost;

        private const int MaxConcurrentThumbDecoders = 3;
        private const int MaxThumbCacheCapacity = 160;

        // Bounded O(1) LRU thumbnail cache (shared between dashboard and file thumbnails).
        private readonly Dictionary<string, LinkedListNode<ThumbCacheEntry>> _thumbCache =
            new Dictionary<string, LinkedListNode<ThumbCacheEntry>>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<ThumbCacheEntry> _thumbLru = new LinkedList<ThumbCacheEntry>();

        private readonly HashSet<string> _failedThumbs =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<KeyValuePair<int, Border>>> _pendingThumbs =
            new Dictionary<string, List<KeyValuePair<int, Border>>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _inFlightThumbs =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _thumbDecodeQueue = new Queue<string>();
        private int _gridGeneration;
        internal Func<string, BitmapSource> _thumbDecoder = DecodeFileThumbOffThread;

        private readonly DispatcherTimer _wpePropDebounce;
        private readonly DispatcherTimer _searchDebounce;
        private bool _suppressSearchTextChanged;
        private readonly Dictionary<string, string> _pendingWpeProps =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private List<WallpaperPropertyDef> _pendingWpeDefs;

        private ContentTab _activeTab = ContentTab.Builtin;
        private ScreenViewModel _model;
        private ContentEngine _engine;
        private List<string> _recentLocalFiles = new List<string>();
        private readonly Dictionary<string, bool> _localFileExistsCache =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, WallpaperEntry> _wallpaperEntryCache =
            new Dictionary<string, WallpaperEntry>(StringComparer.OrdinalIgnoreCase);
        private List<WallpaperEntry> _wallpapers;
        private bool _scanningWallpapers;
        private int _wallpaperScanGen;
        private int _mediaLoadGen;
        private int _wpeMetaGen;
        private bool _wpePropsExpanded;

        public event Action<string> SceneChanged;
        public event Action<string, int> BrightnessChanged;
        public event Action<string> RecentFileAdded;

        public EditDrawerView()
        {
            Width = 320;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3-seg tabs
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // optional search box
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // scrollable grid
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // contextual params

            // Top 3-Segment Tab Bar
            var tabBarBorder = new Border
            {
                Margin = new Thickness(14, 14, 14, 10),
                Padding = new Thickness(3),
                CornerRadius = new CornerRadius(10),
                Background = UiIcons.FreezeBrush("#6605070B")
            };
            var tabGrid = new UniformGrid { Columns = 3 };
            _tabBuiltin = MakeSegTab(Loc.T("tab.builtin"), ContentTab.Builtin);
            _tabWallpaper = MakeSegTab(Loc.T("tab.wallpaper"), ContentTab.Wallpaper);
            _tabLocal = MakeSegTab(Loc.T("tab.local"), ContentTab.Local);
            tabGrid.Children.Add(_tabBuiltin);
            tabGrid.Children.Add(_tabWallpaper);
            tabGrid.Children.Add(_tabLocal);
            tabBarBorder.Child = tabGrid;
            Children.Add(tabBarBorder);

            // Optional Search Box (shown only on Wallpaper tab when > 4 wallpapers)
            _searchWrap = new Grid
            {
                Margin = new Thickness(14, 0, 14, 10),
                Visibility = Visibility.Collapsed
            };
            _searchBox = new TextBox();
            _searchPlaceholder = new TextBlock
            {
                Text = Loc.T("wpe.search"),
                FontSize = 11.5,
                Foreground = UiIcons.FreezeBrush("#64748B"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 10, 0),
                IsHitTestVisible = false
            };

            _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _searchDebounce.Tick += delegate
            {
                _searchDebounce.Stop();
                if (_activeTab == ContentTab.Wallpaper) RebuildContentGrid();
            };

            _searchBox.TextChanged += delegate
            {
                _searchPlaceholder.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
                if (_suppressSearchTextChanged) return;
                if (_activeTab == ContentTab.Wallpaper)
                {
                    _searchDebounce.Stop();
                    _searchDebounce.Start();
                }
            };
            _searchWrap.Children.Add(_searchBox);
            _searchWrap.Children.Add(_searchPlaceholder);
            Grid.SetRow(_searchWrap, 1);
            Children.Add(_searchWrap);

            _wpePropDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _wpePropDebounce.Tick += delegate
            {
                _wpePropDebounce.Stop();
                FlushPendingWpeProps();
            };

            // Middle Scrollable Content Grid (Builtin & Local)
            _contentHost = new StackPanel();
            _contentScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(14, 0, 10, 10),
                Content = _contentHost
            };
            Grid.SetRow(_contentScroll, 2);
            Children.Add(_contentScroll);

            // Virtualized 2-column list for Wallpaper Engine tab (no 60-item cap, O(viewport) visual trees)
            _wallpaperList = BuildVirtualizedWallpaperList();
            Grid.SetRow(_wallpaperList, 2);
            Children.Add(_wallpaperList);

            // Bottom Contextual Parameters Section
            var paramsBorder = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 12, 14, 14)
            };
            paramsBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");
            var bottomWrap = new StackPanel();
            _errorBanner = new TextBlock
            {
                FontSize = 11,
                Foreground = UiIcons.FreezeBrush("#F87171"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
                Visibility = Visibility.Collapsed
            };
            bottomWrap.Children.Add(_errorBanner);
            _paramsHost = new StackPanel();
            bottomWrap.Children.Add(_paramsHost);
            paramsBorder.Child = bottomWrap;
            Grid.SetRow(paramsBorder, 3);
            Children.Add(paramsBorder);
        }

        private static ItemsControl BuildVirtualizedWallpaperList()
        {
            var itemsPanelFactory = new FrameworkElementFactory(typeof(VirtualizingStackPanel));
            var itemsPanel = new ItemsPanelTemplate(itemsPanelFactory);
            itemsPanel.Seal();

            var itemTemplate = new DataTemplate(typeof(WallpaperRowItem))
            {
                VisualTree = new FrameworkElementFactory(typeof(WallpaperRowPresenter))
            };
            itemTemplate.Seal();

            var presenterFactory = new FrameworkElementFactory(typeof(ItemsPresenter));
            var scrollFactory = new FrameworkElementFactory(typeof(ScrollViewer));
            scrollFactory.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            scrollFactory.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scrollFactory.SetValue(ScrollViewer.CanContentScrollProperty, true);
            scrollFactory.SetValue(Control.PaddingProperty, new Thickness(14, 0, 10, 10));
            scrollFactory.AppendChild(presenterFactory);

            var ctrlTemplate = new ControlTemplate(typeof(ItemsControl))
            {
                VisualTree = scrollFactory
            };
            ctrlTemplate.Seal();

            var ic = new ItemsControl
            {
                ItemsPanel = itemsPanel,
                ItemTemplate = itemTemplate,
                Template = ctrlTemplate,
                Visibility = Visibility.Collapsed
            };
            VirtualizingPanel.SetIsVirtualizing(ic, true);
            VirtualizingPanel.SetVirtualizationMode(ic, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(ic, ScrollUnit.Pixel);
            return ic;
        }

        private Button MakeSegTab(string label, ContentTab tab)
        {
            var btn = new Button { Content = label };
            btn.SetResourceReference(StyleProperty, "SegTabBtn");
            btn.Click += delegate
            {
                _activeTab = tab;
                UpdateTabStyles();
                RebuildContentGrid();
            };
            return btn;
        }

        public void InvalidateWallpaperCatalog()
        {
            _wallpapers = null;
            _wallpaperEntryCache.Clear();
            _wallpaperScanGen++;
            _scanningWallpapers = false;
            if (_activeTab == ContentTab.Wallpaper && _model != null && _engine != null)
            {
                RebuildContentGrid();
                RebuildParams();
            }
        }

        public void Bind(ScreenViewModel model, ContentEngine engine, List<string> recentLocalFiles, bool autoSelectTab)
        {
            FlushPendingWpeProps();
            _searchDebounce.Stop();
            _mediaLoadGen++;
            _wpeMetaGen++;
            _localFileExistsCache.Clear();
            _model = model;
            _engine = engine;
            _recentLocalFiles = recentLocalFiles ?? new List<string>();
            _wpePropsExpanded = false;
            ClearError();

            if (autoSelectTab)
            {
                if (!string.IsNullOrEmpty(_searchBox.Text))
                {
                    _suppressSearchTextChanged = true;
                    try { _searchBox.Text = ""; }
                    finally { _suppressSearchTextChanged = false; }
                }
                if (_model != null && _engine != null)
                {
                    BackgroundKind bg = _engine.GetSceneSnapshot(_model.ScreenKey).Background;
                    if (bg == BackgroundKind.Wallpaper) _activeTab = ContentTab.Wallpaper;
                    else if (bg == BackgroundKind.Image || bg == BackgroundKind.Gif || bg == BackgroundKind.Color) _activeTab = ContentTab.Local;
                    else _activeTab = ContentTab.Builtin;
                }
            }

            RefreshLabels();
            UpdateTabStyles();
            RebuildContentGrid();
            RebuildParams();
        }

        public void Unbind()
        {
            FlushPendingWpeProps();
            _searchDebounce.Stop();
            CancelPendingThumbDecodes();
            _mediaLoadGen++;
            _wpeMetaGen++;
            _model = null;
            _engine = null;
            _contentHost.Children.Clear();
            _wallpaperList.ItemsSource = null;
            _wallpaperList.Visibility = Visibility.Collapsed;
            _contentScroll.Visibility = Visibility.Visible;
            _paramsHost.Children.Clear();
            ClearError();
        }

        public void Refresh()
        {
            RefreshLabels();
            UpdateTabStyles();
            RebuildContentGrid();
            RebuildParams();
        }

        private void RefreshLabels()
        {
            _tabBuiltin.Content = Loc.T("tab.builtin");
            _tabWallpaper.Content = Loc.T("tab.wallpaper");
            _tabLocal.Content = Loc.T("tab.local");
            _searchPlaceholder.Text = Loc.T("wpe.search");
        }

        private void UpdateTabStyles()
        {
            _tabBuiltin.SetResourceReference(StyleProperty, _activeTab == ContentTab.Builtin ? "SegTabBtnActive" : "SegTabBtn");
            _tabWallpaper.SetResourceReference(StyleProperty, _activeTab == ContentTab.Wallpaper ? "SegTabBtnActive" : "SegTabBtn");
            _tabLocal.SetResourceReference(StyleProperty, _activeTab == ContentTab.Local ? "SegTabBtnActive" : "SegTabBtn");
        }

        public void CancelPendingThumbDecodes()
        {
            _gridGeneration++;
            PurgePendingThumbQueue();
        }

        private void PurgePendingThumbQueue()
        {
            _thumbDecodeQueue.Clear();
            _pendingThumbs.Clear();
        }

        private void RebuildContentGrid()
        {
            _gridGeneration++;
            PurgePendingThumbQueue();
            _contentHost.Children.Clear();
            _wallpaperList.ItemsSource = null;
            _wallpaperList.Visibility = Visibility.Collapsed;
            _contentScroll.Visibility = Visibility.Visible;
            _searchWrap.Visibility = Visibility.Collapsed;
            if (_model == null || _engine == null) return;

            if (_activeTab == ContentTab.Builtin)
                BuildBuiltinGrid();
            else if (_activeTab == ContentTab.Wallpaper)
                BuildWallpaperGrid();
            else
                BuildLocalGrid();
        }

        // ---- Tab 1: Built-in Dashboards ---------------------------------------------

        private void BuildBuiltinGrid()
        {
            SceneSnapshot scene = _engine.GetSceneSnapshot(_model.ScreenKey);
            var grid = new UniformGrid { Columns = 2 };
            List<DashThumbRequest> uncached = null;

            List<DashboardPresetInfo> presets = DashboardRenderer.GetAllPresets();
            for (int i = 0; i < presets.Count; i++)
            {
                AddDashboardCard(grid, presets[i], scene, ref uncached);
            }

            _contentHost.Children.Add(grid);

            if (uncached != null && uncached.Count > 0)
            {
                int capturedGen = _gridGeneration;
                List<DashThumbRequest> batch = uncached;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        if (Volatile.Read(ref _gridGeneration) != capturedGen || Dispatcher.HasShutdownStarted)
                            return;
                        DashThumbRequest req = batch[i];
                        BitmapSource rendered = null;
                        try { rendered = DashboardRenderer.RenderThumbnail(req.PresetId, req.Accent, 160, 96); }
                        catch { rendered = null; }
                        if (rendered == null || Dispatcher.HasShutdownStarted) continue;

                        DashThumbRequest capturedReq = req;
                        BitmapSource capturedBmp = rendered;
                        try
                        {
                            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                            {
                                PutCachedThumb(capturedReq.CacheKey, capturedBmp);
                                if (_gridGeneration == capturedGen && capturedReq.TargetBox != null)
                                    ApplyThumbBrush(capturedReq.TargetBox, capturedBmp);
                            }));
                        }
                        catch { }
                    }
                });
            }
        }

        private void AddDashboardCard(UniformGrid grid, DashboardPresetInfo preset, SceneSnapshot scene, ref List<DashThumbRequest> uncached)
        {
            bool isActive = scene.Background == BackgroundKind.Dashboard &&
                            string.Equals(scene.DashboardId, preset.Id, StringComparison.OrdinalIgnoreCase);

            System.Drawing.Color thumbAccent = isActive
                ? scene.AccentColor
                : ParseSdColor(preset.DefaultAccentHex);

            string cacheKey = "dash:" + Loc.Lang + ":" + preset.Id + ":" + thumbAccent.ToArgb();
            BitmapSource thumb = TryGetCachedThumb(cacheKey);

            string presetId = preset.Id;
            string defaultHex = preset.DefaultAccentHex;
            Border previewBox;
            grid.Children.Add(MakeThumbCard(preset.DisplayName, thumb, null, preset.DefaultAccentHex, isActive, out previewBox, delegate
            {
                _mediaLoadGen++;
                ClearError();
                DiscardPendingWpeProps();
                _engine.LoadDashboard(_model.ScreenKey, presetId);
                if (_engine.GetSceneSnapshot(_model.ScreenKey).AccentColor.A == 0)
                    _engine.Edit(_model.ScreenKey, s => s.AccentColor = ParseSdColor(defaultHex));
                NotifySceneChanged();
                RebuildContentGrid();
                RebuildParams();
            }));

            if (thumb == null)
            {
                if (uncached == null) uncached = new List<DashThumbRequest>();
                uncached.Add(new DashThumbRequest
                {
                    CacheKey = cacheKey,
                    PresetId = presetId,
                    Accent = thumbAccent,
                    TargetBox = previewBox
                });
            }
        }

        // ---- Tab 2: Wallpaper Engine ------------------------------------------------

        private void BuildWallpaperGrid()
        {
            if (_wallpapers == null)
            {
                if (!_scanningWallpapers)
                {
                    _scanningWallpapers = true;
                    int capturedScanGen = _wallpaperScanGen;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        List<WallpaperEntry> found = null;
                        try
                        {
                            found = WallpaperCatalog.DiscoverWorkshopWallpapers();
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Warn("EditDrawer", "DiscoverWorkshopWallpapers failed: " + ex.Message);
                            found = new List<WallpaperEntry>();
                        }
                        finally
                        {
                            if (!Dispatcher.HasShutdownStarted)
                            {
                                List<WallpaperEntry> result = found ?? new List<WallpaperEntry>();
                                try
                                {
                                    Dispatcher.BeginInvoke(new Action(delegate
                                    {
                                        if (capturedScanGen != _wallpaperScanGen) return;
                                        _wallpapers = result;
                                        _scanningWallpapers = false;
                                        if (_activeTab == ContentTab.Wallpaper && _model != null && _engine != null)
                                            RebuildContentGrid();
                                    }));
                                }
                                catch { _scanningWallpapers = false; }
                            }
                            else
                            {
                                _scanningWallpapers = false;
                            }
                        }
                    });
                }

                _contentHost.Children.Add(new TextBlock
                {
                    Text = Loc.T("sum.scanning"),
                    FontSize = 11.5,
                    Foreground = UiIcons.FreezeBrush("#738096"),
                    Margin = new Thickness(4, 16, 4, 8),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                return;
            }

            if (_wallpapers.Count > 4)
                _searchWrap.Visibility = Visibility.Visible;

            if (_wallpapers.Count == 0)
            {
                var emptyGrid = new UniformGrid { Columns = 2 };
                emptyGrid.Children.Add(MakeDashedActionCard(Loc.T("wpe.browseCard"), BrowseWallpaperFolder));
                _contentHost.Children.Add(emptyGrid);
                _contentHost.Children.Add(new TextBlock
                {
                    Text = Loc.T("wpe.empty"),
                    FontSize = 11,
                    Foreground = UiIcons.FreezeBrush("#64748B"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4, 10, 4, 4)
                });
                return;
            }

            string query = (_searchBox.Text ?? "").Trim();
            SceneSnapshot scene = _engine.GetSceneSnapshot(_model.ScreenKey);
            var slots = new List<WallpaperSlotItem>(_wallpapers.Count + 1);

            for (int i = 0; i < _wallpapers.Count; i++)
            {
                WallpaperEntry entry = _wallpapers[i];
                if (query.Length > 0 &&
                    entry.DisplayTitle.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                    entry.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                bool isActive = scene.Background == BackgroundKind.Wallpaper &&
                                string.Equals(scene.MediaPath, entry.Directory, StringComparison.OrdinalIgnoreCase);
                slots.Add(new WallpaperSlotItem
                {
                    IsBrowseCard = false,
                    Title = entry.DisplayTitle,
                    Directory = entry.Directory,
                    PreviewPath = entry.PreviewPath,
                    IsActive = isActive
                });
            }

            // Trailing "+ Browse folder" dashed card
            slots.Add(new WallpaperSlotItem
            {
                IsBrowseCard = true,
                Title = Loc.T("wpe.browseCard")
            });

            int rowCount = (slots.Count + 1) / 2;
            var rows = new List<WallpaperRowItem>(rowCount);
            int gen = _gridGeneration;
            for (int i = 0; i < slots.Count; i += 2)
            {
                rows.Add(new WallpaperRowItem
                {
                    Owner = this,
                    Generation = gen,
                    Left = slots[i],
                    Right = (i + 1 < slots.Count) ? slots[i + 1] : null
                });
            }

            _contentScroll.Visibility = Visibility.Collapsed;
            _wallpaperList.ItemsSource = rows;
            _wallpaperList.Visibility = Visibility.Visible;
        }

        private UIElement BuildWallpaperSlotVisual(WallpaperSlotItem slot, int gen)
        {
            if (slot == null) return null;
            if (slot.IsBrowseCard)
                return MakeDashedActionCard(slot.Title, BrowseWallpaperFolder);

            BitmapSource cachedThumb = TryGetCachedThumb(slot.PreviewPath);
            string dir = slot.Directory;
            string title = slot.Title;
            Border unusedBox;
            return MakeThumbCard(
                title,
                cachedThumb,
                cachedThumb == null ? slot.PreviewPath : null,
                "#38BDF8",
                slot.IsActive,
                out unusedBox,
                delegate { LoadWallpaperAsync(dir, title); },
                gen);
        }

        private void LoadWallpaperAsync(string dir, string displayTitle)
        {
            if (_model == null || _engine == null || string.IsNullOrWhiteSpace(dir)) return;
            string screenKey = _model.ScreenKey;
            ContentEngine engine = _engine;
            int loadGen = ++_mediaLoadGen;
            ClearError();
            DiscardPendingWpeProps();
            _wpePropsExpanded = false;

            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                string rendererPath = "";
                try
                {
                    ok = engine.LoadWallpaper(screenKey, dir);
                    if (!ok) rendererPath = engine.ResolvedWallpaperRendererPath();
                }
                catch { ok = false; }

                if (Dispatcher.HasShutdownStarted) return;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_model == null || _engine != engine ||
                            !string.Equals(_model.ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase) ||
                            loadGen != _mediaLoadGen)
                            return;

                        if (ok)
                        {
                            ClearError();
                            NotifySceneChanged();
                            RebuildContentGrid();
                            RebuildParams();
                        }
                        else
                        {
                            ShowError(string.IsNullOrEmpty(rendererPath)
                                ? Loc.T("err.wpeNoRenderer")
                                : Loc.T("err.wallpaper") + displayTitle);
                        }
                    }));
                }
                catch { }
            });
        }

        private void BrowseWallpaperFolder()
        {
            if (_model == null || _engine == null) return;
            var dlg = new OpenFolderDialog
            {
                Title = Loc.T("wpe.browseFolder")
            };
            SceneSnapshot curScene = _engine.GetSceneSnapshot(_model.ScreenKey);
            if (curScene.Background == BackgroundKind.Wallpaper &&
                !string.IsNullOrWhiteSpace(curScene.MediaPath) &&
                Directory.Exists(curScene.MediaPath))
            {
                dlg.InitialDirectory = curScene.MediaPath;
            }
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                LoadWallpaperAsync(dlg.FolderName, dlg.FolderName);
            }
        }

        // ---- Tab 3: Local Images / GIFs / Pure Color --------------------------------

        private void BuildLocalGrid()
        {
            SceneSnapshot scene = _engine.GetSceneSnapshot(_model.ScreenKey);
            var grid = new UniformGrid { Columns = 2 };

            // Pure solid color card
            bool isSolid = scene.Background == BackgroundKind.Color;
            string solidHex = string.Format("#{0:X2}{1:X2}{2:X2}", scene.BgColor.R, scene.BgColor.G, scene.BgColor.B);
            Border unusedBox;
            grid.Children.Add(MakeThumbCard(Loc.T("local.pureDark"), null, null, isSolid ? solidHex : "#1E293B", isSolid, out unusedBox, delegate
            {
                _mediaLoadGen++;
                ClearError();
                DiscardPendingWpeProps();
                System.Drawing.Color curBg = _engine.GetSceneSnapshot(_model.ScreenKey).BgColor;
                System.Drawing.Color col = curBg.A == 0 ? System.Drawing.Color.FromArgb(11, 13, 18) : curBg;
                _engine.LoadSolidColor(_model.ScreenKey, col);
                NotifySceneChanged();
                RebuildContentGrid();
                RebuildParams();
            }));

            // Recent local files (File.Exists checked off the UI thread so disconnected network/USB paths never stall WPF)
            List<string> uncachedPaths = null;
            for (int i = 0; i < _recentLocalFiles.Count; i++)
            {
                string filePath = _recentLocalFiles[i];
                if (string.IsNullOrWhiteSpace(filePath)) continue;

                bool exists;
                if (!_localFileExistsCache.TryGetValue(filePath, out exists))
                {
                    if (uncachedPaths == null) uncachedPaths = new List<string>();
                    uncachedPaths.Add(filePath);
                    continue;
                }
                if (!exists) continue;

                bool isActive = (scene.Background == BackgroundKind.Image || scene.Background == BackgroundKind.Gif) &&
                                string.Equals(scene.MediaPath, filePath, StringComparison.OrdinalIgnoreCase);
                BitmapSource cachedThumb = TryGetCachedThumb(filePath);
                string fileName = System.IO.Path.GetFileName(filePath);
                string capturedPath = filePath;

                grid.Children.Add(MakeThumbCard(fileName, cachedThumb, cachedThumb == null ? capturedPath : null, "#818CF8", isActive, out unusedBox, delegate
                {
                    LoadMediaAutoAsync(capturedPath, notifyRecentFile: false);
                }));
            }

            // Trailing "+ Pick file" dashed card (unified Image + GIF)
            grid.Children.Add(MakeDashedActionCard(Loc.T("local.pickFile"), PickLocalFile));
            _contentHost.Children.Add(grid);

            if (uncachedPaths != null && uncachedPaths.Count > 0)
            {
                int capturedGen = _gridGeneration;
                List<string> batch = uncachedPaths;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    var results = new List<KeyValuePair<string, bool>>(batch.Count);
                    for (int i = 0; i < batch.Count; i++)
                    {
                        if (Volatile.Read(ref _gridGeneration) != capturedGen || Dispatcher.HasShutdownStarted)
                            return;
                        bool ex = false;
                        try { ex = File.Exists(batch[i]); } catch { ex = false; }
                        results.Add(new KeyValuePair<string, bool>(batch[i], ex));
                    }
                    if (Dispatcher.HasShutdownStarted) return;
                    try
                    {
                        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                        {
                            bool anyNewExisting = false;
                            for (int i = 0; i < results.Count; i++)
                            {
                                _localFileExistsCache[results[i].Key] = results[i].Value;
                                if (results[i].Value) anyNewExisting = true;
                            }
                            if (anyNewExisting && _activeTab == ContentTab.Local && _gridGeneration == capturedGen && _model != null && _engine != null)
                                RebuildContentGrid();
                        }));
                    }
                    catch { }
                });
            }
        }

        private void LoadMediaAutoAsync(string filePath, bool notifyRecentFile)
        {
            if (_model == null || _engine == null || string.IsNullOrWhiteSpace(filePath)) return;
            string screenKey = _model.ScreenKey;
            ContentEngine engine = _engine;
            string fileName = System.IO.Path.GetFileName(filePath);
            int loadGen = ++_mediaLoadGen;
            ClearError();
            DiscardPendingWpeProps();

            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try { ok = engine.LoadMediaAuto(screenKey, filePath); }
                catch { ok = false; }

                if (Dispatcher.HasShutdownStarted) return;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_model == null || _engine != engine ||
                            !string.Equals(_model.ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase) ||
                            loadGen != _mediaLoadGen)
                            return;

                        if (ok)
                        {
                            _localFileExistsCache[filePath] = true;
                            ClearError();
                            if (notifyRecentFile && RecentFileAdded != null) RecentFileAdded(filePath);
                            NotifySceneChanged();
                            RebuildContentGrid();
                            RebuildParams();
                        }
                        else
                        {
                            ShowError(Loc.T("err.image") + fileName);
                        }
                    }));
                }
                catch { }
            });
        }

        private void PickLocalFile()
        {
            if (_model == null || _engine == null) return;
            var dlg = new OpenFileDialog
            {
                Filter = Loc.T("local.mediaFilter")
            };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
            {
                LoadMediaAutoAsync(dlg.FileName, notifyRecentFile: true);
            }
        }

        // ---- Contextual Bottom Parameters -------------------------------------------

        private void RebuildParams()
        {
            FlushPendingWpeProps();
            _wpeMetaGen++;
            _paramsHost.Children.Clear();
            if (_model == null || _engine == null) return;

            SceneSnapshot scene = _engine.GetSceneSnapshot(_model.ScreenKey);

            // 1. Fit / Fill + Reset row (for Image / GIF / Wallpaper)
            if (scene.HasTransformableMedia())
            {
                var row = MakeParamRow(Loc.T("prop.fit"));
                var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

                var fillBtn = MakeMiniToggle(Loc.T("prop.fill"), scene.Fit == FitMode.Fill, delegate
                {
                    _engine.Edit(_model.ScreenKey, s => { s.Fit = FitMode.Fill; s.Scale = 1.0; s.PanX = 0; s.PanY = 0; });
                    NotifySceneChanged();
                    RebuildParams();
                });
                var fitBtn = MakeMiniToggle(Loc.T("prop.fitFull"), scene.Fit == FitMode.Fit, delegate
                {
                    _engine.Edit(_model.ScreenKey, s => { s.Fit = FitMode.Fit; s.Scale = 1.0; s.PanX = 0; s.PanY = 0; });
                    NotifySceneChanged();
                    RebuildParams();
                });
                var resetBtn = new Button
                {
                    Width = 26,
                    Height = 26,
                    Margin = new Thickness(4, 0, 0, 0),
                    Content = UiIcons.CreateIcon(UiIcons.ResetCcw, 13.5)
                };
                resetBtn.SetResourceReference(StyleProperty, "GhostIconBtn");
                UiIcons.ApplyFastTooltip(resetBtn, Loc.T("tip.reset"));
                resetBtn.Click += delegate
                {
                    _engine.Edit(_model.ScreenKey, s => { s.Scale = 1.0; s.ScaleX = 1.0; s.ScaleY = 1.0; s.PanX = 0; s.PanY = 0; s.Rotation = 0; });
                    NotifySceneChanged();
                };

                right.Children.Add(fillBtn);
                right.Children.Add(fitBtn);
                right.Children.Add(resetBtn);
                Grid.SetColumn(right, 1);
                row.Children.Add(right);
                _paramsHost.Children.Add(row);
            }

            // 2. Accent / Solid Color swatches (for Dashboard or Solid Color)
            if (scene.Background == BackgroundKind.Dashboard || scene.Background == BackgroundKind.Color)
            {
                bool isSolid = scene.Background == BackgroundKind.Color;
                System.Drawing.Color currentCol = isSolid ? scene.BgColor : scene.AccentColor;

                var row = MakeParamRow(Loc.T("prop.accent"));
                var swatches = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

                for (int i = 0; i < AccentSwatches.Length; i++)
                {
                    string hex = AccentSwatches[i];
                    System.Drawing.Color sdCol = ParseSdColor(hex);
                    bool selected = currentCol.R == sdCol.R && currentCol.G == sdCol.G && currentCol.B == sdCol.B;
                    swatches.Children.Add(MakeColorDot(hex, selected, delegate
                    {
                        _engine.Edit(_model.ScreenKey, s =>
                        {
                            if (isSolid) s.BgColor = sdCol;
                            else s.AccentColor = sdCol;
                        });
                        NotifySceneChanged();
                        RebuildContentGrid();
                        RebuildParams();
                    }));
                }

                // Custom color dot
                var customDot = new Border
                {
                    Width = 17,
                    Height = 17,
                    Margin = new Thickness(5, 0, 0, 0),
                    CornerRadius = new CornerRadius(9),
                    BorderBrush = UiIcons.FreezeBrush("#45FFFFFF"),
                    BorderThickness = new Thickness(1),
                    Background = CustomSwatchBrush,
                    Cursor = Cursors.Hand
                };
                UiIcons.ApplyFastTooltip(customDot, Loc.T("color.custom"));
                customDot.MouseLeftButtonUp += delegate
                {
                    using (var cd = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = currentCol })
                    {
                        if (ShowOwnedColorDialog(cd) == System.Windows.Forms.DialogResult.OK)
                        {
                            System.Drawing.Color picked = cd.Color;
                            _engine.Edit(_model.ScreenKey, s =>
                            {
                                if (isSolid) s.BgColor = picked;
                                else s.AccentColor = picked;
                            });
                            NotifySceneChanged();
                            RebuildContentGrid();
                            RebuildParams();
                        }
                    }
                };
                swatches.Children.Add(customDot);

                Grid.SetColumn(swatches, 1);
                row.Children.Add(swatches);
                _paramsHost.Children.Add(row);
            }

            // 3. Inline Wallpaper Engine Custom Properties (ONLY when current WE wallpaper has properties)
            if (scene.Background == BackgroundKind.Wallpaper && !string.IsNullOrEmpty(scene.MediaPath))
            {
                WallpaperEntry entry;
                if (_wallpaperEntryCache.TryGetValue(scene.MediaPath, out entry))
                {
                    if (entry != null && entry.Properties.Count > 0)
                    {
                        BuildInlineWallpaperProperties(scene, entry);
                    }
                }
                else
                {
                    string mediaPath = scene.MediaPath;
                    string screenKey = _model.ScreenKey;
                    int metaGen = _wpeMetaGen;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        WallpaperEntry loaded = null;
                        try { loaded = WallpaperCatalog.TryLoadWallpaperDir(mediaPath); }
                        catch { loaded = null; }

                        if (Dispatcher.HasShutdownStarted) return;
                        try
                        {
                            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                            {
                                _wallpaperEntryCache[mediaPath] = loaded;
                                if (metaGen == _wpeMetaGen && _model != null &&
                                    string.Equals(_model.ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase) &&
                                    loaded != null && loaded.Properties.Count > 0)
                                {
                                    RebuildParams();
                                }
                            }));
                        }
                        catch { }
                    });
                }
            }

            // 4. Hardware Brightness Slider (ONLY when model.SupportsBrightness == true!)
            if (_model.SupportsBrightness)
            {
                var brGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                brGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                brGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                brGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

                var sunIcon = new Border
                {
                    Width = 22,
                    Height = 22,
                    Child = UiIcons.CreateIcon(UiIcons.Sun, 14, 1.8, UiIcons.FreezeBrush("#94A3B8")),
                    VerticalAlignment = VerticalAlignment.Center
                };
                UiIcons.ApplyFastTooltip(sunIcon, Loc.T("sl.brightness"));
                brGrid.Children.Add(sunIcon);

                var brValText = new TextBlock
                {
                    Text = _model.Brightness + "%",
                    FontSize = 11.5,
                    Foreground = UiIcons.FreezeBrush("#CBD5E1"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var slider = new Slider
                {
                    Minimum = 5,
                    Maximum = 100,
                    Value = Math.Max(5, Math.Min(100, _model.Brightness)),
                    IsSnapToTickEnabled = true,
                    TickFrequency = 1,
                    Margin = new Thickness(8, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                slider.ValueChanged += delegate
                {
                    int val = (int)Math.Round(slider.Value);
                    brValText.Text = val + "%";
                    _model.Brightness = val;
                    if (BrightnessChanged != null) BrightnessChanged(_model.ScreenKey, val);
                };
                Grid.SetColumn(slider, 1);
                brGrid.Children.Add(slider);

                Grid.SetColumn(brValText, 2);
                brGrid.Children.Add(brValText);
                _paramsHost.Children.Add(brGrid);
            }
        }

        private void BuildInlineWallpaperProperties(SceneSnapshot scene, WallpaperEntry entry)
        {
            List<WallpaperPropertyDef> defs = entry.Properties;

            // Distinct elevated card so Wallpaper Engine parameters stand out clearly
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = UiIcons.FreezeBrush("#182334"),
                BorderBrush = UiIcons.FreezeBrush("#385E8BFF"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 8, 0, 4),
                SnapsToDevicePixels = true
            };
            var cardStack = new StackPanel();

            var headerBtn = new Button
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 8, 10, 8),
                Cursor = Cursors.Hand
            };
            headerBtn.SetResourceReference(StyleProperty, "GhostIconBtn");

            var hdrGrid = new Grid();
            hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleWrap.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = UiIcons.FreezeBrush("#5E8BFF"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            });
            titleWrap.Children.Add(new TextBlock
            {
                Text = Loc.T("prop.wpeParams"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiIcons.FreezeBrush("#E2E8F0"),
                VerticalAlignment = VerticalAlignment.Center
            });
            var countBadge = new Border
            {
                Background = UiIcons.FreezeBrush("#245E8BFF"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = defs.Count.ToString(CultureInfo.InvariantCulture),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiIcons.FreezeBrush("#93C5FD")
                }
            };
            titleWrap.Children.Add(countBadge);
            hdrGrid.Children.Add(titleWrap);

            var chevron = new TextBlock
            {
                Text = _wpePropsExpanded ? "▴" : "▾",
                FontSize = 11.5,
                Foreground = UiIcons.FreezeBrush("#94A3B8"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(chevron, 1);
            hdrGrid.Children.Add(chevron);
            headerBtn.Content = hdrGrid;

            headerBtn.Click += delegate
            {
                _wpePropsExpanded = !_wpePropsExpanded;
                RebuildParams();
            };
            cardStack.Children.Add(headerBtn);

            if (!_wpePropsExpanded)
            {
                card.Child = cardStack;
                _paramsHost.Children.Add(card);
                return;
            }

            cardStack.Children.Add(new Border
            {
                Height = 1,
                Background = UiIcons.FreezeBrush("#18FFFFFF"),
                Margin = new Thickness(10, 0, 10, 0)
            });

            var scroll = new ScrollViewer
            {
                MaxHeight = 200,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(10, 8, 10, 10)
            };
            var stack = new StackPanel();

            for (int i = 0; i < defs.Count; i++)
            {
                WallpaperPropertyDef def = defs[i];
                string curVal;
                if (!scene.WallpaperProps.TryGetValue(def.Key, out curVal))
                    curVal = def.DefaultValue ?? "";

                if (def.Type == "bool")
                {
                    bool isChecked = string.Equals(curVal, "true", StringComparison.OrdinalIgnoreCase) || curVal == "1";
                    var cb = new CheckBox
                    {
                        Content = def.Label,
                        IsChecked = isChecked,
                        Margin = new Thickness(0, 4, 0, 4),
                        FontSize = 11.5
                    };
                    string key = def.Key;
                    cb.Checked += delegate { ApplySingleWpeProp(key, "true", defs); };
                    cb.Unchecked += delegate { ApplySingleWpeProp(key, "false", defs); };
                    stack.Children.Add(cb);
                }
                else if (def.Type == "slider")
                {
                    double num;
                    if (!double.TryParse(curVal, NumberStyles.Float, CultureInfo.InvariantCulture, out num))
                        num = def.Min;
                    num = def.SnapValue(num);

                    var slHeader = new Grid { Margin = new Thickness(0, 4, 0, 2) };
                    slHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    slHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    slHeader.Children.Add(new TextBlock
                    {
                        Text = def.Label,
                        FontSize = 11,
                        Foreground = UiIcons.FreezeBrush("#CBD5E1"),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    var valText = new TextBlock
                    {
                        Text = def.FormatValue(num),
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = UiIcons.FreezeBrush("#93C5FD"),
                        Margin = new Thickness(8, 0, 0, 0)
                    };
                    Grid.SetColumn(valText, 1);
                    slHeader.Children.Add(valText);

                    var sl = new Slider
                    {
                        Minimum = def.Min,
                        Maximum = def.Max,
                        Value = num,
                        IsSnapToTickEnabled = true,
                        TickFrequency = def.Step,
                        SmallChange = def.Step,
                        LargeChange = def.Step * 5
                    };
                    WallpaperPropertyDef capturedDef = def;
                    string key = def.Key;
                    sl.ValueChanged += delegate
                    {
                        string fmt = capturedDef.FormatValue(sl.Value);
                        valText.Text = fmt;
                        QueueSingleWpeProp(key, fmt, defs);
                    };
                    stack.Children.Add(slHeader);
                    stack.Children.Add(sl);
                }
                else if (def.Type == "combo" && def.Options.Count > 0)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = def.Label,
                        FontSize = 11,
                        Foreground = UiIcons.FreezeBrush("#CBD5E1"),
                        Margin = new Thickness(0, 4, 0, 2)
                    });
                    var combo = new ComboBox { Margin = new Thickness(0, 0, 0, 4) };
                    int selIdx = 0;
                    for (int oi = 0; oi < def.Options.Count; oi++)
                    {
                        combo.Items.Add(def.Options[oi].Label);
                        if (string.Equals(def.Options[oi].Value, curVal, StringComparison.OrdinalIgnoreCase))
                            selIdx = oi;
                    }
                    combo.SelectedIndex = selIdx;
                    string key = def.Key;
                    List<WallpaperPropertyOption> opts = def.Options;
                    combo.SelectionChanged += delegate
                    {
                        if (combo.SelectedIndex >= 0 && combo.SelectedIndex < opts.Count)
                            ApplySingleWpeProp(key, opts[combo.SelectedIndex].Value, defs);
                    };
                    stack.Children.Add(combo);
                }
                else if (def.Type == "textinput")
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = def.Label,
                        FontSize = 11,
                        Foreground = UiIcons.FreezeBrush("#CBD5E1"),
                        Margin = new Thickness(0, 4, 0, 2)
                    });
                    var tb = new TextBox { Text = curVal, Margin = new Thickness(0, 0, 0, 4) };
                    string key = def.Key;
                    tb.LostFocus += delegate { ApplySingleWpeProp(key, tb.Text ?? "", defs); };
                    stack.Children.Add(tb);
                }
                else if (def.Type == "color")
                {
                    var row = MakeParamRow(def.Label);
                    System.Drawing.Color parsed = ParseWpeColor(curVal);
                    string hex = string.Format("#{0:X2}{1:X2}{2:X2}", parsed.R, parsed.G, parsed.B);
                    string key = def.Key;
                    var dot = MakeColorDot(hex, false, delegate
                    {
                        using (var cd = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = parsed })
                        {
                            if (ShowOwnedColorDialog(cd) == System.Windows.Forms.DialogResult.OK)
                            {
                                string wire = string.Format(CultureInfo.InvariantCulture, "{0:0.###} {1:0.###} {2:0.###}",
                                    cd.Color.R / 255.0, cd.Color.G / 255.0, cd.Color.B / 255.0);
                                ApplySingleWpeProp(key, wire, defs);
                                RebuildParams();
                            }
                        }
                    });
                    dot.HorizontalAlignment = HorizontalAlignment.Right;
                    Grid.SetColumn(dot, 1);
                    row.Children.Add(dot);
                    stack.Children.Add(row);
                }
            }

            var resetPropsBtn = new Button
            {
                Content = Loc.T("wpe.propsReset"),
                FontSize = 11,
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 4, 0, 0)
            };
            resetPropsBtn.SetResourceReference(StyleProperty, "GhostIconBtn");
            resetPropsBtn.Click += delegate
            {
                DiscardPendingWpeProps();
                _engine.ResetWallpaperProperties(_model.ScreenKey, defs);
                NotifySceneChanged();
                RebuildParams();
            };
            stack.Children.Add(resetPropsBtn);

            scroll.Content = stack;
            cardStack.Children.Add(scroll);
            card.Child = cardStack;
            _paramsHost.Children.Add(card);
        }

        private void ApplySingleWpeProp(string key, string value, List<WallpaperPropertyDef> defs)
        {
            _wpePropDebounce.Stop();
            if (_model == null || _engine == null)
            {
                _pendingWpeProps.Clear();
                _pendingWpeDefs = null;
                return;
            }
            var batch = _pendingWpeProps.Count > 0
                ? new Dictionary<string, string>(_pendingWpeProps, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            batch[key] = value;
            _pendingWpeProps.Clear();
            _pendingWpeDefs = null;
            _engine.SetWallpaperProperties(_model.ScreenKey, batch, defs);
            NotifySceneChanged();
        }

        private void QueueSingleWpeProp(string key, string value, List<WallpaperPropertyDef> defs)
        {
            _pendingWpeProps[key] = value;
            _pendingWpeDefs = defs;
            if (!_wpePropDebounce.IsEnabled)
                _wpePropDebounce.Start();
        }

        private void DiscardPendingWpeProps()
        {
            _wpePropDebounce.Stop();
            _pendingWpeProps.Clear();
            _pendingWpeDefs = null;
        }

        public void FlushPendingWpeProps()
        {
            _wpePropDebounce.Stop();
            if (_pendingWpeProps.Count == 0 || _model == null || _engine == null)
            {
                _pendingWpeProps.Clear();
                _pendingWpeDefs = null;
                return;
            }
            var batch = new Dictionary<string, string>(_pendingWpeProps, StringComparer.OrdinalIgnoreCase);
            List<WallpaperPropertyDef> defs = _pendingWpeDefs;
            _pendingWpeProps.Clear();
            _pendingWpeDefs = null;
            _engine.SetWallpaperProperties(_model.ScreenKey, batch, defs);
            NotifySceneChanged();
        }

        // ---- Micro UI Factories -----------------------------------------------------

        private Border MakeThumbCard(string title, BitmapSource thumb, string asyncFilePath, string fallbackHex, bool active, out Border previewBox, Action onClick, int? thumbGen = null)
        {
            var card = new Border
            {
                Margin = new Thickness(4),
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            card.SetResourceReference(Border.BackgroundProperty, active ? "CardActiveBg" : "CardBg");
            card.SetResourceReference(Border.BorderBrushProperty, active ? "AccentBorder" : "BorderSoft");

            card.MouseEnter += delegate
            {
                if (!active)
                {
                    card.SetResourceReference(Border.BackgroundProperty, "CardHoverBg");
                    card.SetResourceReference(Border.BorderBrushProperty, "BorderHover");
                }
            };
            card.MouseLeave += delegate
            {
                if (!active)
                {
                    card.SetResourceReference(Border.BackgroundProperty, "CardBg");
                    card.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");
                }
            };
            card.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };

            var stack = new StackPanel();
            previewBox = new Border
            {
                Height = 62,
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 0, 0, 6)
            };
            RenderOptions.SetBitmapScalingMode(previewBox, BitmapScalingMode.Linear);

            if (thumb != null)
            {
                ApplyThumbBrush(previewBox, thumb);
            }
            else
            {
                string safeHex = string.IsNullOrEmpty(fallbackHex) ? "#5E8BFF" : fallbackHex;
                Color c = (Color)ColorConverter.ConvertFromString(safeHex);
                var grad = new RadialGradientBrush(Color.FromArgb(115, c.R, c.G, c.B), (Color)ColorConverter.ConvertFromString("#090C14"));
                grad.Freeze();
                previewBox.Background = grad;
                previewBox.Child = new Ellipse
                {
                    Width = 10,
                    Height = 10,
                    Fill = UiIcons.FreezeBrush(safeHex),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (!string.IsNullOrWhiteSpace(asyncFilePath))
                    QueueAsyncThumbDecode(asyncFilePath, previewBox, thumbGen ?? _gridGeneration);
            }
            stack.Children.Add(previewBox);

            stack.Children.Add(new TextBlock
            {
                Text = title ?? "",
                FontSize = 11.5,
                Foreground = UiIcons.FreezeBrush("#E2E8F0"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            card.Child = stack;
            return card;
        }

        private static void ApplyThumbBrush(Border previewBox, BitmapSource thumb)
        {
            var brush = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            previewBox.Background = brush;
            previewBox.Child = null;
        }

        private Border MakeDashedActionCard(string label, Action onClick)
        {
            var container = new Grid
            {
                Margin = new Thickness(4),
                MinHeight = 92,
                Cursor = Cursors.Hand
            };

            var dashRect = new Rectangle
            {
                RadiusX = 12,
                RadiusY = 12,
                Stroke = UiIcons.FreezeBrush("#24FFFFFF"),
                StrokeThickness = 1,
                StrokeDashArray = DashedStrokePattern,
                Fill = Brushes.Transparent
            };
            container.Children.Add(dashRect);

            var txt = new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                Foreground = UiIcons.FreezeBrush("#94A3B8"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(8)
            };
            container.Children.Add(txt);

            container.MouseEnter += delegate
            {
                dashRect.Stroke = UiIcons.FreezeBrush("#55FFFFFF");
                txt.Foreground = UiIcons.FreezeBrush("#ECF0F8");
            };
            container.MouseLeave += delegate
            {
                dashRect.Stroke = UiIcons.FreezeBrush("#24FFFFFF");
                txt.Foreground = UiIcons.FreezeBrush("#94A3B8");
            };
            container.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };

            return new Border { Child = container };
        }

        private static Grid MakeParamRow(string label)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                Foreground = UiIcons.FreezeBrush("#94A3B8"),
                VerticalAlignment = VerticalAlignment.Center
            });
            return g;
        }

        private static Button MakeMiniToggle(string text, bool active, Action onClick)
        {
            var btn = new Button
            {
                Content = text,
                FontSize = 11.5,
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(3, 0, 0, 0)
            };
            btn.SetResourceReference(StyleProperty, active ? "GhostToggleBtn" : "GhostIconBtn");
            btn.Click += delegate { if (onClick != null) onClick(); };
            return btn;
        }

        private static Border MakeColorDot(string hex, bool selected, Action onClick)
        {
            var dot = new Border
            {
                Width = selected ? 18 : 16,
                Height = selected ? 18 : 16,
                Margin = new Thickness(5, 0, 0, 0),
                CornerRadius = new CornerRadius(9),
                Background = UiIcons.FreezeBrush(hex),
                BorderBrush = selected ? Brushes.White : Brushes.Transparent,
                BorderThickness = new Thickness(selected ? 2 : 0),
                Cursor = Cursors.Hand
            };
            dot.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };
            return dot;
        }

        private BitmapSource TryGetCachedThumb(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            LinkedListNode<ThumbCacheEntry> node;
            if (!_thumbCache.TryGetValue(key, out node)) return null;
            if (node != _thumbLru.First)
            {
                _thumbLru.Remove(node);
                _thumbLru.AddFirst(node);
            }
            return node.Value.Bitmap;
        }

        private void PutCachedThumb(string key, BitmapSource bmp)
        {
            if (string.IsNullOrWhiteSpace(key) || bmp == null) return;
            LinkedListNode<ThumbCacheEntry> existing;
            if (_thumbCache.TryGetValue(key, out existing))
            {
                existing.Value.Bitmap = bmp;
                if (existing != _thumbLru.First)
                {
                    _thumbLru.Remove(existing);
                    _thumbLru.AddFirst(existing);
                }
                return;
            }
            while (_thumbCache.Count >= MaxThumbCacheCapacity && _thumbLru.Last != null)
            {
                LinkedListNode<ThumbCacheEntry> oldest = _thumbLru.Last;
                _thumbLru.RemoveLast();
                _thumbCache.Remove(oldest.Value.Key);
            }
            var node = new LinkedListNode<ThumbCacheEntry>(new ThumbCacheEntry { Key = key, Bitmap = bmp });
            _thumbLru.AddFirst(node);
            _thumbCache[key] = node;
        }

        internal void QueueAsyncThumbDecode(string path, Border targetBox, int gen)
        {
            if (string.IsNullOrWhiteSpace(path) || targetBox == null || gen != _gridGeneration || _failedThumbs.Contains(path))
                return;
            BitmapSource cached = TryGetCachedThumb(path);
            if (cached != null)
            {
                ApplyThumbBrush(targetBox, cached);
                return;
            }
            List<KeyValuePair<int, Border>> waiters;
            if (_pendingThumbs.TryGetValue(path, out waiters))
            {
                PruneStaleWaiters(waiters);
                waiters.Add(new KeyValuePair<int, Border>(gen, targetBox));
                if (!_inFlightThumbs.Contains(path))
                    PumpThumbDecodeQueue();
                return;
            }
            waiters = new List<KeyValuePair<int, Border>> { new KeyValuePair<int, Border>(gen, targetBox) };
            _pendingThumbs[path] = waiters;
            if (!_inFlightThumbs.Contains(path))
                _thumbDecodeQueue.Enqueue(path);
            PumpThumbDecodeQueue();
        }

        private void PruneStaleWaiters(List<KeyValuePair<int, Border>> waiters)
        {
            for (int i = waiters.Count - 1; i >= 0; i--)
            {
                if (waiters[i].Key != _gridGeneration)
                    waiters.RemoveAt(i);
            }
        }

        private bool HasCurrentGenWaiter(List<KeyValuePair<int, Border>> waiters)
        {
            if (waiters == null) return false;
            for (int i = 0; i < waiters.Count; i++)
            {
                if (waiters[i].Key == _gridGeneration)
                    return true;
            }
            return false;
        }

        private void PumpThumbDecodeQueue()
        {
            if (Dispatcher.HasShutdownStarted) return;
            while (_inFlightThumbs.Count < MaxConcurrentThumbDecoders && _thumbDecodeQueue.Count > 0)
            {
                string nextPath = _thumbDecodeQueue.Dequeue();
                if (_inFlightThumbs.Contains(nextPath))
                    continue;
                List<KeyValuePair<int, Border>> waiters;
                if (!_pendingThumbs.TryGetValue(nextPath, out waiters) || !HasCurrentGenWaiter(waiters))
                {
                    _pendingThumbs.Remove(nextPath);
                    continue;
                }

                _inFlightThumbs.Add(nextPath);
                string capturedPath = nextPath;
                Func<string, BitmapSource> decoder = _thumbDecoder ?? DecodeFileThumbOffThread;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    BitmapSource decoded = null;
                    try { decoded = decoder(capturedPath); }
                    catch { decoded = null; }

                    if (Dispatcher.HasShutdownStarted) return;
                    try
                    {
                        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                        {
                            _inFlightThumbs.Remove(capturedPath);
                            OnThumbDecoded(capturedPath, decoded);
                            PumpThumbDecodeQueue();
                        }));
                    }
                    catch { }
                });
            }
        }

        private void OnThumbDecoded(string path, BitmapSource decoded)
        {
            List<KeyValuePair<int, Border>> targets;
            if (_pendingThumbs.TryGetValue(path, out targets))
                _pendingThumbs.Remove(path);

            if (decoded == null)
            {
                if (_failedThumbs.Count > 256) _failedThumbs.Clear();
                _failedThumbs.Add(path);
                return;
            }
            PutCachedThumb(path, decoded);
            if (targets != null)
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    if (targets[i].Key == _gridGeneration && targets[i].Value != null)
                        ApplyThumbBrush(targets[i].Value, decoded);
                }
            }
        }

        private static BitmapSource DecodeFileThumbOffThread(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 160;
                bi.UriSource = new Uri(path, UriKind.Absolute);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch
            {
                return null;
            }
        }

        private void ShowError(string msg)
        {
            _errorBanner.Text = msg ?? "";
            _errorBanner.Visibility = string.IsNullOrEmpty(msg) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ClearError()
        {
            _errorBanner.Text = "";
            _errorBanner.Visibility = Visibility.Collapsed;
        }

        private sealed class Win32WindowOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            public Win32WindowOwner(IntPtr handle) { Handle = handle; }
        }

        private System.Windows.Forms.DialogResult ShowOwnedColorDialog(System.Windows.Forms.ColorDialog dialog)
        {
            Window host = Window.GetWindow(this);
            IntPtr hwnd = host != null ? new System.Windows.Interop.WindowInteropHelper(host).Handle : IntPtr.Zero;
            return hwnd != IntPtr.Zero ? dialog.ShowDialog(new Win32WindowOwner(hwnd)) : dialog.ShowDialog();
        }

        private void NotifySceneChanged()
        {
            if (_model != null && SceneChanged != null) SceneChanged(_model.ScreenKey);
        }

        private static System.Drawing.Color ParseSdColor(string hex)
        {
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            return System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
        }

        private static System.Drawing.Color ParseWpeColor(string raw)
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                string[] parts = raw.Trim().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                double r, g, b;
                if (parts.Length >= 3 &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out r) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out g) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out b))
                {
                    if (r <= 1.0 && g <= 1.0 && b <= 1.0) { r *= 255.0; g *= 255.0; b *= 255.0; }
                    return System.Drawing.Color.FromArgb(255,
                        Math.Max(0, Math.Min(255, (int)Math.Round(r))),
                        Math.Max(0, Math.Min(255, (int)Math.Round(g))),
                        Math.Max(0, Math.Min(255, (int)Math.Round(b))));
                }
            }
            return System.Drawing.Color.FromArgb(94, 139, 255);
        }
    }
}
