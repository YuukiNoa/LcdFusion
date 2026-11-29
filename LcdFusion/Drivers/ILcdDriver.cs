using System;
using System.Collections.Generic;
using System.Drawing;

namespace LcdFusion.Drivers
{
    internal enum DriverTransportKind
    {
        WinUsb,
        LibUsb,
        Hid,
        Serial,
        HybridBulkHid
    }

    internal enum FrameInputFormat
    {
        Bgra32,
        GdiBitmap
    }

    internal static class ScreenKeys
    {
        public const string Valkyrie = "valkyrie";
        public const string BoWei = "bowei";
        public const string Thermalright = "thermalright";

        public static string FromLegacy(ScreenId id)
        {
            switch (id)
            {
                case ScreenId.BoWei: return BoWei;
                case ScreenId.Thermalright: return Thermalright;
                default: return Valkyrie;
            }
        }

        public static bool TryToLegacy(string key, out ScreenId id)
        {
            if (string.Equals(key, Valkyrie, StringComparison.OrdinalIgnoreCase))
            {
                id = ScreenId.Valkyrie;
                return true;
            }
            if (string.Equals(key, BoWei, StringComparison.OrdinalIgnoreCase))
            {
                id = ScreenId.BoWei;
                return true;
            }
            if (string.Equals(key, Thermalright, StringComparison.OrdinalIgnoreCase))
            {
                id = ScreenId.Thermalright;
                return true;
            }
            id = ScreenId.Valkyrie;
            return false;
        }
    }

    internal sealed class DriverCapabilities
    {
        public bool SupportsHardwareBrightness;
        public bool SupportsSoftwareBrightness = true;
        public bool SupportsHardwareRotation;
        public bool SupportsPartialUpdates;
        public bool SupportsPanelSelection;
        public bool SupportsScreenOff;
        public bool SupportsInAppWinUsbBind;
        public bool IsExperimental;
        public int DefaultFps = 25;
        public int StreamIntervalMs = 40;
        public FrameInputFormat PreferredInput = FrameInputFormat.Bgra32;

        public bool SupportsAnyBrightness
        {
            get { return SupportsHardwareBrightness || SupportsSoftwareBrightness; }
        }
    }

    internal interface ILcdDriver : IDisposable
    {
        string ScreenKey { get; }
        string ProtocolId { get; }
        string DisplayName { get; }
        string SerialNumber { get; }
        int NativeWidth { get; }
        int NativeHeight { get; }
        DriverCapabilities Capabilities { get; }

        bool IsConnected { get; }
        int Brightness { get; }
        void SetBrightness(int percent);
        DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null);
        DirectSendResult PushBitmap(Bitmap bmp);
        void ScreenOff();
        void Stop();
    }

    internal sealed class DetectedHardwareCandidate
    {
        public string PnpDeviceId = "";
        public string WindowsName = "";
        public string PortName = "";
        public string UsbSerial = "";
        public string ProductString = "";
        public ushort Vid;
        public ushort Pid;
        public uint ConfigManagerErrorCode;
        public bool IsSerialPort;
        public bool IsHid;
    }

    internal sealed class DriverRegistration
    {
        public string ScreenKey = "";
        public string ProtocolId = "";
        public string Label = "";
        public string HardwareId = "";
        public string InstanceId = "";
        public string WindowsName = "";
        public string PortName = "";
        public string UsbSerial = "";
        public uint ErrorCode;
        public bool NeedsWinUsbBind;
        public bool IsExperimental;
        public LcdProduct Product;
        public Func<ILcdDriver> CreateDriver;
    }

    internal interface ILcdDriverFactory
    {
        string ProtocolId { get; }
        IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates);
    }

    // Mockable transport abstractions for clean-room drivers and unit tests.
    internal interface IUsbBulkTransport : IDisposable
    {
        bool IsOpen { get; }
        void WriteBulk(byte endpointOut, byte[] buffer, int offset, int length, int timeoutMs = 5000);
        int ReadBulk(byte endpointIn, byte[] buffer, int offset, int length, int timeoutMs = 5000);
        void WriteZeroLengthPacket(byte endpointOut, int timeoutMs = 2000);
        int ControlTransfer(byte requestType, byte request, ushort value, ushort index, byte[] buffer, int length, int timeoutMs = 2000);
    }

    internal interface IHidTransport : IDisposable
    {
        bool IsOpen { get; }
        int OutputReportLength { get; }
        int InputReportLength { get; }
        void WriteReport(byte[] payload, int offset, int length, int timeoutMs = 2000);
        int ReadReport(byte[] buffer, int offset, int length, int timeoutMs = 2000);
        void SetFeature(byte[] report, int length);
        int GetFeature(byte[] buffer, int length);
    }

    internal interface ISerialTransport : IDisposable
    {
        bool IsOpen { get; }
        string PortName { get; }
        void Open(int baudRate, bool rtsCts, int readTimeoutMs = 2000, int writeTimeoutMs = 5000);
        void Write(byte[] buffer, int offset, int length);
        int Read(byte[] buffer, int offset, int length, int timeoutMs = 2000);
        void DiscardInBuffer();
        void Close();
    }
}
