using System;
using System.Drawing;

namespace LcdFusion.Drivers
{
    internal sealed class ValkyrieLegacyDriver : ILcdDriver
    {
        private readonly DriverCapabilities _caps = new DriverCapabilities
        {
            SupportsHardwareBrightness = false,
            SupportsSoftwareBrightness = false,
            SupportsHardwareRotation = false,
            SupportsPartialUpdates = false,
            SupportsPanelSelection = true,
            SupportsScreenOff = false,
            SupportsInAppWinUsbBind = false,
            IsExperimental = false,
            DefaultFps = 25,
            StreamIntervalMs = 40,
            PreferredInput = FrameInputFormat.Bgra32
        };

        public string ScreenKey { get { return ScreenKeys.Valkyrie; } }
        public string ProtocolId { get { return "valkyrie-hid-uyvy"; } }
        public string DisplayName { get { return "Valkyrie"; } }
        public string SerialNumber { get { return ValkyrieDirectService.DetectedSerial ?? ""; } }
        public int NativeWidth { get { return ValkyrieDirectService.Width; } }
        public int NativeHeight { get { return ValkyrieDirectService.Height; } }
        public DriverCapabilities Capabilities { get { return _caps; } }
        public bool IsConnected { get { return true; } }
        public int Brightness { get { return 100; } }

        public void SetBrightness(int percent) { }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            return ValkyrieDirectService.ShowBgra(bgra, width, height);
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            return new DirectSendResult(false, "Use PushBgra for Valkyrie.");
        }

        public void ScreenOff() { }
        public void Stop() { ValkyrieDirectService.Stop(); }
        public void Dispose() { Stop(); }
    }

    internal sealed class BoWeiLegacyDriver : ILcdDriver
    {
        private readonly DriverCapabilities _caps = new DriverCapabilities
        {
            SupportsHardwareBrightness = false,
            SupportsSoftwareBrightness = true,
            SupportsHardwareRotation = false,
            SupportsPartialUpdates = false,
            SupportsPanelSelection = false,
            SupportsScreenOff = false,
            SupportsInAppWinUsbBind = false,
            IsExperimental = false,
            DefaultFps = 30,
            StreamIntervalMs = 33,
            PreferredInput = FrameInputFormat.Bgra32
        };

        public string ScreenKey { get { return ScreenKeys.BoWei; } }
        public string ProtocolId { get { return "bowei-winusb-rgb565"; } }
        public string DisplayName { get { return "BoWei"; } }
        public string SerialNumber { get { return BoWeiDirectService.DetectedSerial ?? ""; } }
        public int NativeWidth { get { return BoWeiDirectService.Width; } }
        public int NativeHeight { get { return BoWeiDirectService.Height; } }
        public DriverCapabilities Capabilities { get { return _caps; } }
        public bool IsConnected { get { return BoWeiDirectService.IsDevicePresent(); } }
        public int Brightness { get { return BoWeiDirectService.Brightness; } }

        public void SetBrightness(int percent) { BoWeiDirectService.SetBrightness(percent); }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            return BoWeiDirectService.ShowBgra(bgra, width, height);
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            return new DirectSendResult(false, "Use PushBgra for BoWei.");
        }

        public void ScreenOff() { }
        public void Stop() { BoWeiDirectService.Stop(); }
        public void Dispose() { Stop(); }
    }

    internal sealed class ThermalrightLegacyDriver : ILcdDriver
    {
        private readonly DriverCapabilities _caps = new DriverCapabilities
        {
            SupportsHardwareBrightness = false,
            SupportsSoftwareBrightness = false,
            SupportsHardwareRotation = false,
            SupportsPartialUpdates = false,
            SupportsPanelSelection = false,
            SupportsScreenOff = false,
            SupportsInAppWinUsbBind = false,
            IsExperimental = false,
            DefaultFps = 10,
            StreamIntervalMs = 150,
            PreferredInput = FrameInputFormat.GdiBitmap
        };

        public string ScreenKey { get { return ScreenKeys.Thermalright; } }
        public string ProtocolId { get { return "thermalright-winusb-jpeg"; } }
        public string DisplayName { get { return "Thermalright"; } }
        public string SerialNumber { get { return ""; } }
        public int NativeWidth { get { return ThermalrightDirectService.CanvasWidth; } }
        public int NativeHeight { get { return ThermalrightDirectService.CanvasHeight; } }
        public DriverCapabilities Capabilities { get { return _caps; } }
        public bool IsConnected { get { return true; } }
        public int Brightness { get { return 100; } }

        public void SetBrightness(int percent) { }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            return new DirectSendResult(false, "Use PushBitmap for Thermalright.");
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            return ThermalrightDirectService.ShowBitmap(bmp);
        }

        public void ScreenOff() { }
        public void Stop() { ThermalrightDirectService.Stop(); }
        public void Dispose() { Stop(); }
    }
}
