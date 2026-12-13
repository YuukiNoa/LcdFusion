using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace LcdFusion.UI
{
    // Single-screen focused editing stage: top-left Back + Name + Resolution, enlarged interactive bezel, bottom ghost controls.
    internal sealed class FocusStageView : Grid
    {
        private static readonly DropShadowEffect SharedFocusShadow = CreateFrozenFocusShadow();

        private static DropShadowEffect CreateFrozenFocusShadow()
        {
            var eff = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 32,
                ShadowDepth = 10,
                Direction = 270,
                Opacity = 0.62
            };
            eff.Freeze();
            return eff;
        }

        private readonly Button _backBtn;
        private readonly TextBlock _titleText;
        private readonly TextBlock _resText;
        private readonly Grid _stageCenter;
        private readonly Border _bezelShadow;
        private readonly Border _bezel;
        private readonly Grid _bezelContent;
        private readonly Image _previewImg;
        private readonly Grid _powerOffMask;
        private readonly TextBlock _powerOffLabel;
        private readonly UiIcons.LedDotButton _ledBtn;
        private readonly Button _rotBtn;
        private readonly Button _circleBtn;

        private ScreenViewModel _model;
        private ContentEngine _engine;
        private bool _dragging;
        private Point _dragStartPos;
        private double _panStartX;
        private double _panStartY;
        private double _lastCenterW = 448.0;
        private double _lastCenterH = 384.0;
        private double _lastBezelW = -1;
        private double _lastBezelH = -1;
        private double _lastBezelRadius = -1;
        private bool _lastBezelRoundMask;

        public event Action BackClicked;
        public event Action<string> PowerToggled;
        public event Action<string> RotateClicked;
        public event Action<string> RoundMaskToggled;
        public event Action<string> TransformChanged;

        public FocusStageView()
        {
            Margin = new Thickness(20, 16, 20, 20);
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top-left Focus Header: ←  ScreenName  Resolution
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            _backBtn = new Button
            {
                Width = 32,
                Height = 32,
                Content = UiIcons.CreateIcon(UiIcons.ArrowLeft, 16, 2.0)
            };
            _backBtn.SetResourceReference(StyleProperty, "GhostIconBtn");
            _backBtn.Click += delegate { if (BackClicked != null) BackClicked(); };
            UiIcons.ApplyFastTooltip(_backBtn, Loc.T("tip.back"));
            header.Children.Add(_backBtn);

            _titleText = new TextBlock
            {
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiIcons.FreezeBrush("#F1F5F9"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            header.Children.Add(_titleText);

            _resText = new TextBlock
            {
                FontSize = 12,
                Foreground = UiIcons.FreezeBrush("#64748B"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 1, 0, 0)
            };
            header.Children.Add(_resText);

            Children.Add(header);

            // Center Enlarged Interactive Bezel
            _stageCenter = new Grid
            {
                Margin = new Thickness(8, 12, 8, 12)
            };

            // Sibling cached shadow decoupled from live 30fps preview Image (zero per-frame blur shader re-runs).
            _bezelShadow = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                CacheMode = new BitmapCache(),
                Effect = SharedFocusShadow
            };
            _bezelShadow.SetResourceReference(Border.BackgroundProperty, "BezelBg");
            _stageCenter.Children.Add(_bezelShadow);

            _previewImg = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(_previewImg, BitmapScalingMode.Linear);

            _bezelContent = new Grid { ClipToBounds = true };
            _bezelContent.Children.Add(_previewImg);

            Border powerOffBadge;
            _powerOffMask = UiIcons.CreatePowerOffMask(compact: false, out powerOffBadge, out _powerOffLabel);
            _bezelContent.Children.Add(_powerOffMask);

            _bezel = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(2),
                Child = _bezelContent
            };
            _bezel.SetResourceReference(Border.BackgroundProperty, "BezelBg");
            _bezel.SetResourceReference(Border.BorderBrushProperty, "BezelBorder");

            _bezel.MouseLeftButtonDown += OnBezelMouseDown;
            _bezel.MouseMove += OnBezelMouseMove;
            _bezel.MouseLeftButtonUp += OnBezelMouseUp;
            _bezel.LostMouseCapture += OnBezelLostMouseCapture;
            _bezel.MouseWheel += OnBezelMouseWheel;

            _stageCenter.Children.Add(_bezel);
            _stageCenter.SizeChanged += delegate { UpdateBezelGeometry(); };
            Grid.SetRow(_stageCenter, 1);
            Children.Add(_stageCenter);

            // Bottom Borderless Ghost Action Row: LED Dot | Rotate | Circle Mask
            var controlsRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            _ledBtn = new UiIcons.LedDotButton(true, delegate
            {
                if (_model != null && PowerToggled != null) PowerToggled(_model.ScreenKey);
            });
            _ledBtn.Width = 32;
            _ledBtn.Height = 32;
            _ledBtn.Margin = new Thickness(4, 0, 4, 0);
            controlsRow.Children.Add(_ledBtn);

            _rotBtn = new Button
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(4, 0, 4, 0),
                Content = UiIcons.CreateIcon(UiIcons.RotateCw, 15.5)
            };
            _rotBtn.SetResourceReference(StyleProperty, "GhostIconBtn");
            _rotBtn.Click += delegate
            {
                if (_model != null && RotateClicked != null) RotateClicked(_model.ScreenKey);
            };
            controlsRow.Children.Add(_rotBtn);

            _circleBtn = new Button
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(4, 0, 4, 0),
                Content = UiIcons.CreateIcon(UiIcons.CircleMask, 15.5)
            };
            _circleBtn.SetResourceReference(StyleProperty, "GhostIconBtn");
            _circleBtn.Click += delegate
            {
                if (_model != null && RoundMaskToggled != null) RoundMaskToggled(_model.ScreenKey);
            };
            controlsRow.Children.Add(_circleBtn);

            Grid.SetRow(controlsRow, 2);
            Children.Add(controlsRow);
        }

        public void Bind(ScreenViewModel model, ContentEngine engine)
        {
            CancelDrag();
            _model = model;
            _engine = engine;
            _lastBezelW = -1;
            Refresh();
        }

        public void Unbind()
        {
            CancelDrag();
            _model = null;
            _engine = null;
            _previewImg.Source = null;
        }

        private void CancelDrag()
        {
            if (_dragging)
            {
                _dragging = false;
                if (_bezel.IsMouseCaptured)
                    _bezel.ReleaseMouseCapture();
            }
        }

        public void Refresh()
        {
            if (_model == null) return;

            UiIcons.ApplyFastTooltip(_backBtn, Loc.T("tip.back"));
            _titleText.Text = _model.ShortName;
            _resText.Text = _model.ResolutionText;

            _ledBtn.SetPoweredOn(_model.IsPoweredOn);
            UiIcons.ApplyFastTooltip(_rotBtn, Loc.T("tip.rotate", _model.Rotation));
            UiIcons.ApplyFastTooltip(_circleBtn, Loc.T("tip.circleMask"));
            _circleBtn.SetResourceReference(StyleProperty, _model.RoundMask ? "GhostToggleBtn" : "GhostIconBtn");

            _previewImg.Visibility = Visibility.Visible;
            if (_previewImg.Source != _model.PreviewBitmap)
                _previewImg.Source = _model.PreviewBitmap;
            _powerOffMask.Visibility = _model.IsPoweredOn ? Visibility.Collapsed : Visibility.Visible;
            _powerOffLabel.Text = Loc.T("tip.powerOff");

            bool canPanZoom = CanTransformCurrentScene();
            _bezel.Cursor = canPanZoom ? Cursors.Hand : Cursors.Arrow;

            UpdateBezelGeometry();
        }

        public void UpdatePreviewFrame(ContentEngine engine)
        {
            if (_model == null || engine == null || !_model.IsPoweredOn) return;
            if (_model.UpdatePreviewFromEngine(engine) && _previewImg.Source != _model.PreviewBitmap)
            {
                _previewImg.Source = _model.PreviewBitmap;
            }
        }

        private void UpdateBezelGeometry()
        {
            if (_model == null) return;

            if (_stageCenter.ActualWidth > 60 && _stageCenter.ActualHeight > 60)
            {
                _lastCenterW = _stageCenter.ActualWidth;
                _lastCenterH = _stageCenter.ActualHeight;
            }
            double centerW = _stageCenter.ActualWidth > 60 ? _stageCenter.ActualWidth : _lastCenterW;
            double centerH = _stageCenter.ActualHeight > 60 ? _stageCenter.ActualHeight : _lastCenterH;
            double availW = centerW - 28;
            double availH = centerH - 24;
            double maxW = Math.Max(140, Math.Min(540, availW));
            double maxH = Math.Max(140, Math.Min(400, availH));

            double bw, bh, radius;
            if (_model.RoundMask)
            {
                double side = Math.Round(Math.Min(maxW, maxH) * 0.92);
                bw = side;
                bh = side;
                radius = side * 0.5;
            }
            else
            {
                double cw = Math.Max(1, _model.CanvasWidth);
                double ch = Math.Max(1, _model.CanvasHeight);
                double scale = Math.Min(maxW / cw, maxH / ch);
                bw = Math.Max(90, Math.Round(cw * scale));
                bh = Math.Max(90, Math.Round(ch * scale));
                radius = 16;
            }

            if (_lastBezelW == bw && _lastBezelH == bh && _lastBezelRadius == radius && _lastBezelRoundMask == _model.RoundMask)
                return;

            _lastBezelW = bw;
            _lastBezelH = bh;
            _lastBezelRadius = radius;
            _lastBezelRoundMask = _model.RoundMask;

            var corner = new CornerRadius(radius);
            _bezelShadow.Width = bw;
            _bezelShadow.Height = bh;
            _bezelShadow.CornerRadius = corner;

            _bezel.Width = bw;
            _bezel.Height = bh;
            _bezel.CornerRadius = corner;

            double innerW = Math.Max(1, bw - 4);
            double innerH = Math.Max(1, bh - 4);
            double innerRad = Math.Max(0, radius - 2);
            Geometry clip = _model.RoundMask
                ? (Geometry)new EllipseGeometry(new Rect(0, 0, innerW, innerH))
                : new RectangleGeometry(new Rect(0, 0, innerW, innerH), innerRad, innerRad);
            clip.Freeze();
            _bezelContent.Clip = clip;
        }

        private bool CanTransformCurrentScene()
        {
            if (_model == null || _engine == null || !_model.IsPoweredOn) return false;
            return _engine.GetSceneSnapshot(_model.ScreenKey).HasTransformableMedia();
        }

        private void OnBezelMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!CanTransformCurrentScene()) return;
            SceneSnapshot snap = _engine.GetSceneSnapshot(_model.ScreenKey);
            _dragging = true;
            _dragStartPos = e.GetPosition(_bezel);
            _panStartX = snap.PanX;
            _panStartY = snap.PanY;
            _bezel.Cursor = Cursors.SizeAll;
            _bezel.CaptureMouse();
            e.Handled = true;
        }

        private void OnBezelMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || _model == null || _engine == null) return;
            Point p = e.GetPosition(_bezel);
            double bw = Math.Max(1, _bezel.ActualWidth);
            double bh = Math.Max(1, _bezel.ActualHeight);
            double effW = bw;
            double effH = bh;
            if (_model.RoundMask && _model.CanvasWidth > 0 && _model.CanvasHeight > 0)
            {
                // UniformToFill maps the smaller canvas edge to the circular bezel diameter.
                double minEdge = Math.Min(_model.CanvasWidth, _model.CanvasHeight);
                effW = bw * (_model.CanvasWidth / minEdge);
                effH = bh * (_model.CanvasHeight / minEdge);
            }
            double nx = Clamp(_panStartX + (p.X - _dragStartPos.X) / effW, -0.85, 0.85);
            double ny = Clamp(_panStartY + (p.Y - _dragStartPos.Y) / effH, -0.85, 0.85);
            _engine.Edit(_model.ScreenKey, s => { s.PanX = nx; s.PanY = ny; });
            e.Handled = true;
        }

        private void OnBezelMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            if (_bezel.IsMouseCaptured)
                _bezel.ReleaseMouseCapture();
            _bezel.Cursor = CanTransformCurrentScene() ? Cursors.Hand : Cursors.Arrow;
            if (_model != null && TransformChanged != null) TransformChanged(_model.ScreenKey);
            e.Handled = true;
        }

        private void OnBezelLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            _bezel.Cursor = CanTransformCurrentScene() ? Cursors.Hand : Cursors.Arrow;
            if (_model != null && TransformChanged != null) TransformChanged(_model.ScreenKey);
        }

        private void OnBezelMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!CanTransformCurrentScene()) return;
            double step = e.Delta > 0 ? 0.08 : -0.08;
            _engine.Edit(_model.ScreenKey, s =>
            {
                double next = Math.Round((s.Scale + step) * 100.0) / 100.0;
                s.Scale = Clamp(next, 0.5, 3.0);
            });
            if (TransformChanged != null) TransformChanged(_model.ScreenKey);
            e.Handled = true;
        }

        private static double Clamp(double v, double min, double max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
