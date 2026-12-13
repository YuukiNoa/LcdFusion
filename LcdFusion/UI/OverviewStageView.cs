using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace LcdFusion.UI
{
    // Multi-screen vertical scrolling overview stage with ultra-minimalist gallery cards.
    internal sealed class OverviewStageView : Grid
    {
        private sealed class CardVisual
        {
            public string ScreenKey;
            public Border Root;
            public TextBlock Title;
            public UiIcons.LedDotButton LedBtn;
            public Border BezelShadow;
            public Border Bezel;
            public Image PreviewImg;
            public Grid PowerOffMask;
            public Border PowerOffBadge;
            public TextBlock PowerOffLabel;
            public Button RepairBtn;
            public ScreenViewModel Model;
            public double LastBezelW = -1;
            public double LastBezelH = -1;
            public double LastBezelRadius = -1;
            public bool LastBezelRoundMask;
        }

        private static readonly DropShadowEffect SharedCardBezelShadow = CreateFrozenCardShadow();

        private static DropShadowEffect CreateFrozenCardShadow()
        {
            var eff = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 22,
                ShadowDepth = 6,
                Direction = 270,
                Opacity = 0.55
            };
            eff.Freeze();
            return eff;
        }

        private readonly ScrollViewer _scroll;
        private readonly UniformGrid _grid;
        private readonly StackPanel _emptyPanel;
        private readonly TextBlock _emptyTitle;
        private readonly Button _emptyFreeBtn;
        private readonly List<CardVisual> _cards = new List<CardVisual>();
        private string _lastVisibleKeysSig = "";
        private double _lastStageW = 900.0;
        private double _lastStageH = 560.0;
        private double _lastMeasuredW = -1;
        private double _lastMeasuredH = -1;

        public event Action<string> PowerToggled;
        public event Action<string> EditClicked;
        public event Action<string> WinUsbBindClicked;
        public event Action ReleaseVendorClicked;
        public event Action ViewportChanged;

        public OverviewStageView()
        {
            _grid = new UniformGrid
            {
                Columns = 2,
                VerticalAlignment = VerticalAlignment.Top
            };

            _scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(16, 14, 16, 18),
                Content = _grid
            };
            _scroll.ScrollChanged += delegate { NotifyViewportIfChanged(); };
            Children.Add(_scroll);

            // Empty / scanning state
            _emptyPanel = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var emptyIcon = UiIcons.CreateIcon(UiIcons.MonitorEmpty, 38, 1.5, UiIcons.FreezeBrush("#475569"));
            _emptyPanel.Children.Add(emptyIcon);

            _emptyTitle = new TextBlock
            {
                Text = Loc.T("empty.scanningTitle"),
                FontSize = 13.5,
                Foreground = UiIcons.FreezeBrush("#94A3B8"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 0)
            };
            _emptyPanel.Children.Add(_emptyTitle);

            _emptyFreeBtn = new Button
            {
                Content = Loc.T("btn.free"),
                Margin = new Thickness(0, 14, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            _emptyFreeBtn.SetResourceReference(StyleProperty, "GhostPillBtn");
            _emptyFreeBtn.Click += delegate { if (ReleaseVendorClicked != null) ReleaseVendorClicked(); };
            _emptyPanel.Children.Add(_emptyFreeBtn);

            Children.Add(_emptyPanel);

            SizeChanged += OnStageSizeChanged;
            Loaded += delegate { UpdateGridLayoutAndBezels(); };
        }

        protected override Size MeasureOverride(Size constraint)
        {
            double w = (!double.IsInfinity(constraint.Width) && !double.IsNaN(constraint.Width) && constraint.Width > 100)
                ? constraint.Width
                : EffectiveStageWidth();
            double h = (!double.IsInfinity(constraint.Height) && !double.IsNaN(constraint.Height) && constraint.Height > 100)
                ? constraint.Height
                : EffectiveStageHeight();

            if (w > 100 && h > 100 && (Math.Abs(w - _lastMeasuredW) > 0.5 || Math.Abs(h - _lastMeasuredH) > 0.5))
            {
                _lastMeasuredW = w;
                _lastMeasuredH = h;
                _lastStageW = w;
                _lastStageH = h;
                if (_cards.Count > 0)
                    ApplyCardLayoutMetrics(w, h);
            }
            return base.MeasureOverride(constraint);
        }

        private void OnStageSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!double.IsNaN(ActualWidth) && ActualWidth > 100 && !double.IsNaN(ActualHeight) && ActualHeight > 100)
            {
                _lastStageW = ActualWidth;
                _lastStageH = ActualHeight;
                if ((e.WidthChanged || (e.HeightChanged && IsSingleRowMode())) &&
                    (Math.Abs(_lastStageW - _lastMeasuredW) > 0.5 || Math.Abs(_lastStageH - _lastMeasuredH) > 0.5))
                {
                    ApplyCardLayoutMetrics(_lastStageW, _lastStageH);
                }
            }
            NotifyViewportIfChanged();
        }

        private double EffectiveStageWidth()
        {
            return (!double.IsNaN(ActualWidth) && ActualWidth > 100) ? ActualWidth : _lastStageW;
        }

        private double EffectiveStageHeight()
        {
            return (!double.IsNaN(ActualHeight) && ActualHeight > 100) ? ActualHeight : _lastStageH;
        }

        private bool IsSingleRowMode()
        {
            if (_cards.Count == 0 || _cards.Count > 2) return false;
            int cols = ComputeColumnCount(EffectiveStageWidth());
            return _cards.Count <= cols;
        }

        private int ComputeColumnCount(double stageW)
        {
            if (_cards.Count == 1) return 1;
            if (double.IsNaN(stageW) || stageW <= 100) return 2;
            return stageW < 700 ? 1 : 2;
        }

        private void ComputeCardMetrics(double stageW, double stageH, out int cols, out double cardHeight, out double maxBezelW, out double maxBezelH, out double gridMaxW)
        {
            cols = ComputeColumnCount(stageW);
            bool singleRow = _cards.Count > 0 && _cards.Count <= cols;
            bool singleCard = _cards.Count == 1;

            gridMaxW = singleCard ? 680.0 : double.PositiveInfinity;

            double safeW = (double.IsNaN(stageW) || stageW <= 100) ? _lastStageW : stageW;
            double effectiveW = singleCard ? Math.Min(safeW - 38.0, gridMaxW) : (safeW - 38.0);
            double colW = effectiveW / Math.Max(1, cols);

            if (singleRow)
            {
                double safeH = (double.IsNaN(stageH) || stageH <= 100) ? _lastStageH : stageH;
                double availH = safeH - _scroll.Padding.Top - _scroll.Padding.Bottom - 16.0; // card vertical margin (8+8)
                cardHeight = Math.Max(256.0, Math.Floor(availH));

                double maxWCap = singleCard ? 520.0 : 400.0;
                maxBezelW = Math.Max(120.0, Math.Min(maxWCap, colW - 60.0));
                double innerH = cardHeight - 88.0; // padding (32) + top row (28) + center margin (28)
                maxBezelH = Math.Max(164.0, Math.Min(360.0, Math.Floor(innerH * 0.86)));
            }
            else
            {
                cardHeight = 256.0;
                maxBezelW = Math.Max(120.0, Math.Min(290.0, colW - 52.0));
                maxBezelH = 164.0;
            }
        }

        private void ApplyCardLayoutMetrics(double stageW, double stageH)
        {
            _lastMeasuredW = stageW;
            _lastMeasuredH = stageH;
            int cols;
            double cardH, maxW, maxH, gridMaxW;
            ComputeCardMetrics(stageW, stageH, out cols, out cardH, out maxW, out maxH, out gridMaxW);

            if (_grid.Columns != cols)
                _grid.Columns = cols;
            if (!Equals(_grid.MaxWidth, gridMaxW))
                _grid.MaxWidth = gridMaxW;

            for (int i = 0; i < _cards.Count; i++)
            {
                CardVisual cv = _cards[i];
                if (cv.Root.Height != cardH)
                    cv.Root.Height = cardH;
                UpdateCardBezel(cv, maxW, maxH);
            }
        }

        private void UpdateGridLayoutAndBezels()
        {
            if (_cards.Count == 0) return;
            ApplyCardLayoutMetrics(EffectiveStageWidth(), EffectiveStageHeight());
        }

        public List<string> GetVisibleScreenKeys()
        {
            var result = new List<string>(_cards.Count);
            if (_cards.Count == 0) return result;

            double vpH = _scroll.ViewportHeight;
            if (vpH <= 1 || _cards.Count <= 4)
            {
                for (int i = 0; i < _cards.Count; i++) result.Add(_cards[i].ScreenKey);
                return result;
            }

            for (int i = 0; i < _cards.Count; i++)
            {
                CardVisual cv = _cards[i];
                if (cv.Root.ActualHeight <= 0)
                {
                    result.Add(cv.ScreenKey);
                    continue;
                }
                try
                {
                    Point topLeft = cv.Root.TransformToAncestor(_scroll).Transform(new Point(0, 0));
                    double top = topLeft.Y;
                    double bottom = top + cv.Root.ActualHeight;
                    // Include a small buffer (48px) so scrolling into view is instant
                    if (bottom >= -48.0 && top <= vpH + 48.0)
                        result.Add(cv.ScreenKey);
                }
                catch
                {
                    result.Add(cv.ScreenKey);
                }
            }
            return result;
        }

        private void NotifyViewportIfChanged()
        {
            if (ViewportChanged == null) return;
            List<string> vis = GetVisibleScreenKeys();
            string sig = string.Join("|", vis);
            if (!string.Equals(sig, _lastVisibleKeysSig, StringComparison.OrdinalIgnoreCase))
            {
                _lastVisibleKeysSig = sig;
                ViewportChanged();
            }
        }

        public void SetScreens(IReadOnlyList<ScreenViewModel> screens, bool hasInitialScan, bool vendorBusy)
        {
            bool empty = screens == null || screens.Count == 0;
            if (empty)
            {
                _cards.Clear();
                _grid.Children.Clear();
                _scroll.Visibility = Visibility.Collapsed;
                _emptyPanel.Visibility = Visibility.Visible;
                _emptyTitle.Text = hasInitialScan ? Loc.T("empty.noScreenTitle") : Loc.T("empty.scanningTitle");
                _emptyFreeBtn.Content = Loc.T("btn.free");
                _emptyFreeBtn.Visibility = (hasInitialScan && vendorBusy) ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            _emptyPanel.Visibility = Visibility.Collapsed;
            _scroll.Visibility = Visibility.Visible;

            bool structureChanged = _cards.Count != screens.Count;
            if (!structureChanged)
            {
                for (int i = 0; i < screens.Count; i++)
                {
                    if (!string.Equals(_cards[i].ScreenKey, screens[i].ScreenKey, StringComparison.OrdinalIgnoreCase))
                    {
                        structureChanged = true;
                        break;
                    }
                }
            }

            if (structureChanged)
            {
                _lastMeasuredW = -1;
                _lastMeasuredH = -1;
                _cards.Clear();
                _grid.Children.Clear();
                for (int i = 0; i < screens.Count; i++)
                {
                    CardVisual card = BuildCard(screens[i]);
                    _cards.Add(card);
                    _grid.Children.Add(card.Root);
                }
                RefreshAllCards();
            }
            else
            {
                for (int i = 0; i < screens.Count; i++)
                    _cards[i].Model = screens[i];
                RefreshAllCards();
            }
        }

        public void RefreshAllCards()
        {
            if (_cards.Count == 0) return;
            int cols;
            double cardH, maxW, maxH, gridMaxW;
            ComputeCardMetrics(EffectiveStageWidth(), EffectiveStageHeight(), out cols, out cardH, out maxW, out maxH, out gridMaxW);
            if (_grid.Columns != cols) _grid.Columns = cols;
            if (!Equals(_grid.MaxWidth, gridMaxW)) _grid.MaxWidth = gridMaxW;

            for (int i = 0; i < _cards.Count; i++)
            {
                if (_cards[i].Root.Height != cardH)
                    _cards[i].Root.Height = cardH;
                SyncCardVisual(_cards[i], maxW, maxH);
            }
        }

        public void UpdateAllCardBezels()
        {
            if (_cards.Count == 0) return;
            UpdateGridLayoutAndBezels();
        }

        public void UpdatePreviewFrames(ContentEngine engine)
        {
            if (engine == null) return;
            for (int i = 0; i < _cards.Count; i++)
            {
                CardVisual cv = _cards[i];
                if (cv.Model == null || !cv.Model.IsPoweredOn) continue;
                if (cv.Model.UpdatePreviewFromEngine(engine) && cv.PreviewImg.Source != cv.Model.PreviewBitmap)
                {
                    cv.PreviewImg.Source = cv.Model.PreviewBitmap;
                }
            }
        }

        private CardVisual BuildCard(ScreenViewModel vm)
        {
            string key = vm.ScreenKey;
            var cardBorder = new Border
            {
                Height = 256,
                Margin = new Thickness(8),
                CornerRadius = new CornerRadius(16),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                SnapsToDevicePixels = true
            };
            cardBorder.SetResourceReference(Border.BackgroundProperty, "CardBg");
            cardBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");

            cardBorder.MouseEnter += delegate
            {
                cardBorder.SetResourceReference(Border.BackgroundProperty, "CardHoverBg");
                cardBorder.SetResourceReference(Border.BorderBrushProperty, "BorderHover");
            };
            cardBorder.MouseLeave += delegate
            {
                cardBorder.SetResourceReference(Border.BackgroundProperty, "CardBg");
                cardBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSoft");
            };

            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Top Corners: Left = Screen Name ONLY | Right = Green/Red LED dot
            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleText = new TextBlock
            {
                Text = vm.ShortName,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiIcons.FreezeBrush("#E2E8F0"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(4, 0, 8, 0)
            };
            topRow.Children.Add(titleText);

            var ledBtn = new UiIcons.LedDotButton(vm.IsPoweredOn, delegate
            {
                if (PowerToggled != null) PowerToggled(key);
            });
            Grid.SetColumn(ledBtn, 1);
            topRow.Children.Add(ledBtn);
            layout.Children.Add(topRow);

            // Center Preview Bezel (click enters Focus Edit Mode)
            var previewHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 10)
            };

            // Sibling cached shadow layer decoupled from the live 30fps preview Image so WPF never re-runs
            // DropShadowEffect blur shaders on every preview frame update.
            var bezelShadow = new Border
            {
                IsHitTestVisible = false,
                CacheMode = new BitmapCache(),
                Effect = SharedCardBezelShadow
            };
            bezelShadow.SetResourceReference(Border.BackgroundProperty, "BezelBg");
            previewHost.Children.Add(bezelShadow);

            var previewImg = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(previewImg, BitmapScalingMode.Linear);

            var bezelContent = new Grid { ClipToBounds = true };
            bezelContent.Children.Add(previewImg);

            Border powerOffBadge;
            TextBlock powerOffLabel;
            Grid powerOffMask = UiIcons.CreatePowerOffMask(compact: true, out powerOffBadge, out powerOffLabel);
            bezelContent.Children.Add(powerOffMask);

            var repairBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            repairBtn.SetResourceReference(StyleProperty, "GhostPillBtn");
            bezelContent.Children.Add(repairBtn);

            var bezel = new Border
            {
                BorderThickness = new Thickness(2),
                Cursor = Cursors.Hand,
                Child = bezelContent
            };
            bezel.SetResourceReference(Border.BackgroundProperty, "BezelBg");
            bezel.SetResourceReference(Border.BorderBrushProperty, "BezelBorder");
            bezel.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.Handled) return;
                if (EditClicked != null) EditClicked(key);
            };
            bezel.MouseEnter += delegate { bezel.BorderBrush = UiIcons.FreezeBrush("#334155"); };
            bezel.MouseLeave += delegate { bezel.SetResourceReference(Border.BorderBrushProperty, "BezelBorder"); };

            previewHost.Children.Add(bezel);
            Grid.SetRow(previewHost, 1);
            layout.Children.Add(previewHost);

            cardBorder.Child = layout;

            var cv = new CardVisual
            {
                ScreenKey = key,
                Root = cardBorder,
                Title = titleText,
                LedBtn = ledBtn,
                BezelShadow = bezelShadow,
                Bezel = bezel,
                PreviewImg = previewImg,
                PowerOffMask = powerOffMask,
                PowerOffBadge = powerOffBadge,
                PowerOffLabel = powerOffLabel,
                RepairBtn = repairBtn,
                Model = vm
            };
            repairBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                e.Handled = true;
                ScreenViewModel cur = cv.Model;
                if (cur == null) return;
                if (cur.NeedsWinUsbBind)
                {
                    if (WinUsbBindClicked != null) WinUsbBindClicked(cur.ScreenKey);
                }
                else if (!string.IsNullOrEmpty(cur.VendorConflictText))
                {
                    if (ReleaseVendorClicked != null) ReleaseVendorClicked();
                }
            };
            return cv;
        }

        private static void UpdateCardBezel(CardVisual cv, double maxW, double maxH)
        {
            ScreenViewModel vm = cv.Model;
            if (vm == null) return;

            double bw, bh;
            double radius;
            if (vm.RoundMask)
            {
                double side = Math.Min(maxH, maxW);
                bw = side;
                bh = side;
                radius = side * 0.5;
            }
            else
            {
                double cw = Math.Max(1, vm.CanvasWidth);
                double ch = Math.Max(1, vm.CanvasHeight);
                double scale = Math.Min(maxW / cw, maxH / ch);
                bw = Math.Max(46.0, Math.Round(cw * scale));
                bh = Math.Max(46.0, Math.Round(ch * scale));
                radius = maxH > 180.0 ? 14 : 12;
            }

            if (cv.LastBezelW == bw && cv.LastBezelH == bh && cv.LastBezelRadius == radius && cv.LastBezelRoundMask == vm.RoundMask)
                return;

            cv.LastBezelW = bw;
            cv.LastBezelH = bh;
            cv.LastBezelRadius = radius;
            cv.LastBezelRoundMask = vm.RoundMask;

            var corner = new CornerRadius(radius);
            cv.BezelShadow.Width = bw;
            cv.BezelShadow.Height = bh;
            cv.BezelShadow.CornerRadius = corner;

            cv.Bezel.Width = bw;
            cv.Bezel.Height = bh;
            cv.Bezel.CornerRadius = corner;

            double innerW = Math.Max(1, bw - 4);
            double innerH = Math.Max(1, bh - 4);
            double innerRad = Math.Max(0, radius - 2);
            var contentGrid = cv.Bezel.Child as UIElement;
            if (contentGrid != null)
            {
                Geometry clip = vm.RoundMask
                    ? (Geometry)new EllipseGeometry(new Rect(0, 0, innerW, innerH))
                    : new RectangleGeometry(new Rect(0, 0, innerW, innerH), innerRad, innerRad);
                clip.Freeze();
                contentGrid.Clip = clip;
            }
        }

        private void SyncCardVisual(CardVisual cv, double maxW, double maxH)
        {
            ScreenViewModel vm = cv.Model;
            if (vm == null) return;

            if (!string.Equals(cv.Title.Text, vm.ShortName, StringComparison.Ordinal))
                cv.Title.Text = vm.ShortName;
            cv.LedBtn.SetPoweredOn(vm.IsPoweredOn);

            UpdateCardBezel(cv, maxW, maxH);

            if (cv.PreviewImg.Visibility != Visibility.Visible)
                cv.PreviewImg.Visibility = Visibility.Visible;
            if (vm.PreviewBitmap != null && cv.PreviewImg.Source != vm.PreviewBitmap)
                cv.PreviewImg.Source = vm.PreviewBitmap;

            bool hasRepair = false;
            if (vm.NeedsWinUsbBind)
            {
                cv.RepairBtn.Content = Loc.T("card.bindDriver");
                cv.RepairBtn.Visibility = Visibility.Visible;
                hasRepair = true;
            }
            else if (!string.IsNullOrEmpty(vm.VendorConflictText))
            {
                cv.RepairBtn.Content = Loc.T("card.releaseBusy");
                cv.RepairBtn.Visibility = Visibility.Visible;
                hasRepair = true;
            }
            else
            {
                cv.RepairBtn.Visibility = Visibility.Collapsed;
            }

            cv.PowerOffMask.Visibility = vm.IsPoweredOn ? Visibility.Collapsed : Visibility.Visible;
            cv.PowerOffBadge.Visibility = hasRepair ? Visibility.Collapsed : Visibility.Visible;
            string offText = Loc.T("tip.powerOff");
            if (!string.Equals(cv.PowerOffLabel.Text, offText, StringComparison.Ordinal))
                cv.PowerOffLabel.Text = offText;
        }
    }
}
