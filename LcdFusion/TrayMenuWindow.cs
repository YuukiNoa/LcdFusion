using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using LcdFusion.UI;

namespace LcdFusion
{
    internal sealed class TrayScreenItem
    {
        public string ScreenKey = "";
        public string ShortName = "";
        public bool IsPoweredOn;
    }

    // Minimalist dark WPF popup menu for the system tray icon:
    // Connected screens (ShortName + in-place green/red LED dot toggle) | Divider | Open main window | Exit.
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

        public TrayMenuWindow(
            IReadOnlyList<TrayScreenItem> screens,
            Func<string, bool> onToggleScreenPower,
            Action onOpen,
            Action onExit)
        {
            if (!GetCursorPos(out _anchorPx))
            {
                System.Drawing.Point fallback = System.Windows.Forms.Control.MousePosition;
                _anchorPx = new NativePoint { X = fallback.X, Y = fallback.Y };
            }

            if (Application.Current == null || Application.Current.Resources.MergedDictionaries.Count == 0)
                Resources.MergedDictionaries.Add(Theme.Shared);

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

            Left = -10000;
            Top = -10000;
            Opacity = 0;

            Content = BuildContent(screens, onToggleScreenPower, onOpen, onExit);

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Deactivated += OnDeactivated;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private UIElement BuildContent(
            IReadOnlyList<TrayScreenItem> screens,
            Func<string, bool> onToggleScreenPower,
            Action onOpen,
            Action onExit)
        {
            var card = new Border
            {
                MinWidth = 192,
                Background = UiIcons.FreezeBrush("#F50D1119"),
                BorderBrush = UiIcons.FreezeBrush("#1AFFFFFF"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(7),
                Margin = new Thickness(ShadowMargin),
                SnapsToDevicePixels = true,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 20,
                    ShadowDepth = 6,
                    Direction = 270,
                    Opacity = 0.60
                }
            };

            var stack = new StackPanel();

            // Connected screens with in-place green/red LED toggle dots (does NOT dismiss the menu)
            if (screens != null && screens.Count > 0)
            {
                for (int i = 0; i < screens.Count; i++)
                {
                    TrayScreenItem item = screens[i];
                    stack.Children.Add(BuildScreenRow(item, onToggleScreenPower));
                }
            }
            else
            {
                stack.Children.Add(new TextBlock
                {
                    Text = Loc.T("tray.noScreens"),
                    FontSize = 11.5,
                    Foreground = UiIcons.FreezeBrush("#64748B"),
                    Margin = new Thickness(10, 6, 10, 6)
                });
            }

            stack.Children.Add(new Border
            {
                Height = 1,
                Background = UiIcons.FreezeBrush("#12FFFFFF"),
                Margin = new Thickness(4, 5, 4, 5),
                SnapsToDevicePixels = true
            });

            Button openBtn = MakeMenuItem(Loc.T("tray.openMain"), "TrayMenuItem", onOpen);
            stack.Children.Add(openBtn);
            _items.Add(openBtn);

            Button exitBtn = MakeMenuItem(Loc.T("tray.exit"), "TrayMenuItemDanger", onExit);
            stack.Children.Add(exitBtn);
            _items.Add(exitBtn);

            card.Child = stack;
            return card;
        }

        private static UIElement BuildScreenRow(TrayScreenItem item, Func<string, bool> onToggleScreenPower)
        {
            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                Padding = new Thickness(10, 2, 4, 2),
                Cursor = Cursors.Hand
            };
            rowBorder.MouseEnter += delegate { rowBorder.Background = UiIcons.FreezeBrush("#0EFFFFFF"); };
            rowBorder.MouseLeave += delegate { rowBorder.Background = Brushes.Transparent; };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            grid.Children.Add(new TextBlock
            {
                Text = item.ShortName,
                FontSize = 12,
                Foreground = UiIcons.FreezeBrush("#E2E8F0"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0)
            });

            UiIcons.LedDotButton dot = null;
            string key = item.ScreenKey;
            Action toggle = delegate
            {
                if (onToggleScreenPower != null)
                {
                    bool nextOn = onToggleScreenPower(key);
                    item.IsPoweredOn = nextOn;
                    dot.SetPoweredOn(nextOn);
                }
            };

            dot = new UiIcons.LedDotButton(item.IsPoweredOn, toggle);
            Grid.SetColumn(dot, 1);
            grid.Children.Add(dot);

            rowBorder.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.Handled) return;
                e.Handled = true;
                toggle();
            };

            rowBorder.Child = grid;
            return rowBorder;
        }

        private Button MakeMenuItem(string label, string styleKey, Action onClick)
        {
            var btn = new Button
            {
                Content = label,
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
                fromDevice = src.CompositionTarget.TransformFromDevice;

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
                cardTop = workBottom - cardH - ScreenEdgeGap;
            else if (cursorDip.Y <= workTop)
                cardTop = workTop + ScreenEdgeGap;
            else if (cursorDip.Y - cardH >= workTop + ScreenEdgeGap)
                cardTop = cursorDip.Y - cardH;
            else
                cardTop = cursorDip.Y;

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

                int next = focused < 0
                    ? (e.Key == Key.Down ? 0 : _items.Count - 1)
                    : (e.Key == Key.Down ? (focused + 1) % _items.Count : (focused - 1 + _items.Count) % _items.Count);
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
