using System;
using System.Drawing;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Serial
{
    /// <summary>
    /// Shared base class for partial-update RGB565 USB Serial (CDC/VCP) LCD panels.
    /// </summary>
    internal abstract class SerialPanelBase : ILcdDriver
    {
        protected readonly object Sync = new object();
        protected readonly DirtyRegionTracker DirtyTracker = new DirtyRegionTracker();
        private readonly Func<ISerialTransport> _transportFactory;
        private byte[] _brightnessBuf;
        protected ISerialTransport Port;
        protected int CurrentBrightness = 100;
        protected bool Initialized;
        protected bool Disposed;

        protected SerialPanelBase(
            string screenKey,
            string protocolId,
            string displayName,
            string portName,
            string serialNumber,
            int width,
            int height,
            DriverCapabilities capabilities,
            Func<ISerialTransport> transportFactory = null)
        {
            ScreenKey = screenKey;
            ProtocolId = protocolId;
            DisplayName = displayName;
            PortName = portName ?? "";
            SerialNumber = serialNumber ?? "";
            NativeWidth = width;
            NativeHeight = height;
            Capabilities = capabilities;
            _transportFactory = transportFactory ?? (() => new SerialPortTransport(PortName));
        }

        public string ScreenKey { get; }
        public string ProtocolId { get; }
        public string DisplayName { get; }
        public string PortName { get; }
        public string SerialNumber { get; }
        public int NativeWidth { get; protected set; }
        public int NativeHeight { get; protected set; }
        public DriverCapabilities Capabilities { get; }
        public bool IsConnected
        {
            get
            {
                ISerialTransport p = Port;
                return !Disposed && p != null && p.IsOpen;
            }
        }
        public int Brightness { get { return CurrentBrightness; } }

        protected virtual int BaudRate { get { return 115200; } }
        protected virtual bool UseRtsCts { get { return true; } }

        protected abstract void OnInitialize(ISerialTransport port);
        protected abstract void OnSetHardwareBrightness(ISerialTransport port, int percent);
        protected abstract void OnSendRegion(ISerialTransport port, byte[] bgra, int width, int height, Rectangle region);
        protected virtual void OnScreenOff(ISerialTransport port) { }

        public void SetBrightness(int percent)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            lock (Sync)
            {
                CurrentBrightness = clamped;
                if (Capabilities.SupportsHardwareBrightness && Port != null && Port.IsOpen && Initialized)
                {
                    try { OnSetHardwareBrightness(Port, clamped); } catch { }
                }
            }
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (Disposed) return new DirectSendResult(false, "Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0)
                return new DirectSendResult(false, "Invalid BGRA frame.");

            lock (Sync)
            {
                if (Disposed) return new DirectSendResult(false, "Driver disposed.");
                try
                {
                    EnsureOpenLocked();
                    Rectangle? rect = dirtyRect;
                    if (!rect.HasValue)
                    {
                        if (Capabilities.SupportsPartialUpdates)
                            rect = DirtyTracker.ComputeDirtyRect(bgra, width, height);
                        else
                            rect = new Rectangle(0, 0, width, height);
                    }
                    if (!rect.HasValue)
                        return new DirectSendResult(true, DisplayName + " unchanged.");

                    byte[] pixels = bgra;
                    if (!Capabilities.SupportsHardwareBrightness && CurrentBrightness < 100)
                    {
                        int needed = width * height * 4;
                        if (_brightnessBuf == null || _brightnessBuf.Length < needed)
                            _brightnessBuf = new byte[needed];
                        PixelEncoders.ApplyBrightnessInto(bgra, _brightnessBuf, needed, CurrentBrightness);
                        pixels = _brightnessBuf;
                    }

                    OnSendRegion(Port, pixels, width, height, rect.Value);
                    return new DirectSendResult(true, DisplayName + " active.");
                }
                catch (Exception ex)
                {
                    ResetLocked();
                    return new DirectSendResult(false, ex.Message);
                }
            }
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            return new DirectSendResult(false, "Use PushBgra for serial panel " + DisplayName);
        }

        public void ScreenOff()
        {
            lock (Sync)
            {
                if (Port != null && Port.IsOpen && Initialized)
                {
                    try { OnScreenOff(Port); } catch { }
                }
            }
        }

        public virtual void Stop()
        {
            lock (Sync)
            {
                ResetLocked();
            }
        }

        protected void EnsureOpenLocked()
        {
            if (Port != null && Port.IsOpen && Initialized) return;
            ResetLocked();
            Port = _transportFactory();
            Port.Open(BaudRate, UseRtsCts);
            OnInitialize(Port);
            if (Capabilities.SupportsHardwareBrightness)
                OnSetHardwareBrightness(Port, CurrentBrightness);
            DirtyTracker.Reset();
            Initialized = true;
        }

        protected void ResetLocked()
        {
            Initialized = false;
            DirtyTracker.Reset();
            if (Port != null)
            {
                try { Port.Close(); Port.Dispose(); } catch { }
                Port = null;
            }
        }

        public virtual void Dispose()
        {
            Disposed = true;
            Stop();
        }
    }
}
