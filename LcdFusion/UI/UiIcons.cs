using System;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LcdFusion.UI
{
    // Central vector icon geometries (24x24 viewBox) and reusable micro-components matching the v4 UI prototype.
    internal static class UiIcons
    {
        public const string SettingsGear =
            "M12,9 A3,3 0 1,1 12,15 A3,3 0 1,1 12,9 Z " +
            "M19.4,15 A1.65,1.65 0 0,0 19.73,16.82 L19.79,16.88 A2,2 0 1,1 16.96,19.71 L16.9,19.65 " +
            "A1.65,1.65 0 0,0 15.08,19.32 A1.65,1.65 0 0,0 14.08,20.83 V21 A2,2 0 0,1 10.08,21 V20.91 " +
            "A1.65,1.65 0 0,0 9,19.4 A1.65,1.65 0 0,0 7.18,19.73 L7.12,19.79 A2,2 0 1,1 4.29,16.96 L4.35,16.9 " +
            "A1.65,1.65 0 0,0 4.68,15.08 A1.65,1.65 0 0,0 3.17,14.08 H3 A2,2 0 0,1 3,10.08 H3.09 " +
            "A1.65,1.65 0 0,0 4.6,9 A1.65,1.65 0 0,0 4.27,7.18 L4.21,7.12 A2,2 0 1,1 7.04,4.29 L7.1,4.35 " +
            "A1.65,1.65 0 0,0 8.92,4.68 H9 A1.65,1.65 0 0,0 10,3.17 V3 A2,2 0 0,1 14,3 V3.09 " +
            "A1.65,1.65 0 0,0 15,4.6 A1.65,1.65 0 0,0 16.82,4.27 L16.88,4.21 A2,2 0 1,1 19.71,7.04 L19.65,7.1 " +
            "A1.65,1.65 0 0,0 19.32,8.92 V9 A1.65,1.65 0 0,0 20.83,10 H21 A2,2 0 0,1 21,14 H20.91 " +
            "A1.65,1.65 0 0,0 19.4,15 Z";

        public const string RotateCw =
            "M21,12 A9,9 0 1,1 12,3 C14.52,3 16.93,4.74 18.74,5.74 L21,8 M21,3 V8 H16";

        public const string EditPen =
            "M17,3 A2.85,2.85 0 1,1 21,7 L7.5,20.5 L2,22 L3.5,16.5 Z";

        public const string ArrowLeft =
            "M19,12 H5 M12,19 L5,12 L12,5";

        public const string CircleMask =
            "M12,4 A8,8 0 1,1 11.999,4 Z";

        public const string ResetCcw =
            "M3,12 A9,9 0 1,0 12,3 C9.48,3 7.07,4 5.26,5.74 L3,8 M3,3 V8 H8";

        public const string Sun =
            "M12,8 A4,4 0 1,1 11.999,8 Z M12,2 V4 M12,20 V22 M4.93,4.93 L6.34,6.34 M17.66,17.66 L19.07,19.07 M2,12 H4 M20,12 H22 M6.34,17.66 L4.93,19.07 M19.07,4.93 L17.66,6.34";

        public const string Plus =
            "M12,5 V19 M5,12 H19";

        public const string CloseX =
            "M6,6 L18,18 M18,6 L6,18";

        public const string MonitorEmpty =
            "M3,5 C3,3.9 3.9,3 5,3 H19 C20.1,3 21,3.9 21,5 V15 C21,16.1 20.1,17 19,17 H5 C3.9,17 3,16.1 3,15 Z M8,21 H16 M12,17 V21";

        public const string Power =
            "M18.36,6.64 A9,9 0 1,1 5.64,6.64 M12,2 V12";

        private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache =
            new ConcurrentDictionary<string, SolidColorBrush>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Geometry> GeometryCache =
            new ConcurrentDictionary<string, Geometry>(StringComparer.Ordinal);

        private static readonly SolidColorBrush PowerOffScrimBrush = FreezeBrush("#AD060912");
        private static readonly SolidColorBrush PowerOffPillBgBrush = FreezeBrush("#CC0B101C");
        private static readonly SolidColorBrush PowerOffPillBorderBrush = FreezeBrush("#2A94A3B8");
        private static readonly SolidColorBrush PowerOffIconBrush = FreezeBrush("#94A3B8");
        private static readonly SolidColorBrush PowerOffTextBrush = FreezeBrush("#CBD5E1");

        private static readonly SolidColorBrush LedOnBrush = FreezeBrush("#34D399");
        private static readonly RadialGradientBrush LedOnHaloBrush = CreateLedHaloBrush("#34D399", 0.65);
        private static readonly RadialGradientBrush LedOffHaloBrush = CreateLedHaloBrush("#EF4444", 0.48);

        private static RadialGradientBrush CreateLedHaloBrush(string hex, double haloOpacity)
        {
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };
            brush.GradientStops.Add(new GradientStop(c, 0.0));
            brush.GradientStops.Add(new GradientStop(c, 0.44));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(255 * haloOpacity), c.R, c.G, c.B), 0.54));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1.0));
            brush.Freeze();
            return brush;
        }

        private static Geometry ParseCachedGeometry(string pathData)
        {
            return GeometryCache.GetOrAdd(pathData, delegate(string key)
            {
                Geometry g = Geometry.Parse(key);
                if (g.CanFreeze) g.Freeze();
                return g;
            });
        }

        public static UIElement CreateIcon(string pathData, double size = 15, double strokeThickness = 1.8, Brush fixedStroke = null)
        {
            var path = new Path
            {
                Data = ParseCachedGeometry(pathData),
                StrokeThickness = strokeThickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                SnapsToDevicePixels = false
            };

            if (fixedStroke != null)
            {
                path.Stroke = fixedStroke;
            }
            else
            {
                path.SetBinding(Shape.StrokeProperty, new Binding
                {
                    Path = new PropertyPath(TextElement.ForegroundProperty),
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ContentPresenter), 1)
                });
            }

            var canvas = new Canvas
            {
                Width = 24,
                Height = 24,
                Background = Brushes.Transparent
            };
            canvas.Children.Add(path);

            return new Viewbox
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Child = canvas,
                IsHitTestVisible = false
            };
        }

        // Matches the prototype's 20x20 rounded top-bar logo badge.
        public static UIElement CreateAppLogo()
        {
            var canvas = new Canvas { Width = 16, Height = 16 };
            var screenRect = new Rectangle
            {
                Width = 12,
                Height = 8,
                RadiusX = 1.8,
                RadiusY = 1.8,
                Stroke = FreezeBrush("#759DFF"),
                StrokeThickness = 1.6
            };
            Canvas.SetLeft(screenRect, 2);
            Canvas.SetTop(screenRect, 2.5);
            canvas.Children.Add(screenRect);

            var stand = new Path
            {
                Data = ParseCachedGeometry("M5.5,13.5 H10.5"),
                Stroke = LedOnBrush,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            canvas.Children.Add(stand);

            return new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(5),
                Background = FreezeBrush("#295E8BFF"),
                Child = new Viewbox
                {
                    Width = 12,
                    Height = 12,
                    Child = canvas
                }
            };
        }

        public static void ApplyFastTooltip(FrameworkElement element, string text)
        {
            if (element == null) return;
            ToolTipService.SetInitialShowDelay(element, 120);
            ToolTipService.SetBetweenShowDelay(element, 80);
            ToolTipService.SetShowDuration(element, 6000);
            element.ToolTip = string.IsNullOrEmpty(text) ? null : text;
        }

        // Shader-free glowing LED dot using a frozen RadialGradientBrush (replaces GPU DropShadowEffect).
        public static Ellipse CreateStaticStatusDot(bool ok)
        {
            return new Ellipse
            {
                Width = 16,
                Height = 16,
                Fill = ok ? LedOnHaloBrush : LedOffHaloBrush,
                Opacity = ok ? 1.0 : 0.88
            };
        }

        public static Grid CreatePowerOffMask(bool compact, out Border badge, out TextBlock label)
        {
            var icon = CreateIcon(Power, compact ? 13 : 15, 1.9, PowerOffIconBrush);
            label = new TextBlock
            {
                Text = Loc.T("tip.powerOff"),
                FontSize = compact ? 11 : 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PowerOffTextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(compact ? 5 : 6, 0, 0, 0)
            };

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(icon);
            row.Children.Add(label);

            badge = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(999),
                Background = PowerOffPillBgBrush,
                BorderBrush = PowerOffPillBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = compact ? new Thickness(10, 5, 11, 5) : new Thickness(14, 7, 15, 7),
                Child = row
            };

            var mask = new Grid
            {
                Background = PowerOffScrimBrush,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            mask.Children.Add(badge);
            return mask;
        }

        public static SolidColorBrush FreezeBrush(string hex)
        {
            return BrushCache.GetOrAdd(hex, delegate(string key)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(key));
                b.Freeze();
                return b;
            });
        }

        // Interactive glowing green/red LED dot with a 28x28 borderless hit target (shader-free RadialGradientBrush).
        public sealed class LedDotButton : Button
        {
            private readonly Ellipse _dot;
            private bool _initialized;
            private bool _isPoweredOn;
            private string _lastTooltipLang;

            public LedDotButton(bool initialOn, Action onClick = null)
            {
                _dot = new Ellipse
                {
                    Width = 16,
                    Height = 16
                };
                Content = _dot;
                SetResourceReference(StyleProperty, "LedDotBtn");
                SetPoweredOn(initialOn);

                if (onClick != null)
                {
                    Click += delegate(object s, RoutedEventArgs e)
                    {
                        e.Handled = true;
                        onClick();
                    };
                }
            }

            public bool IsPoweredOn
            {
                get { return _isPoweredOn; }
                set { SetPoweredOn(value); }
            }

            public void SetPoweredOn(bool on)
            {
                string lang = Loc.Lang;
                if (_initialized && _isPoweredOn == on && string.Equals(_lastTooltipLang, lang, StringComparison.Ordinal))
                    return;

                _initialized = true;
                _isPoweredOn = on;
                _lastTooltipLang = lang;
                _dot.Fill = on ? LedOnHaloBrush : LedOffHaloBrush;
                _dot.Opacity = on ? 1.0 : 0.88;
                ApplyFastTooltip(this, on ? Loc.T("tip.powerOn") : Loc.T("tip.powerOff"));
            }
        }
    }
}
