using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using LcdFusion.Drivers;

namespace LcdFusion
{
    internal sealed partial class MainWindow
    {
        private readonly List<DeviceInfo> _detectedDynamicScreens = new List<DeviceInfo>();
        private readonly Dictionary<string, Button> _dynamicScreenTabs = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase);
        private string _activeDynamicKey = "";

        private static bool DynamicScreenListEquals(List<DeviceInfo> a, List<DeviceInfo> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!string.Equals(a[i].ScreenKey, b[i].ScreenKey, StringComparison.OrdinalIgnoreCase) ||
                    a[i].NeedsWinUsbBind != b[i].NeedsWinUsbBind)
                    return false;
            return true;
        }

        private static bool ContainsDynamicKey(List<DeviceInfo> list, string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].ScreenKey, key, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private DeviceInfo FindActiveDynamicDevice()
        {
            if (string.IsNullOrEmpty(_activeDynamicKey)) return null;
            for (int i = 0; i < _detectedDynamicScreens.Count; i++)
                if (string.Equals(_detectedDynamicScreens[i].ScreenKey, _activeDynamicKey, StringComparison.OrdinalIgnoreCase))
                    return _detectedDynamicScreens[i];
            return null;
        }

        private void AppendDynamicScreenTabs()
        {
            _dynamicScreenTabs.Clear();
            for (int i = 0; i < _detectedDynamicScreens.Count; i++)
            {
                DeviceInfo dev = _detectedDynamicScreens[i];
                string key = dev.ScreenKey;
                string label = dev.Label;
                if (dev.IsExperimental) label += " *";

                var btn = new Button
                {
                    Content = label,
                    MinWidth = 108,
                    Style = (Style)FindResource("SegBtn")
                };
                btn.Click += delegate
                {
                    _activeDynamicKey = key;
                    _sel = -1;
                    _lastPreviewSeq = 0;
                    _engine.SetPreviewTarget(key);
                    foreach (KeyValuePair<ScreenId, Button> kv in _screenTabs)
                        StyleTab(kv.Value, false);
                    StyleDynamicTabs();
                    ApplyPreviewAspect();
                    RebuildEditor();
                };
                _dynamicScreenTabs[key] = btn;
                _screenTabsPanel.Children.Add(btn);
            }
        }

        private void StyleDynamicTabs()
        {
            foreach (KeyValuePair<string, Button> kv in _dynamicScreenTabs)
                StyleTab(kv.Value, _hasActiveScreen && string.Equals(kv.Key, _activeDynamicKey, StringComparison.OrdinalIgnoreCase));
        }

        private bool TryRebuildDynamicEditor()
        {
            DeviceInfo dev = FindActiveDynamicDevice();
            if (dev == null) return false;

            string key = dev.ScreenKey;
            ILcdDriver driver = _engine.GetDriver(key);
            LcdScene scene = _engine.Scene(key);

            var target = new CheckBox
            {
                Content = Loc.T("tgt.stream"),
                IsChecked = _engine.GetTarget(key),
                Foreground = TextBr,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold
            };
            target.Checked += delegate { _engine.SetTarget(key, true); MarkProfileDirty(); };
            target.Unchecked += delegate { _engine.SetTarget(key, false); MarkProfileDirty(); };
            _editorPanel.Children.Add(target);

            if (dev.NeedsWinUsbBind)
            {
                var bindBtn = Chip("Bind WinUSB Driver (In-Box)", delegate
                {
                    string msg;
                    bool ok = Drivers.Common.WinUsbBinder.TryBindWinUsb(dev.HardwareId, out msg);
                    MessageBox.Show(msg, "LcdFusion", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
                    RefreshStatus();
                }, true);
                bindBtn.Margin = new Thickness(0, 10, 0, 0);
                _editorPanel.Children.Add(bindBtn);
            }

            if (driver != null && driver.Capabilities != null && driver.Capabilities.SupportsAnyBrightness)
            {
                int currentBr = driver.Brightness;
                var brHeader = new TextBlock
                {
                    Text = "Brightness: " + currentBr + "%",
                    Foreground = MutedBr,
                    FontSize = 12,
                    Margin = new Thickness(2, 12, 0, 4)
                };
                var slider = new Slider
                {
                    Minimum = 5,
                    Maximum = 100,
                    Value = Math.Max(5, Math.Min(100, currentBr)),
                    IsSnapToTickEnabled = true,
                    TickFrequency = 1
                };
                slider.ValueChanged += delegate
                {
                    int v = (int)Math.Round(slider.Value);
                    brHeader.Text = "Brightness: " + v + "%";
                    driver.SetBrightness(v);
                    AppSettings s = ProfileService.LoadSettings();
                    s.SetBrightness(key, v);
                    ProfileService.SaveSettings(s);
                };
                _editorPanel.Children.Add(brHeader);
                _editorPanel.Children.Add(slider);
            }

            // Orientation selector (0 / 90 / 180 / 270)
            int curRot = _engine.EffectiveRotation(key);
            var rotRow = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            int[] angles = { 0, 90, 180, 270 };
            for (int i = 0; i < angles.Length; i++)
            {
                int deg = angles[i];
                rotRow.Children.Add(Chip(deg + "°", delegate
                {
                    _engine.SetScreenRotation(key, deg);
                    AppSettings s = ProfileService.LoadSettings();
                    s.SetRotation(key, deg);
                    ProfileService.SaveSettings(s);
                    ApplyPreviewAspect();
                    RebuildEditor();
                }, curRot == deg));
            }
            _editorPanel.Children.Add(rotRow);

            // Background selector
            _editorPanel.Children.Add(SectionLabel(Loc.T("sec.background"), 18));
            var bgRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            bgRow.Children.Add(Chip(Loc.T("bg.image"), delegate { PickDynamicMedia(key, false); }, scene.Background == BackgroundKind.Image));
            bgRow.Children.Add(Chip("GIF", delegate { PickDynamicMedia(key, true); }, scene.Background == BackgroundKind.Gif));
            bgRow.Children.Add(Chip(Loc.T("bg.none"), delegate { _engine.SetBackgroundKind(key, BackgroundKind.None); MarkProfileDirty(); RebuildEditor(); }, scene.Background == BackgroundKind.None));
            _editorPanel.Children.Add(bgRow);

            return true;
        }

        private void PickDynamicMedia(string screenKey, bool gif)
        {
            var dlg = new OpenFileDialog
            {
                Filter = gif ? "GIF (*.gif)|*.gif" : "Images (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp"
            };
            if (dlg.ShowDialog() == true)
            {
                if (gif) _engine.LoadGif(screenKey, dlg.FileName);
                else _engine.LoadImage(screenKey, dlg.FileName);
                MarkProfileDirty();
                RebuildEditor();
            }
        }
    }
}
