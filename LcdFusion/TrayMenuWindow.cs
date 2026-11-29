using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LcdFusion
{
    // Custom dark WPF popup menu for the system tray icon, matching MainWindow's Theme design system.
    internal sealed class TrayMenuWindow : Window
    {
        private const double ShadowMargin = 10.0;
        private const double ScreenEdgeGap = 6.0;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint lpPoint);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        private readonly NativePoint _anchorPx;
        private readonly List<Button> _items = new List<Button>();
        private bool _readyForDismiss;
        private bool _closing;
        private bool _actionTriggered;

        public TrayMenuWindow(ImageSource appIcon, bool isStreaming, string statusText, Action onOpen, Action onExit)
        {
            if (!GetCursorPos(out _anchorPx))
            {
                System.Drawing.Point fallback = System.Windows.Forms.Control.MousePosition;
                _anchorPx = new NativePoint { X = fallback.X, Y = fallback.Y };
            }

            Resources.MergedDictionaries.Add(Theme.Build());

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            FontFamily = new FontFamily("Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            SnapsToDevicePixels = true;

            // Hide off-screen until Loaded measures exact size and positions cleanly at the cursor.
            Left = -10000;
            Top = -10000;
            Opacity = 0;

            Content = BuildContent(appIcon, isStreaming, statusText, onOpen, onExit);

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Deactivated += OnDeactivated;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private UIElement BuildContent(ImageSource appIcon, bool isStreaming, string statusText, Action onOpen, Action onExit)
        {
            var surface = (Brush)FindResource("Surface");
            var borderBr = (Brush)FindResource("Border");
            var borderSoft = (Brush)FindResource("BorderSoft");
            var textBr = (Brush)FindResource("Text");
            var mutedBr = (Brush)FindResource("Muted");
            var greenBr = (Brush)FindResource("Green");
            var redBr = (Brush)FindResource("Red");

            var card = new Border
            {
                MinWidth = 196,
                Background = surface,
                BorderBrush = borderBr,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6),
                Margin = new Thickness(ShadowMargin),
                SnapsToDevicePixels = true,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 16,
                    ShadowDepth = 4,
                    Direction = 270,
                    Opacity = 0.55
                }
            };

            var stack = new StackPanel();

            // Branded header strip with live streaming status indicator
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(8, 5, 8, 7)
            };
            if (appIcon != null)
            {
                var iconImg = new Image
                {
                    Source = appIcon,
                    Width = 18,
                    Height = 18,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
                header.Children.Add(iconImg);
            }

            var headerText = new StackPanel
            {
                Margin = new Thickness(appIcon != null ? 9 : 0, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            headerText.Children.Add(new TextBlock
            {
                Text = "LCD Fusion",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = textBr
            });

            var statusRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 0)
            };
            statusRow.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = isStreaming ? greenBr : mutedBr,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            });
            statusRow.Children.Add(new TextBlock
            {
                Text = statusText ?? "",
                FontSize = 11,
                Foreground = mutedBr,
                VerticalAlignment = VerticalAlignment.Center
            });
            headerText.Children.Add(statusRow);
            header.Children.Add(headerText);
            stack.Children.Add(header);

            stack.Children.Add(MakeDivider(borderSoft, new Thickness(4, 1, 4, 5)));

            // Open main window item
            Button openBtn = MakeMenuItem(
                Loc.T("tray.open"),
                "M 2,3.5 C 2,2.67 2.67,2 3.5,2 H 10.5 C 11.33,2 12,2.67 12,3.5 V 10.5 C 12,11.33 11.33,12 10.5,12 H 3.5 C 2.67,12 2,11.33 2,10.5 Z M 2,5.2 H 12",
                mutedBr,
                "TrayMenuItem",
                onOpen);
            stack.Children.Add(openBtn);
            _items.Add(openBtn);

            stack.Children.Add(MakeDivider(borderSoft, new Thickness(4, 4, 4, 4)));

            // Exit item (danger accent matching BtnDanger)
            Button exitBtn = MakeMenuItem(
                Loc.T("tray.exit"),
                "M 7,2 V 7 M 3.82,4.32 A 4.5,4.5 0 1 0 10.18,4.32",
                redBr,
                "TrayMenuItemDanger",
                onExit);
            stack.Children.Add(exitBtn);
            _items.Add(exitBtn);

            card.Child = stack;
            return card;
        }

        private static Border MakeDivider(Brush brush, Thickness margin)
        {
            return new Border
            {
                Height = 1,
                Background = brush,
                Margin = margin,
                SnapsToDevicePixels = true
            };
        }

        private Button MakeMenuItem(string label, string iconPathData, Brush iconStroke, string styleKey, Action onClick)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var glyph = new Path
            {
                Data = Geometry.Parse(iconPathData),
                Stroke = iconStroke,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 14,
                Height = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 11, 0)
            };
            row.Children.Add(glyph);
            row.Children.Add(new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center
            });

            var btn = new Button
            {
                Content = row,
                Style = (Style)FindResource(styleKey)
            };
            btn.Click += delegate
            {
                if (_actionTriggered) return;
                _actionTriggered = true;
                SafeClose();
                if (onClick != null)
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Normal, onClick);
                }
            };
            return btn;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            try
            {
                long exStyle = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
                SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(exStyle | WS_EX_TOOLWINDOW));
            }
            catch { }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            PositionNearCursor();
            Opacity = 1;

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                try { SetForegroundWindow(hwnd); } catch { }
            }
            Activate();
            Focus();
            _readyForDismiss = true;
        }

        private void PositionNearCursor()
        {
            Matrix fromDevice = Matrix.Identity;
            PresentationSource src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                fromDevice = src.CompositionTarget.TransformFromDevice;
            }

            Point cursorDip = fromDevice.Transform(new Point(_anchorPx.X, _anchorPx.Y));

            System.Drawing.Rectangle workPx = System.Windows.Forms.Screen.FromPoint(
                new System.Drawing.Point(_anchorPx.X, _anchorPx.Y)).WorkingArea;
            Point workTopLeft = fromDevice.Transform(new Point(workPx.Left, workPx.Top));
            Point workBottomRight = fromDevice.Transform(new Point(workPx.Right, workPx.Bottom));

            double workLeft = workTopLeft.X;
            double workTop = workTopLeft.Y;
            double workRight = workBottomRight.X;
            double workBottom = workBottomRight.Y;

            double cardW = Math.Max(0, ActualWidth - 2 * ShadowMargin);
            double cardH = Math.Max(0, ActualHeight - 2 * ShadowMargin);

            double cardLeft = (cursorDip.X + cardW <= workRight - ScreenEdgeGap)
                ? cursorDip.X
                : cursorDip.X - cardW;
            if (cardLeft + cardW > workRight - ScreenEdgeGap) cardLeft = workRight - cardW - ScreenEdgeGap;
            if (cardLeft < workLeft + ScreenEdgeGap) cardLeft = workLeft + ScreenEdgeGap;

            double cardTop;
            if (cursorDip.Y >= workBottom)
            {
                // Cursor is on a bottom taskbar: anchor cleanly above the taskbar.
                cardTop = workBottom - cardH - ScreenEdgeGap;
            }
            else if (cursorDip.Y <= workTop)
            {
                // Cursor is on a top taskbar: anchor cleanly below the taskbar.
                cardTop = workTop + ScreenEdgeGap;
            }
            else if (cursorDip.Y - cardH >= workTop + ScreenEdgeGap)
            {
                // Cursor is inside the working area (e.g. tray overflow flyout): open upward from cursor.
                cardTop = cursorDip.Y - cardH;
            }
            else
            {
                cardTop = cursorDip.Y;
            }

            if (cardTop + cardH > workBottom - ScreenEdgeGap) cardTop = workBottom - cardH - ScreenEdgeGap;
            if (cardTop < workTop + ScreenEdgeGap) cardTop = workTop + ScreenEdgeGap;

            Left = Math.Round(cardLeft - ShadowMargin);
            Top = Math.Round(cardTop - ShadowMargin);
        }

        private void OnDeactivated(object sender, EventArgs e)
        {
            if (_readyForDismiss) SafeClose();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                SafeClose();
                return;
            }

            if (_items.Count == 0) return;

            if (e.Key == Key.Down || e.Key == Key.Up)
            {
                e.Handled = true;
                int focused = -1;
                for (int i = 0; i < _items.Count; i++)
                {
                    if (_items[i].IsKeyboardFocused) { focused = i; break; }
                }

                int next;
                if (focused < 0)
                {
                    next = e.Key == Key.Down ? 0 : _items.Count - 1;
                }
                else
                {
                    next = e.Key == Key.Down
                        ? (focused + 1) % _items.Count
                        : (focused - 1 + _items.Count) % _items.Count;
                }
                _items[next].Focus();
            }
        }

        public void SafeClose()
        {
            if (_closing) return;
            _closing = true;
            try { Close(); } catch { }
        }
    }
}
