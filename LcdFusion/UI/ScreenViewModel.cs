using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LcdFusion.Drivers;

namespace LcdFusion.UI
{
    // Unified UI representation for any connected LCD screen (legacy or dynamic ILcdDriver).
    internal sealed class ScreenViewModel
    {
        public string ScreenKey = "";
        public string ShortName = "";
        public string HardwareId = "";
        public int CanvasWidth = 480;
        public int CanvasHeight = 480;
        public bool IsPoweredOn = true;
        public int Rotation;
        public bool RoundMask;
        public bool SupportsBrightness;
        public int Brightness = 100;
        public bool NeedsWinUsbBind;
        public string VendorConflictText = "";
        public bool IsLegacy;
        public bool IsValkyrie;

        public WriteableBitmap PreviewBitmap;
        public long LastPreviewSeq;

        public string ResolutionText
        {
            get { return CanvasWidth + "×" + CanvasHeight; }
        }

        public static string DeriveShortName(DeviceInfo dev, ILcdDriver driver)
        {
            if (dev == null) return "LCD";
            if (string.Equals(dev.ScreenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) return "BoWei";
            if (string.Equals(dev.ScreenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase)) return "Valkyrie";
            if (string.Equals(dev.ScreenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase)) return "Thermalright";

            string raw = (driver != null && !string.IsNullOrWhiteSpace(driver.DisplayName))
                ? driver.DisplayName
                : (!string.IsNullOrWhiteSpace(dev.Label) ? dev.Label : dev.ScreenKey);

            // Trim trailing resolution/interface parentheticals like " (1920x462)" or " [COM3]"
            int paren = raw.IndexOf('(');
            if (paren > 2) raw = raw.Substring(0, paren).Trim();
            int bracket = raw.IndexOf('[');
            if (bracket > 2) raw = raw.Substring(0, bracket).Trim();

            if (raw.Length > 20) raw = raw.Substring(0, 20).Trim();
            return string.IsNullOrEmpty(raw) ? dev.ScreenKey : raw;
        }

        public static bool ComputeSupportsBrightness(string screenKey, ILcdDriver driver)
        {
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase))
                return true;
            return driver != null && driver.Capabilities != null && driver.Capabilities.SupportsHardwareBrightness;
        }

        public bool UpdatePreviewFromEngine(ContentEngine engine)
        {
            if (engine == null || string.IsNullOrEmpty(ScreenKey)) return false;
            return engine.TryConsumePreview(ScreenKey, ref LastPreviewSeq, CopyBgraFrame);
        }

        private void CopyBgraFrame(byte[] bgra, int w, int h, int stride)
        {
            if (bgra == null || w <= 0 || h <= 0) return;
            if (PreviewBitmap == null || PreviewBitmap.PixelWidth != w || PreviewBitmap.PixelHeight != h)
            {
                PreviewBitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            }
            PreviewBitmap.WritePixels(new Int32Rect(0, 0, w, h), bgra, stride, 0);
        }
    }
}
