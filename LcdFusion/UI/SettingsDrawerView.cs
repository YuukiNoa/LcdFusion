using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

namespace LcdFusion.UI
{
    internal sealed class SettingsStateSnapshot
    {
        public bool AutoStart;
        public string LangCode = "zh";
        public ScreenOffBehavior ScreenOff = ScreenOffBehavior.RunNormally;
        public string WallpaperGpuKey = GpuCatalog.AutoKey;
        public List<GpuAdapterInfo> AvailableGpus = new List<GpuAdapterInfo>();
        public int WallpaperMaxFps;
        public int WallpaperRenderScale = 100;
        public string RendererExePath = "";
        public string ResolvedRendererExe = "";
        public string AssetsDirPath = "";
        public string ResolvedAssetsDir = "";
        public bool HasValkyrie;
        public string ValkyriePanelMode = "auto";
        public bool PawnIoInstalled;
        public string PawnIoVersion = "";
        public bool PawnIoInstalling;
    }

    // Global settings slide-in drawer (320px wide, opened by clicking the top-bar gear icon).
    internal sealed class SettingsDrawerView : Grid
    {
        private static readonly int[] FpsOptions = { 0, 30, 24, 20, 15, 10 };
        private static readonly int[] ScaleOptions = { 100, 75, 60, 50 };

        private readonly ScrollViewer _scroll;
        private readonly StackPanel _body;
        private readonly TextBlock _headerTitle;
        private readonly Button _footerBtn;
        private bool _wpePathsExpanded;
        private SettingsStateSnapshot _state;

        public event Action CloseRequested;
        public event Action<bool> AutoStartToggled;
        public event Action<string> LanguageSelected;
        public event Action<ScreenOffBehavior> ScreenOffChanged;
        public event Action<string> GpuSelected;
        public event Action<int> MaxFpsChanged;
        public event Action<int> RenderScaleChanged;
        public event Action<string, string> WallpaperPathsChanged;
        public event Action<string> ValkyriePanelChanged;
        public event Action InstallPawnIoRequested;
        public event Action AboutRequested;

