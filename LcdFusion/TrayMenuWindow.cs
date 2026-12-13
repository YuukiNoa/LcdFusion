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
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const int MDT_EFFECTIVE_DPI = 0;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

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

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePoint pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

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

        private void GetTargetMonitorDpiScale(out double scaleX, out double scaleY)
        {
            scaleX = 1.0;
            scaleY = 1.0;
            try
            {
                IntPtr hMon = MonitorFromPoint(_anchorPx, MONITOR_DEFAULTTONEAREST);
                if (hMon != IntPtr.Zero)
                {
                    uint dpiX, dpiY;
                    if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out dpiX, out dpiY) == 0 && dpiX > 0 && dpiY > 0)
                    {
                        scaleX = dpiX / 96.0;
                        scaleY = dpiY / 96.0;
                        return;
                    }
                }
            }
            catch { }

            PresentationSource src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                Matrix toDevice = src.CompositionTarget.TransformToDevice;
                if (toDevice.M11 > 0) scaleX = toDevice.M11;
                if (toDevice.M22 > 0) scaleY = toDevice.M22;
            }
        }

        private void PositionNearCursor()
        {
            double scaleX, scaleY;
            GetTargetMonitorDpiScale(out scaleX, out scaleY);

            System.Drawing.Rectangle workPx = System.Windows.Forms.Screen.FromPoint(
                new System.Drawing.Point(_anchorPx.X, _anchorPx.Y)).WorkingArea;

            double shadowPxX = ShadowMargin * scaleX;
            double shadowPxY = ShadowMargin * scaleY;
            double gapPxX = ScreenEdgeGap * scaleX;
            double gapPxY = ScreenEdgeGap * scaleY;

            double cardWPx = Math.Max(0, (ActualWidth - 2 * ShadowMargin) * scaleX);
            double cardHPx = Math.Max(0, (ActualHeight - 2 * ShadowMargin) * scaleY);

            double workLeft = workPx.Left;
            double workTop = workPx.Top;
            double workRight = workPx.Right;
            double workBottom = workPx.Bottom;

            double cardLeftPx = (_anchorPx.X + cardWPx <= workRight - gapPxX)
                ? _anchorPx.X
                : _anchorPx.X - cardWPx;
            if (cardLeftPx + cardWPx > workRight - gapPxX) cardLeftPx = workRight - cardWPx - gapPxX;
            if (cardLeftPx < workLeft + gapPxX) cardLeftPx = workLeft + gapPxX;

            double cardTopPx;
            if (_anchorPx.Y >= workBottom)
                cardTopPx = workBottom - cardHPx - gapPxY;
            else if (_anchorPx.Y <= workTop)
                cardTopPx = workTop + gapPxY;
            else if (_anchorPx.Y - cardHPx >= workTop + gapPxY)
                cardTopPx = _anchorPx.Y - cardHPx;
            else
                cardTopPx = _anchorPx.Y;

            if (cardTopPx + cardHPx > workBottom - gapPxY) cardTopPx = workBottom - cardHPx - gapPxY;
            if (cardTopPx < workTop + gapPxY) cardTopPx = workTop + gapPxY;

            int winLeftPx = (int)Math.Round(cardLeftPx - shadowPxX);
            int winTopPx = (int)Math.Round(cardTopPx - shadowPxY);

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && SetWindowPos(hwnd, IntPtr.Zero, winLeftPx, winTopPx, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE))
                return;

            Left = Math.Round(winLeftPx / scaleX);
            Top = Math.Round(winTopPx / scaleY);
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