        public SettingsDrawerView()
        {
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header (46px, draggable when hosted in Settings Window)
            var headerBorder = new Border
            {
                Height = 46,
                Padding = new Thickness(18, 0, 0, 0),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Background = Brushes.Transparent
            };
            headerBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");

            var hdrGrid = new Grid();
            hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _headerTitle = new TextBlock
            {
                Text = Loc.T("settings.title"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiIcons.FreezeBrush("#F1F5F9"),
                VerticalAlignment = VerticalAlignment.Center
            };
            hdrGrid.Children.Add(_headerTitle);

            var closeBtn = new Button
            {
                Width = 46,
                Height = 45,
                Content = "✕",
                FontSize = 12,
                Foreground = UiIcons.FreezeBrush("#CBD5E1"),
                VerticalAlignment = VerticalAlignment.Top
            };
            closeBtn.SetResourceReference(StyleProperty, "WinCloseBtn");
            WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
            closeBtn.Click += delegate { if (CloseRequested != null) CloseRequested(); };
            Grid.SetColumn(closeBtn, 1);
            hdrGrid.Children.Add(closeBtn);
            headerBorder.Child = hdrGrid;
            Children.Add(headerBorder);

            // Scrollable Settings Cards
            _body = new StackPanel { Margin = new Thickness(14, 14, 14, 14) };
            _scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _body
            };
            Grid.SetRow(_scroll, 1);
            Children.Add(_scroll);

            // Subtle Footer: About & Open Source Licenses
            _footerBtn = new Button
            {
                Content = Loc.T("st.aboutLegal"),
                FontSize = 11,
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(14, 0, 14, 12),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _footerBtn.SetResourceReference(StyleProperty, "GhostIconBtn");
            _footerBtn.Click += delegate { if (AboutRequested != null) AboutRequested(); };
            Grid.SetRow(_footerBtn, 2);
            Children.Add(_footerBtn);
        }

        public void Bind(SettingsStateSnapshot state)
        {
            _state = state ?? new SettingsStateSnapshot();
            _headerTitle.Text = Loc.T("settings.title");
            _footerBtn.Content = Loc.T("st.aboutLegal");
            RebuildBody();
        }

        private void RebuildBody()
        {
            _body.Children.Clear();
            if (_state == null) return;

            // Card 1: General (AutoStart + Language)
            var card1 = MakeCard();
            var c1Stack = new StackPanel();

            var autoRow = MakeRow(Loc.T("prof.autostart"));
            var autoCb = new CheckBox
            {
                IsChecked = _state.AutoStart,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            autoCb.Checked += delegate { if (AutoStartToggled != null) AutoStartToggled(true); };
            autoCb.Unchecked += delegate { if (AutoStartToggled != null) AutoStartToggled(false); };
            Grid.SetColumn(autoCb, 1);
            autoRow.Children.Add(autoCb);
            c1Stack.Children.Add(autoRow);

            var langRow = MakeRow(Loc.T("lang.label"), 10);
            var langCombo = new ComboBox { Width = 132, HorizontalAlignment = HorizontalAlignment.Right };
            for (int i = 0; i < Loc.Names.Length; i++) langCombo.Items.Add(Loc.Names[i]);
            langCombo.SelectedIndex = Loc.CurrentIndex();
            langCombo.SelectionChanged += delegate
            {
                if (langCombo.SelectedIndex >= 0 && langCombo.SelectedIndex < Loc.Codes.Length)
                {
                    string code = Loc.Codes[langCombo.SelectedIndex];
                    if (LanguageSelected != null) LanguageSelected(code);
                }
            };
            Grid.SetColumn(langCombo, 1);
            langRow.Children.Add(langCombo);
            c1Stack.Children.Add(langRow);

            card1.Child = c1Stack;
            _body.Children.Add(card1);

            // Card 2: Runtime & Rendering (ScreenOff, GPU, FPS Cap, Render Scale)
            var card2 = MakeCard(12);
            var c2Stack = new StackPanel();

            // Main display off behavior (3-pill toggle)
            var offRow = MakeRow(Loc.T("st.screenOffLabel"));
            var offPills = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            offPills.Children.Add(MakeOffPill(Loc.T("st.offRun"), ScreenOffBehavior.RunNormally));
            offPills.Children.Add(MakeOffPill(Loc.T("st.offFreeze"), ScreenOffBehavior.Pause));
            offPills.Children.Add(MakeOffPill(Loc.T("st.offStop"), ScreenOffBehavior.Stop));
            Grid.SetColumn(offPills, 1);
            offRow.Children.Add(offPills);
            c2Stack.Children.Add(offRow);

            // Render GPU
            var gpuRow = MakeRow(Loc.T("rt.gpu"), 10);
            var gpuCombo = new ComboBox { Width = 152, HorizontalAlignment = HorizontalAlignment.Right };
            var gpuKeys = new List<string> { GpuCatalog.AutoKey };
            gpuCombo.Items.Add(Loc.T("rt.gpuAuto"));
            int selGpu = 0;
            if (_state.AvailableGpus != null)
            {
                for (int i = 0; i < _state.AvailableGpus.Count; i++)
                {
                    GpuAdapterInfo g = _state.AvailableGpus[i];
                    gpuKeys.Add(g.Key);
                    gpuCombo.Items.Add(g.DisplayName);
                    if (string.Equals(g.Key, _state.WallpaperGpuKey, StringComparison.OrdinalIgnoreCase))
                        selGpu = gpuKeys.Count - 1;
                }
            }
            gpuCombo.SelectedIndex = selGpu;
            gpuCombo.SelectionChanged += delegate
            {
                if (gpuCombo.SelectedIndex >= 0 && gpuCombo.SelectedIndex < gpuKeys.Count)
                {
                    _state.WallpaperGpuKey = gpuKeys[gpuCombo.SelectedIndex];
                    if (GpuSelected != null) GpuSelected(_state.WallpaperGpuKey);
                }
            };
            Grid.SetColumn(gpuCombo, 1);
            gpuRow.Children.Add(gpuCombo);
            c2Stack.Children.Add(gpuRow);

            // Max FPS
            var fpsRow = MakeRow(Loc.T("rt.fpsCap"), 10);
            var fpsCombo = new ComboBox { Width = 132, HorizontalAlignment = HorizontalAlignment.Right };
            int selFps = 0;
            for (int i = 0; i < FpsOptions.Length; i++)
            {
                int f = FpsOptions[i];
                fpsCombo.Items.Add(f == 0 ? Loc.T("rt.fpsAuto") : (f + " FPS"));
                if (f == _state.WallpaperMaxFps) selFps = i;
            }
            fpsCombo.SelectedIndex = selFps;
            fpsCombo.SelectionChanged += delegate
            {
                if (fpsCombo.SelectedIndex >= 0 && fpsCombo.SelectedIndex < FpsOptions.Length)
                {
                    _state.WallpaperMaxFps = FpsOptions[fpsCombo.SelectedIndex];
                    if (MaxFpsChanged != null) MaxFpsChanged(_state.WallpaperMaxFps);
                }
            };
            Grid.SetColumn(fpsCombo, 1);
            fpsRow.Children.Add(fpsCombo);
            c2Stack.Children.Add(fpsRow);

            // Render Scale
            var scaleRow = MakeRow(Loc.T("rt.renderScale"), 10);
            var scaleCombo = new ComboBox { Width = 132, HorizontalAlignment = HorizontalAlignment.Right };
            int selScale = 0;
            for (int i = 0; i < ScaleOptions.Length; i++)
            {
                int sc = ScaleOptions[i];
                scaleCombo.Items.Add(sc + "%");
                if (sc == _state.WallpaperRenderScale) selScale = i;
            }
            scaleCombo.SelectedIndex = selScale;
            scaleCombo.SelectionChanged += delegate
            {
                if (scaleCombo.SelectedIndex >= 0 && scaleCombo.SelectedIndex < ScaleOptions.Length)
                {
                    _state.WallpaperRenderScale = ScaleOptions[scaleCombo.SelectedIndex];
                    if (RenderScaleChanged != null) RenderScaleChanged(_state.WallpaperRenderScale);
                }
            };
            Grid.SetColumn(scaleCombo, 1);
            scaleRow.Children.Add(scaleCombo);
            c2Stack.Children.Add(scaleRow);

            card2.Child = c2Stack;
            _body.Children.Add(card2);

            // Card 3: Wallpaper Engine Renderer Status (+ expandable manual paths), PawnIO Driver & optional Valkyrie panel
            var card3 = MakeCard(12);
            var c3Stack = new StackPanel();

            bool rendererOk = !string.IsNullOrEmpty(_state.ResolvedRendererExe);
            var wpeHdr = MakeRow(Loc.T("st.wpeStatus"));
            wpeHdr.Cursor = Cursors.Hand;
            wpeHdr.Background = Brushes.Transparent;
            var wpeRight = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            wpeRight.Children.Add(MakeStatusBadge(rendererOk));
            wpeRight.Children.Add(new TextBlock
            {
                Text = _wpePathsExpanded ? "▾" : "▸",
                FontSize = 12,
                Foreground = UiIcons.FreezeBrush("#94A3B8"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            });
            UiIcons.ApplyFastTooltip(wpeHdr, rendererOk ? _state.ResolvedRendererExe : Loc.T("wpe.notFound"));
            Grid.SetColumn(wpeRight, 1);
            wpeHdr.Children.Add(wpeRight);
            wpeHdr.MouseLeftButtonUp += delegate
            {
                _wpePathsExpanded = !_wpePathsExpanded;
                RebuildBody();
            };
            c3Stack.Children.Add(wpeHdr);

            if (_wpePathsExpanded)
            {
                var wpeSubBox = new Border
                {
                    Margin = new Thickness(0, 8, 0, 2),
                    Padding = new Thickness(10, 2, 10, 8),
                    CornerRadius = new CornerRadius(8),
                    Background = UiIcons.FreezeBrush("#14FFFFFF"),
                    BorderBrush = UiIcons.FreezeBrush("#22FFFFFF"),
                    BorderThickness = new Thickness(1)
                };
                var wpeSubStack = new StackPanel();
                wpeSubStack.Children.Add(MakePathPicker(
                    Loc.T("wpe.renderer"),
                    string.IsNullOrEmpty(_state.ResolvedRendererExe) ? Loc.T("wpe.notFound") : _state.ResolvedRendererExe,
                    delegate
                    {
                        var dlg = new OpenFileDialog { Filter = "wpe-renderer.exe|*.exe" };
                        if (dlg.ShowDialog() == true)
                        {
                            _state.RendererExePath = dlg.FileName;
                            _state.ResolvedRendererExe = dlg.FileName;
                            if (WallpaperPathsChanged != null) WallpaperPathsChanged(_state.RendererExePath, _state.AssetsDirPath);
                            RebuildBody();
                        }
                    }));

                wpeSubStack.Children.Add(MakePathPicker(
                    Loc.T("wpe.assets"),
                    string.IsNullOrEmpty(_state.ResolvedAssetsDir) ? Loc.T("wpe.notFound") : _state.ResolvedAssetsDir,
                    delegate
                    {
                        var dlg = new OpenFolderDialog
                        {
                            Title = Loc.T("wpe.assets")
                        };
                        if (!string.IsNullOrWhiteSpace(_state.ResolvedAssetsDir) && System.IO.Directory.Exists(_state.ResolvedAssetsDir))
                            dlg.InitialDirectory = _state.ResolvedAssetsDir;
                        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
                        {
                            _state.AssetsDirPath = dlg.FolderName;
                            _state.ResolvedAssetsDir = dlg.FolderName;
                            if (WallpaperPathsChanged != null) WallpaperPathsChanged(_state.RendererExePath, _state.AssetsDirPath);
                            RebuildBody();
                        }
                    }));
                wpeSubBox.Child = wpeSubStack;
                c3Stack.Children.Add(wpeSubBox);
            }

            // PawnIO driver status + one-click online install
            var pawnRow = MakeRow(Loc.T("pawnio.status"), 10);
            var pawnRight = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (_state.PawnIoInstalled)
            {
                pawnRight.Children.Add(MakeStatusBadge(true));
                string tip = string.IsNullOrEmpty(_state.PawnIoVersion)
                    ? Loc.T("pawnio.installed")
                    : (Loc.T("pawnio.installed") + " (v" + _state.PawnIoVersion + ")");
                UiIcons.ApplyFastTooltip(pawnRow, tip);
            }
            else
            {
                pawnRight.Children.Add(MakeStatusBadge(false));
                var pawnBtn = new Button
                {
                    Content = _state.PawnIoInstalling ? Loc.T("pawnio.installing") : Loc.T("pawnio.install"),
                    FontSize = 11,
                    Padding = new Thickness(9, 2, 9, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    IsEnabled = !_state.PawnIoInstalling
                };
                pawnBtn.SetResourceReference(StyleProperty, "GhostToggleBtn");
                pawnBtn.Click += delegate { if (InstallPawnIoRequested != null) InstallPawnIoRequested(); };
                pawnRight.Children.Add(pawnBtn);
                UiIcons.ApplyFastTooltip(pawnRow, Loc.T("pawnio.notInstalled"));
            }
            Grid.SetColumn(pawnRight, 1);
            pawnRow.Children.Add(pawnRight);
            c3Stack.Children.Add(pawnRow);

            if (_state.HasValkyrie)
            {
                var panelRow = MakeRow(Loc.T("panel.label"), 10);
                var panelCombo = new ComboBox { Width = 140, HorizontalAlignment = HorizontalAlignment.Right };
                var panelKeys = new List<string> { "auto" };
                panelCombo.Items.Add(Loc.T("panel.auto"));
                int selPanel = 0;
                for (int i = 0; i < ProductCatalog.ValkyriePanels.Length; i++)
                {
                    ValkyriePanelSpec spec = ProductCatalog.ValkyriePanels[i];
                    panelKeys.Add(spec.Key);
                    panelCombo.Items.Add(spec.Width + "×" + spec.Height);
                    if (string.Equals(spec.Key, _state.ValkyriePanelMode, StringComparison.OrdinalIgnoreCase))
                        selPanel = panelKeys.Count - 1;
                }
                panelCombo.SelectedIndex = selPanel;
                panelCombo.SelectionChanged += delegate
                {
                    if (panelCombo.SelectedIndex >= 0 && panelCombo.SelectedIndex < panelKeys.Count)
                    {
                        _state.ValkyriePanelMode = panelKeys[panelCombo.SelectedIndex];
                        if (ValkyriePanelChanged != null) ValkyriePanelChanged(_state.ValkyriePanelMode);
                    }
                };
                Grid.SetColumn(panelCombo, 1);
                panelRow.Children.Add(panelCombo);
                c3Stack.Children.Add(panelRow);
            }

            card3.Child = c3Stack;
            _body.Children.Add(card3);
        }

        private Button MakeOffPill(string text, ScreenOffBehavior mode)
        {
            bool active = _state.ScreenOff == mode;
            var btn = new Button
            {
                Content = text,
                FontSize = 11.5,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(2, 0, 0, 0)
            };
            btn.SetResourceReference(StyleProperty, active ? "GhostToggleBtn" : "GhostIconBtn");
            btn.Click += delegate
            {
                _state.ScreenOff = mode;
                if (ScreenOffChanged != null) ScreenOffChanged(mode);
                RebuildBody();
            };
            return btn;
        }

        private static Border MakeCard(double topMargin = 0)
        {
            var card = new Border
            {
                Margin = new Thickness(0, topMargin, 0, 0),
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1)
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBg");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");
            return card;
        }

        private static Grid MakeRow(string label, double topMargin = 0)
        {
            var g = new Grid { Margin = new Thickness(0, topMargin, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = UiIcons.FreezeBrush("#CBD5E1"),
                VerticalAlignment = VerticalAlignment.Center
            });
            return g;
        }

        private static TextBlock MakeStatusBadge(bool ok)
        {
            return new TextBlock
            {
                Text = ok ? "✓" : "✕",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = UiIcons.FreezeBrush(ok ? "#4ADE80" : "#F87171"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private static Grid MakePathPicker(string label, string value, Action onBrowse)
        {
            var wrap = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            wrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            wrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = UiIcons.FreezeBrush("#94A3B8"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var browseBtn = new Button
            {
                Content = Loc.T("wpe.browse"),
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(8, 0, 0, 0)
            };
            browseBtn.SetResourceReference(StyleProperty, "GhostIconBtn");
            browseBtn.Click += delegate { if (onBrowse != null) onBrowse(); };
            Grid.SetColumn(browseBtn, 1);
            top.Children.Add(browseBtn);
            wrap.Children.Add(top);

            var pathText = new TextBlock
            {
                Text = value,
                FontSize = 10.5,
                Foreground = UiIcons.FreezeBrush("#64748B"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 3, 0, 0)
            };
            UiIcons.ApplyFastTooltip(pathText, value);
            Grid.SetRow(pathText, 1);
            wrap.Children.Add(pathText);
            return wrap;
        }
    }
}
