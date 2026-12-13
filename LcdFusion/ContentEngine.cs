using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LcdFusion.Drivers;
using LcdFusion.Drivers.Common;

namespace LcdFusion
{
    internal enum BackgroundKind { None, Color, Image, Gif, Wallpaper, Dashboard }
    internal enum OverlayKind { Text, CpuTemp, GpuTemp, CpuLoad, GpuLoad, Clock, Date, CpuClock, GpuClock, CpuPower, GpuPower, GpuVram, RamLoad, GpuFan, CpuCores }
    internal enum FitMode { Fit, Fill, Stretch }
    internal enum ScreenOffBehavior { RunNormally, Pause, Stop }

    // A movable text/sensor layer drawn on top of the background.
    internal sealed class Overlay
    {
        public OverlayKind Kind = OverlayKind.CpuTemp;
        public string Text = "Testo";
        public double X = 0.5;     // center, fraction of width
        public double Y = 0.5;     // center, fraction of height
        public double Size = 0.20; // font height, fraction of canvas height
        public double Rotation;    // degrees
        public Color Color = Color.White;
        public bool ShowLabel = true;

        public Overlay Clone()
        {
            return new Overlay { Kind = Kind, Text = Text, X = X, Y = Y, Size = Size, Rotation = Rotation, Color = Color, ShowLabel = ShowLabel };
        }
    }

    // Immutable point-in-time snapshot of an LcdScene captured under ContentEngine._lock for safe UI reading.
    internal sealed class SceneSnapshot
    {
        public BackgroundKind Background;
        public string MediaName = "";
        public string MediaPath = "";
        public string WallpaperType = "";
        public Dictionary<string, string> WallpaperProps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Color BgColor;
        public double Rotation;
        public bool FlipH;
        public double Scale;
        public double ScaleX;
        public double ScaleY;
        public double PanX;
        public double PanY;
        public FitMode Fit;
        public string DashboardId = DashboardRenderer.DefaultId;
        public Color AccentColor;
        public bool RoundMask;
        public int OverlayCount;

        public bool HasTransformableMedia()
        {
            return Background == BackgroundKind.Image || Background == BackgroundKind.Gif || Background == BackgroundKind.Wallpaper;
        }
    }

    // Everything shown on one LCD: a background plus movable overlays.
    internal sealed class LcdScene
    {
        public BackgroundKind Background = BackgroundKind.None;
        public string MediaName = "";
        public string MediaPath = "";
        public string MediaBlobRef = "";
        public string WallpaperType = "";
        public readonly Dictionary<string, string> WallpaperProps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] MediaBytes;
        public IBackgroundSource Source;
        public Color BgColor = Color.FromArgb(11, 16, 32);
        public double Rotation;    // degrees (free)
        public bool FlipH;
        public double Scale = 1.0;
        public double ScaleX = 1.0; // independent horizontal stretch factor (used in FitMode.Stretch)
        public double ScaleY = 1.0; // independent vertical stretch factor (used in FitMode.Stretch)
        public double PanX;        // fraction of width
        public double PanY;        // fraction of height
        public FitMode Fit = FitMode.Fill;
        public string DashboardId = DashboardRenderer.DefaultId;
        public Color AccentColor = Color.FromArgb(94, 139, 255);
        public bool RoundMask;
        public readonly List<Overlay> Overlays = new List<Overlay>();
        public long Version;

        public SceneSnapshot ToSnapshot()
        {
            return new SceneSnapshot
            {
                Background = Background,
                MediaName = MediaName ?? "",
                MediaPath = MediaPath ?? "",
                WallpaperType = WallpaperType ?? "",
                WallpaperProps = new Dictionary<string, string>(WallpaperProps, StringComparer.OrdinalIgnoreCase),
                BgColor = BgColor,
                Rotation = Rotation,
                FlipH = FlipH,
                Scale = Scale,
                ScaleX = ScaleX,
                ScaleY = ScaleY,
                PanX = PanX,
                PanY = PanY,
                Fit = Fit,
                DashboardId = DashboardId ?? DashboardRenderer.DefaultId,
                AccentColor = AccentColor,
                RoundMask = RoundMask,
                OverlayCount = Overlays.Count
            };
        }

        public bool HasTransformableMedia()
        {
            return Background == BackgroundKind.Image || Background == BackgroundKind.Gif || Background == BackgroundKind.Wallpaper;
        }

        public bool IsWebWallpaper()
        {
            return Background == BackgroundKind.Wallpaper &&
                   string.Equals(WallpaperType, "web", StringComparison.OrdinalIgnoreCase);
        }

        public bool NeedsSensorData()
        {
            if (Background == BackgroundKind.Dashboard) return true;
            if (IsWebWallpaper()) return true;
            foreach (Overlay o in Overlays)
                if (IsSensorOverlay(o.Kind)) return true;
            return false;
        }

        public bool NeedsSensorRedraw()
        {
            if (Background == BackgroundKind.Dashboard) return true;
            foreach (Overlay o in Overlays)
                if (IsSensorOverlay(o.Kind)) return true;
            return false;
        }

        public bool HasTimeOrSensorOverlay()
        {
            foreach (Overlay o in Overlays)
            {
                if (o.Kind == OverlayKind.Clock || o.Kind == OverlayKind.Date || IsSensorOverlay(o.Kind))
                    return true;
            }
            return false;
        }

        public int PreviewIntervalMs()
        {
            return ComputeIntervalMs(33);
        }

        public int ComputeStreamIntervalMs(int dynamicIntervalMs)
        {
            return ComputeIntervalMs(dynamicIntervalMs);
        }

        private int ComputeIntervalMs(int dynamicIntervalMs)
        {
            if (Background == BackgroundKind.Wallpaper) return dynamicIntervalMs;
            if (Background == BackgroundKind.Gif && Source != null && Source.IsAnimated) return dynamicIntervalMs;
            if (Background == BackgroundKind.Dashboard)
            {
                if (DashboardRenderer.IsAnimated(DashboardId)) return Math.Max(66, dynamicIntervalMs);
                return DashboardRenderer.NeedsSecondTick(DashboardId) ? 1000 : 1500;
            }
            bool hasDate = false;
            foreach (Overlay o in Overlays)
            {
                if (o.Kind == OverlayKind.Clock || IsSensorOverlay(o.Kind)) return 1000;
                if (o.Kind == OverlayKind.Date) hasDate = true;
            }
            return hasDate ? 60000 : int.MaxValue;
        }

        private static bool IsSensorOverlay(OverlayKind kind)
        {
            switch (kind)
            {
                case OverlayKind.CpuTemp:
                case OverlayKind.GpuTemp:
                case OverlayKind.CpuLoad:
                case OverlayKind.GpuLoad:
                case OverlayKind.CpuClock:
                case OverlayKind.GpuClock:
                case OverlayKind.CpuPower:
                case OverlayKind.GpuPower:
                case OverlayKind.GpuVram:
                case OverlayKind.RamLoad:
                case OverlayKind.GpuFan:
                case OverlayKind.CpuCores:
                    return true;
                default:
                    return false;
            }
        }

        public IBackgroundSource DetachSource()
        {
            IBackgroundSource old = Source;
            Source = null;
            return old;
        }

        public void DisposeSources()
        {
            IBackgroundSource old = DetachSource();
            if (old != null) { try { old.Dispose(); } catch { } }
        }
    }

    // Unified rendering & streaming engine for all ILcdDriver screens (pre-seeded core screens + dynamic hot-plug screens).
    internal sealed partial class ContentEngine
    {
        private sealed class ScreenSlot
        {
            public string ScreenKey;
            public ILcdDriver Driver;
            public readonly LcdScene Scene = new LcdScene();
            public int DefaultWidth = 480;
            public int DefaultHeight = 480;
            public int DefaultFps = 25;
            public int DefaultStreamIntervalMs = 40;
            public int Rotation; // -1 = auto (Valkyrie 360x960 -> 90°)
            public bool AllowAutoRotation;
            public bool Target;
            public bool Dirty = true;
            public bool NeedsRetry;
            public long LastPushMs;
            public ulong LastStreamedSourceSeq;
            public long WakeHoldUntilMs;
            public byte[] BgraBuf;
            public byte[] RotBuf;
            public Bitmap RenderBitmap;
            public string HardwareError;
            public string WallpaperError;
        }

        private readonly object _lock = new object();
        private readonly object _previewLock = new object();
        private readonly object _previewConsumeLock = new object();
        private readonly Stopwatch _engineClock = Stopwatch.StartNew();
        private readonly AutoResetEvent _loopWake = new AutoResetEvent(false);
        private readonly AutoResetEvent _sensorWake = new AutoResetEvent(false);
        private Thread _thread;
        private Thread _sensorThread;
        private volatile bool _alive;
        private volatile bool _streaming;
        private volatile bool _disposed;

        private readonly Dictionary<string, ScreenSlot> _slots =
            new Dictionary<string, ScreenSlot>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ScreenProfileEntry> _pendingProfiles =
            new Dictionary<string, ScreenProfileEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly List<IBackgroundSource> _pendingDispose = new List<IBackgroundSource>();
        private readonly HashSet<string> _pendingWallpaperRestores = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _respawningWallpapers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<ScreenSlot> _loopSlotSnapshot = new List<ScreenSlot>(8);
        private readonly List<IBackgroundSource> _loopSourceSnapshot = new List<IBackgroundSource>(8);
        private readonly List<string> _loopVisiblePreviewKeys = new List<string>(8);
        private Bitmap _singlePreviewBitmap;
        private volatile bool _trimPreviewWritingPending;

        private string _wallpaperRendererPath = "";
        private string _wallpaperAssetsDir = "";
        private string _wallpaperGpuKey = GpuCatalog.AutoKey;
        private GpuAdapterInfo _wallpaperGpu;
        private bool _reloadWallpapersRequested;
        private int _wallpaperMaxFps = 0;         // 0 = per-screen default
        private int _wallpaperRenderScale = 100;  // 50..100 (%)

        private ScreenOffBehavior _screenOffBehavior = ScreenOffBehavior.RunNormally;
        private bool _displayOff;
        private ScreenOffBehavior _appliedDisplayOffMode = ScreenOffBehavior.RunNormally;

        private bool _previewEnabled = true;
        private bool _dirtyPreview = true;
        private string _previewScreenKey = ScreenKeys.Valkyrie;
        private ulong _lastPreviewSeq;
        private string _lastPreviewSeqKey = "";

        private SensorReading _sensors = new SensorReading();

        // Triple-buffered single-screen preview fallback (used when SetVisiblePreviewKeys is not set).
        private byte[] _previewReady;
        private byte[] _previewWriting;
        private byte[] _previewReading;
        private int _previewReadyWidth;
        private int _previewReadyHeight;
        private long _previewReadySeq;
        private int _previewReadingWidth;
        private int _previewReadingHeight;
        private long _previewReadingSeq;

        private string _status = "Pronto";
        private bool _statusOk = true;
        public Action<bool, string> StatusChanged;

        /// <summary>
        /// Fired on the engine thread whenever a new preview frame has been published for a screenKey.
        /// Allows event-driven UI rendering instead of continuous CompositionTarget.Rendering polling.
        /// </summary>
        public event Action<string> PreviewFrameReady;

        public ContentEngine(int valkRotation = -1, int boweiRotation = 0, int thermalRotation = 0)
        {
            // Pre-seed built-in screen slots with Driver = null and default panel dimensions so offline
            // profile restore, UI editing, and unit tests work seamlessly before hardware connects.
            PreSeedSlot(
                ScreenKeys.Valkyrie,
                defaultWidth: 360,
                defaultHeight: 960,
                defaultFps: 25,
                defaultStreamIntervalMs: 40,
                rotation: NormalizeRotationSetting(valkRotation, allowAuto: true),
                allowAutoRotation: true,
                initialTarget: true);
            PreSeedSlot(
                ScreenKeys.BoWei,
                defaultWidth: 480,
                defaultHeight: 480,
                defaultFps: 30,
                defaultStreamIntervalMs: 33,
                rotation: NormalizeRotationSetting(boweiRotation, allowAuto: false),
                allowAutoRotation: false,
                initialTarget: false);
            PreSeedSlot(
                ScreenKeys.Thermalright,
                defaultWidth: 1920,
                defaultHeight: 462,
                defaultFps: 10,
                defaultStreamIntervalMs: 150,
                rotation: NormalizeRotationSetting(thermalRotation, allowAuto: false),
                allowAutoRotation: false,
                initialTarget: false);
        }

        private void PreSeedSlot(
            string screenKey,
            int defaultWidth,
            int defaultHeight,
            int defaultFps,
            int defaultStreamIntervalMs,
            int rotation,
            bool allowAutoRotation,
            bool initialTarget)
        {
            var slot = new ScreenSlot
            {
                ScreenKey = screenKey,
                Driver = null,
                DefaultWidth = defaultWidth,
                DefaultHeight = defaultHeight,
                DefaultFps = defaultFps,
                DefaultStreamIntervalMs = defaultStreamIntervalMs,
                Rotation = rotation,
                AllowAutoRotation = allowAutoRotation,
                Target = initialTarget,
                Dirty = true
            };
            InitDefaultScene(slot.Scene);
            _slots[screenKey] = slot;
        }

        private static bool IsValkyrieKey(string screenKey)
        {
            if (string.IsNullOrEmpty(screenKey)) return false;
            return string.Equals(screenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase)
                || screenKey.StartsWith(ScreenKeys.Valkyrie + ":", StringComparison.OrdinalIgnoreCase);
        }

        private void SignalLoopWake()
        {
            if (_disposed) return;
            try { _loopWake.Set(); } catch (ObjectDisposedException) { }
        }

        private void SignalSensorWake()
        {
            if (_disposed) return;
            try { _sensorWake.Set(); } catch (ObjectDisposedException) { }
        }

        private void NotifyPreviewFrameReady(string screenKey)
        {
            Action<string> handler = PreviewFrameReady;
            if (handler != null)
            {
                try { handler(screenKey); } catch { }
            }
        }

        private static void InitDefaultScene(LcdScene scene)
        {
            scene.Background = BackgroundKind.Dashboard;
            scene.DashboardId = DashboardRenderer.DefaultId;
            scene.AccentColor = Color.FromArgb(94, 139, 255);
            scene.BgColor = Color.FromArgb(11, 13, 18);
            scene.Fit = FitMode.Fill;
            scene.Overlays.Clear();
            scene.Version++;
        }

        private static int NormalizeRotationSetting(int degrees, bool allowAuto)
        {
            if (allowAuto && degrees < 0) return -1;
            int r = ((degrees % 360) + 360) % 360;
            if (r == 90 || r == 180 || r == 270) return r;
            return 0;
        }

        private static void ApplyHardwareRotation(Bitmap bmp, int rotation)
        {
            switch (rotation)
            {
                case 90: bmp.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 180: bmp.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 270: bmp.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
        }

        // ---- lifecycle --------------------------------------------------------------

        public void Start()
        {
            if (_disposed) return;
            lock (_lock)
            {
                _alive = true;
                if (_thread == null || !_thread.IsAlive)
                {
                    _thread = new Thread(Loop) { IsBackground = true, Name = "LCD Fusion Engine" };
                    _thread.Start();
                }
                if (_sensorThread == null || !_sensorThread.IsAlive)
                {
                    _sensorThread = new Thread(SensorLoop) { IsBackground = true, Name = "LCD Fusion Sensors" };
                    _sensorThread.Start();
                }
            }
            SignalLoopWake();
            SignalSensorWake();
        }

        public void Shutdown()
        {
            _alive = false;
            _streaming = false;
            SignalLoopWake();
            SignalSensorWake();

            // Join worker threads FIRST so no in-flight frame push or source access races with driver/source teardown.
            Thread thread;
            Thread sensorThread;
            lock (_lock)
            {
                thread = _thread;
                sensorThread = _sensorThread;
            }
            if (thread != null && thread != Thread.CurrentThread) thread.Join(2000);
            if (sensorThread != null && sensorThread != Thread.CurrentThread) sensorThread.Join(2000);

            var toDispose = new List<IBackgroundSource>();
            var attachedDrivers = new List<ILcdDriver>();
            var bitmapsToDispose = new List<Bitmap>();
            lock (_lock)
            {
                _disposed = true;
                foreach (ScreenSlot slot in _slots.Values)
                {
                    if (slot.Driver != null)
                    {
                        attachedDrivers.Add(slot.Driver);
                        slot.Driver = null;
                    }
                    IBackgroundSource s = slot.Scene.DetachSource();
                    if (s != null) toDispose.Add(s);
                    if (slot.RenderBitmap != null)
                    {
                        bitmapsToDispose.Add(slot.RenderBitmap);
                        slot.RenderBitmap = null;
                    }
                }
                if (_pendingDispose.Count > 0)
                {
                    toDispose.AddRange(_pendingDispose);
                    _pendingDispose.Clear();
                }
            }
            if (_singlePreviewBitmap != null)
            {
                bitmapsToDispose.Add(_singlePreviewBitmap);
                _singlePreviewBitmap = null;
            }
            lock (_previewLock)
            {
                foreach (PreviewSlot ps in _previewSlots.Values)
                {
                    if (ps.RenderBitmap != null)
                    {
                        bitmapsToDispose.Add(ps.RenderBitmap);
                        ps.RenderBitmap = null;
                    }
                }
            }

            // Stop and dispose all drivers outside _lock after worker threads have exited.
            for (int i = 0; i < attachedDrivers.Count; i++)
            {
                try { attachedDrivers[i].Stop(); } catch { }
            }
            try { DeviceRegistry.StopAll(); } catch { }
            ProcessScheduling.SetHighPerformanceMode(false);

            for (int i = 0; i < toDispose.Count; i++)
            {
                try { toDispose[i].Dispose(); } catch { }
            }
            for (int i = 0; i < bitmapsToDispose.Count; i++)
            {
                try { bitmapsToDispose[i].Dispose(); } catch { }
            }

            try { _loopWake.Dispose(); } catch { }
            try { _sensorWake.Dispose(); } catch { }
        }

        public void StartStreaming()
        {
            _streaming = true;
            lock (_lock)
            {
                foreach (ScreenSlot slot in _slots.Values)
                {
                    slot.HardwareError = null;
                    slot.NeedsRetry = false;
                    slot.Scene.Version++;
                    slot.Dirty = true;
                }
                _dirtyPreview = true;
                MarkAllPreviewSlotsDirtyLocked();
            }
            Start();
        }

        public void StopStreaming()
        {
            _streaming = false;
            lock (_lock)
            {
                foreach (ScreenSlot slot in _slots.Values)
                {
                    slot.HardwareError = null;
                    slot.NeedsRetry = false;
                }
            }
            SignalLoopWake();
            StopAllDrivers();
            Report(true, Loc.T("st.stopped"));
        }

        public bool IsStreaming { get { return _streaming; } }

        private void StopAllDrivers()
        {
            List<ILcdDriver> drivers;
            lock (_lock)
            {
                drivers = new List<ILcdDriver>(_slots.Count);
                foreach (ScreenSlot slot in _slots.Values)
                    if (slot.Driver != null) drivers.Add(slot.Driver);
            }
            for (int i = 0; i < drivers.Count; i++)
            {
                try { drivers[i].Stop(); } catch { }
            }
        }

        // ---- global settings & wallpaper configuration ------------------------------

        public static ScreenOffBehavior ParseScreenOffBehavior(string value)
        {
            if (string.Equals(value, "pause", StringComparison.OrdinalIgnoreCase)) return ScreenOffBehavior.Pause;
            if (string.Equals(value, "stop", StringComparison.OrdinalIgnoreCase)) return ScreenOffBehavior.Stop;
            return ScreenOffBehavior.RunNormally;
        }

        public static string ScreenOffBehaviorToSetting(ScreenOffBehavior behavior)
        {
            switch (behavior)
            {
                case ScreenOffBehavior.Pause: return "pause";
                case ScreenOffBehavior.Stop: return "stop";
                default: return "run";
            }
        }

        public void ConfigureWallpaper(string rendererPath, string assetsDir)
        {
            bool changed;
            lock (_lock)
            {
                string nextRenderer = rendererPath ?? "";
                string nextAssets = assetsDir ?? "";
                changed = !string.Equals(_wallpaperRendererPath, nextRenderer, StringComparison.OrdinalIgnoreCase)
                       || !string.Equals(_wallpaperAssetsDir, nextAssets, StringComparison.OrdinalIgnoreCase);
                _wallpaperRendererPath = nextRenderer;
                _wallpaperAssetsDir = nextAssets;
            }
            if (changed)
                WallpaperCatalog.InvalidateDiscoveryCache();
        }

        public void SetWallpaperGpu(string gpuKey, List<GpuAdapterInfo> knownGpus = null)
        {
            string norm = GpuCatalog.NormalizeKey(gpuKey);
            GpuAdapterInfo resolved = GpuCatalog.Resolve(norm, knownGpus);
            bool wake = false;
            lock (_lock)
            {
                bool changed = !string.Equals(_wallpaperGpuKey, norm, StringComparison.OrdinalIgnoreCase);
                _wallpaperGpuKey = norm;
                _wallpaperGpu = resolved;
                bool hasActiveWallpaper = false;
                foreach (ScreenSlot slot in _slots.Values)
                {
                    if (slot.Scene.Source is WallpaperFrameSource)
                    {
                        hasActiveWallpaper = true;
                        break;
                    }
                }
                if (changed && hasActiveWallpaper)
                {
                    _reloadWallpapersRequested = true;
                    wake = true;
                }
            }
            if (wake) SignalLoopWake();
        }

        public void SetScreenOffBehavior(ScreenOffBehavior behavior)
        {
            lock (_lock)
            {
                _screenOffBehavior = behavior;
            }
            SignalLoopWake();
            SignalSensorWake();
        }

        public static int NormalizeWallpaperMaxFps(int fps)
        {
            if (fps <= 0) return 0;
            if (fps < 5) return 5;
            if (fps > 60) return 60;
            return fps;
        }

        public static int NormalizeWallpaperRenderScale(int pct)
        {
            if (pct <= 0) return 100;
            if (pct < 25) return 25;
            if (pct > 100) return 100;
            return pct;
        }

        public void SetWallpaperPerformance(int maxFps, int renderScalePct)
        {
            int normFps = NormalizeWallpaperMaxFps(maxFps);
            int normScale = NormalizeWallpaperRenderScale(renderScalePct);
            lock (_lock)
            {
                _wallpaperMaxFps = normFps;
                _wallpaperRenderScale = normScale;
                MarkAllSlotsDirtyLocked();
            }
            SignalLoopWake();
        }

        public void SetDisplayOff(bool off)
        {
            lock (_lock)
            {
                _displayOff = off;
            }
            SignalLoopWake();
            SignalSensorWake();
        }

        private Dictionary<string, object> SnapshotWallpaperGpuPayload()
        {
            GpuAdapterInfo gpu;
            string key;
            lock (_lock)
            {
                gpu = _wallpaperGpu;
                key = _wallpaperGpuKey;
            }
            if (gpu == null && !string.Equals(key, GpuCatalog.AutoKey, StringComparison.OrdinalIgnoreCase))
            {
                gpu = GpuCatalog.Resolve(key);
                if (gpu != null)
                {
                    lock (_lock) { _wallpaperGpu = gpu; }
                }
            }
            return GpuCatalog.ToIpcPayload(gpu);
        }

        public string ResolvedWallpaperRendererPath()
        {
            string configured;
            lock (_lock) { configured = _wallpaperRendererPath; }
            return WallpaperCatalog.ResolveRendererExecutable(configured);
        }

        public string ResolvedWallpaperAssetsDir()
        {
            string configured;
            lock (_lock) { configured = _wallpaperAssetsDir; }
            return WallpaperCatalog.DetectWallpaperEngineAssetsDir(configured);
        }

        private void ReplaceSourceLocked(LcdScene scene, IBackgroundSource next)
        {
            IBackgroundSource old = scene.DetachSource();
            if (old != null) _pendingDispose.Add(old);
            scene.Source = next;
        }

        // Pops queued old sources under _lock and disposes them off-lock (asynchronously when running,
        // so WallpaperFrameSource teardown never stalls the render loop or holds _lock).
        private void DrainPendingDisposeOffLock(bool asyncWhenAlive = true)
        {
            List<IBackgroundSource> batch;
            lock (_lock)
            {
                if (_pendingDispose.Count == 0) return;
                batch = new List<IBackgroundSource>(_pendingDispose);
                _pendingDispose.Clear();
            }

            if (asyncWhenAlive && _alive)
            {
                Task.Run(delegate
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        try { batch[i].Dispose(); } catch { }
                    }
                });
            }
            else
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    try { batch[i].Dispose(); } catch { }
                }
            }
        }

        private void QueueWallpaperRestoreLocked(string screenKey)
        {
            if (!string.IsNullOrWhiteSpace(screenKey))
                _pendingWallpaperRestores.Add(screenKey);
        }

        private void CancelWallpaperRestoreLocked(string screenKey)
        {
            if (!string.IsNullOrWhiteSpace(screenKey))
                _pendingWallpaperRestores.Remove(screenKey);
        }

        private void UnloadWallpaperSourceLocked(LcdScene scene)
        {
            if (scene != null && scene.Background == BackgroundKind.Wallpaper && scene.Source is WallpaperFrameSource)
            {
                ReplaceSourceLocked(scene, null);
            }
        }

        private void MarkSlotDirtyLocked(ScreenSlot slot)
        {
            if (slot == null) return;
            slot.Scene.Version++;
            slot.Dirty = true;
            MarkPreviewSlotDirtyLocked(slot.ScreenKey);
            if (string.Equals(_previewScreenKey, slot.ScreenKey, StringComparison.OrdinalIgnoreCase))
                _dirtyPreview = true;
        }

        private void MarkAllSlotsDirtyLocked()
        {
            foreach (ScreenSlot slot in _slots.Values)
            {
                slot.Scene.Version++;
                slot.Dirty = true;
            }
            _dirtyPreview = true;
            MarkAllPreviewSlotsDirtyLocked();
        }

        // ---- sensor loop ------------------------------------------------------------

        private const int SensorPollIntervalMs = 1500;

        private bool IsSlotActiveForSensorsLocked(ScreenSlot slot)
        {
            if (slot == null) return false;
            if (_streaming && slot.Target && slot.Driver != null) return true;
            if (_previewEnabled && IsKeyVisibleInPreviewLocked(slot.ScreenKey, slot.Target)) return true;
            return false;
        }

        private void SensorLoop()
        {
            long lastPollMs = -SensorPollIntervalMs;
            while (_alive)
            {
                bool activeAndNeeded;
                bool needWebPayload = false;
                lock (_lock)
                {
                    bool displaySuspended = _displayOff && _screenOffBehavior != ScreenOffBehavior.RunNormally;
                    bool anyConsumer = _streaming || _previewEnabled;
                    bool anyNeedsSensors = false;

                    if (!displaySuspended && anyConsumer)
                    {
                        foreach (ScreenSlot slot in _slots.Values)
                        {
                            if (!IsSlotActiveForSensorsLocked(slot)) continue;
                            if (slot.Scene.NeedsSensorData()) anyNeedsSensors = true;
                            if (slot.Scene.IsWebWallpaper()) needWebPayload = true;
                        }
                    }
                    activeAndNeeded = !displaySuspended && anyConsumer && anyNeedsSensors;
                }

                if (!activeAndNeeded)
                {
                    _sensorWake.WaitOne(Timeout.Infinite);
                    continue;
                }

                // Always enforce the minimum polling interval even if previous readings failed
                // (prevents hot WMI/LHM hammer loops when sensors are unavailable).
                long nowMs = _engineClock.ElapsedMilliseconds;
                long elapsed = nowMs - lastPollMs;
                if (elapsed < SensorPollIntervalMs)
                {
                    int waitMs = (int)Math.Max(20, SensorPollIntervalMs - elapsed);
                    _sensorWake.WaitOne(waitMs);
                    continue;
                }
                lastPollMs = nowMs;

                SensorReading r;
                try { r = SensorService.Read(); }
                catch { r = new SensorReading(); }

                if (!_alive) break;

                Dictionary<string, object> webPayload = needWebPayload ? BuildSensorPayload(r) : null;
                string webCmdLine = null;
                if (webPayload != null)
                {
                    try
                    {
                        webCmdLine = JsonSerializer.Serialize(new Dictionary<string, object>
                        {
                            { "cmd", "sensors" },
                            { "data", webPayload }
                        });
                    }
                    catch { webCmdLine = null; }
                }

                List<WallpaperFrameSource> wpes = null;
                bool anyDirtied = false;
                lock (_lock)
                {
                    _sensors = r;
                    foreach (ScreenSlot slot in _slots.Values)
                    {
                        if (slot.Scene.NeedsSensorRedraw())
                        {
                            slot.Scene.Version++;
                            slot.Dirty = true;
                            MarkPreviewSlotDirtyLocked(slot.ScreenKey);
                            if (string.Equals(_previewScreenKey, slot.ScreenKey, StringComparison.OrdinalIgnoreCase))
                                _dirtyPreview = true;
                            anyDirtied = true;
                        }
                        if (slot.Scene.IsWebWallpaper())
                        {
                            var wpe = slot.Scene.Source as WallpaperFrameSource;
                            if (wpe != null)
                            {
                                if (wpes == null) wpes = new List<WallpaperFrameSource>();
                                wpes.Add(wpe);
                            }
                        }
                    }
                }
                if (anyDirtied) SignalLoopWake();

                if (webPayload != null && wpes != null)
                {
                    for (int i = 0; i < wpes.Count; i++)
                        wpes[i].SetSensors(webPayload, webCmdLine);
                }

                _sensorWake.WaitOne(SensorPollIntervalMs);
            }
        }

        // ---- unified render & streaming loop ----------------------------------------

        private static bool HasNewSourceFrame(IBackgroundSource source, ulong lastSeq, bool allowPeriodicOverlayRefresh, long now, long lastTime)
        {
            if (source == null) return true;
            WallpaperFrameSource wpe = source as WallpaperFrameSource;
            if (wpe != null)
                return wpe.HasPendingFrame || wpe.FrameSequence != lastSeq;
            if (source.IsAnimated)
            {
                if (source.FrameSequence != lastSeq) return true;
                if (allowPeriodicOverlayRefresh && now - lastTime >= 1000) return true;
                return false;
            }
            return true;
        }

        private void Loop()
        {
            long lastSinglePreview = 0;
            long lastTick = _engineClock.ElapsedMilliseconds;

            try
            {
                while (_alive)
                {
                    long now = _engineClock.ElapsedMilliseconds;
                    int delta = (int)Math.Max(0, Math.Min(int.MaxValue, now - lastTick));
                    lastTick = now;

                    // Quiescent-state disposal: any source detached on a previous tick is no longer referenced
                    // by this loop and can now be disposed safely off-lock.
                    DrainPendingDisposeOffLock(asyncWhenAlive: true);
                    TrimPreviewWritingOnLoopThreadIfNeeded();

                    bool displayOff;
                    ScreenOffBehavior screenOffBehavior;
                    lock (_lock)
                    {
                        displayOff = _displayOff;
                        screenOffBehavior = _screenOffBehavior;
                    }

                    ScreenOffBehavior targetOffMode = displayOff ? screenOffBehavior : ScreenOffBehavior.RunNormally;
                    if (targetOffMode != _appliedDisplayOffMode)
                    {
                        ApplyDisplayOffTransition(_appliedDisplayOffMode, targetOffMode);
                        _appliedDisplayOffMode = targetOffMode;
                    }

                    if (_appliedDisplayOffMode != ScreenOffBehavior.RunNormally)
                    {
                        ProcessScheduling.SetHighPerformanceMode(false);
                        _loopWake.WaitOne(Timeout.Infinite);
                        continue;
                    }

                    bool reloadWallpapers;
                    List<string> restoreKeys = null;
                    bool streaming;
                    bool previewEnabled;
                    bool hasMultiPreview;
                    lock (_lock)
                    {
                        reloadWallpapers = _reloadWallpapersRequested;
                        if (reloadWallpapers) _reloadWallpapersRequested = false;
                        if (_pendingWallpaperRestores.Count > 0)
                        {
                            restoreKeys = new List<string>(_pendingWallpaperRestores);
                            _pendingWallpaperRestores.Clear();
                        }
                        streaming = _streaming;
                        previewEnabled = _previewEnabled;
                        hasMultiPreview = _visiblePreviewKeys.Count > 0;
                    }

                    if (reloadWallpapers)
                        ReloadActiveWallpapersForGpuChange();

                    if (restoreKeys != null)
                    {
                        for (int i = 0; i < restoreKeys.Count; i++)
                            RespawnSlotWallpaper(restoreKeys[i], onlyWhenUnloaded: true, holdUntilFirstFrame: true);
                    }

                    // Run hardware streaming FIRST so full-resolution frames can be shared directly into
                    // matching-size preview slots without rendering the same scene twice in a single tick.
                    long streamWaitMs;
                    bool anyFastStream;
                    TickAllSlots(now, delta, streaming, previewEnabled, hasMultiPreview, out streamWaitMs, out anyFastStream);

                    long previewWaitMs = long.MaxValue;
                    bool anyFastPreview = false;
                    if (previewEnabled)
                    {
                        if (hasMultiPreview)
                        {
                            RenderVisiblePreviews(now, out previewWaitMs, out anyFastPreview);
                        }
                        else
                        {
                            TickSinglePreview(now, ref lastSinglePreview, out previewWaitMs, out anyFastPreview);
                        }
                    }

                    // Only disable Windows EcoQoS throttling when an animated / high-frequency source is actively running.
                    bool anyFastActive = anyFastStream || (previewEnabled && anyFastPreview);
                    ProcessScheduling.SetHighPerformanceMode(anyFastActive);

                    int sleepMs = ComputeLoopSleepMs(
                        streamWaitMs, anyFastStream,
                        previewEnabled, previewWaitMs, anyFastPreview);
                    _loopWake.WaitOne(sleepMs);
                }
            }
            finally
            {
                ProcessScheduling.SetHighPerformanceMode(false);
                if (_gdiCache != null)
                {
                    _gdiCache.Dispose();
                    _gdiCache = null;
                }
            }
        }

        internal static int ComputeLoopSleepMs(
            long streamWaitMs, bool anyFastStream,
            bool previewActive, long previewWaitMs, bool anyFastPreview)
        {
            long minWait = long.MaxValue;
            bool anyFast = anyFastStream;

            if (streamWaitMs < minWait) minWait = streamWaitMs;
            if (previewActive)
            {
                if (anyFastPreview) anyFast = true;
                if (previewWaitMs < minWait) minWait = previewWaitMs;
            }

            if (anyFast)
            {
                if (minWait <= 0) return 1;
                if (minWait > 33) return 33;
                return (int)minWait;
            }
            if (minWait == long.MaxValue) return Timeout.Infinite;
            if (minWait <= 5) return 5;
            if (minWait > 60000) return 60000;
            return (int)minWait;
        }

        private void TickAllSlots(
            long now,
            int delta,
            bool streaming,
            bool previewEnabled,
            bool hasMultiPreview,
            out long nextWaitMs,
            out bool anyFast)
        {
            nextWaitMs = long.MaxValue;
            anyFast = false;

            _loopSlotSnapshot.Clear();
            _loopSourceSnapshot.Clear();
            int fpsCap;
            lock (_lock)
            {
                if (_slots.Count == 0) return;
                fpsCap = _wallpaperMaxFps;
                foreach (ScreenSlot s in _slots.Values)
                {
                    _loopSlotSnapshot.Add(s);
                    _loopSourceSnapshot.Add(s.Scene.Source);
                }
            }

            try
            {
                // Advance all media/wallpaper sources outside _lock so IPC/GIF work never stalls UI edits.
                for (int i = 0; i < _loopSourceSnapshot.Count; i++)
                {
                    if (_loopSourceSnapshot[i] != null)
                        _loopSourceSnapshot[i].Advance(delta);
                }

                bool anyWpeErrorChanged = false;
                const long failedPushRetryMs = 1500;

                for (int i = 0; i < _loopSlotSnapshot.Count; i++)
                {
                    ScreenSlot slot = _loopSlotSnapshot[i];
                    IBackgroundSource src = _loopSourceSnapshot[i];
                    WallpaperFrameSource wpe = src as WallpaperFrameSource;

                    bool slotTarget;
                    ILcdDriver slotDriver;
                    bool slotDirty;
                    bool slotNeedsRetry;
                    long slotVer;
                    FitMode slotFit;
                    BackgroundKind slotBg;
                    bool slotHasOverlayTick;
                    bool isRespawning;
                    int effFps;
                    int intervalMs;
                    lock (_lock)
                    {
                        slotTarget = slot.Target;
                        slotDriver = slot.Driver;
                        slotDirty = slot.Dirty;
                        slotNeedsRetry = slot.NeedsRetry;
                        slotVer = slot.Scene.Version;
                        slotFit = slot.Scene.Fit;
                        slotBg = slot.Scene.Background;
                        slotHasOverlayTick = slot.Scene.HasTimeOrSensorOverlay();
                        isRespawning = _respawningWallpapers.Contains(slot.ScreenKey);

                        int baseFps = GetSlotTargetFpsLocked(slot);
                        effFps = (fpsCap > 0 && fpsCap < baseFps) ? fpsCap : baseFps;
                        int baseDynamicMs = (slotDriver != null && slotDriver.Capabilities != null)
                            ? Math.Max(16, slotDriver.Capabilities.StreamIntervalMs)
                            : slot.DefaultStreamIntervalMs;
                        if (slotBg == BackgroundKind.Wallpaper && effFps > 0)
                            baseDynamicMs = Math.Max(baseDynamicMs, 1000 / effFps);
                        intervalMs = slot.Scene.ComputeStreamIntervalMs(baseDynamicMs);
                    }

                    bool slotPrevVis = previewEnabled && IsKeyVisibleInPreview(slot.ScreenKey, slotTarget);
                    bool wpeActive = (streaming && slotTarget && slotDriver != null) || slotPrevVis;
                    if (wpe != null)
                    {
                        wpe.SetPaused(!wpeActive);
                        if (wpeActive)
                        {
                            int rw, rh, lw, lh;
                            EffectiveWallpaperSizes(slot.ScreenKey, out rw, out rh, out lw, out lh);
                            wpe.EnsureSizeAndFps(rw, rh, effFps, slotFit, lw, lh);
                        }
                        else if (nextWaitMs > 250)
                        {
                            // Keep modest periodic wakeup while a wallpaper child exists for crash/watchdog checks.
                            nextWaitMs = 250;
                        }
                    }

                    string displayName = (slotDriver != null && !string.IsNullOrEmpty(slotDriver.DisplayName))
                        ? slotDriver.DisplayName
                        : slot.ScreenKey;
                    string nextWpeErr = (wpeActive && wpe != null && !string.IsNullOrEmpty(wpe.StatusError))
                        ? (displayName + ": " + wpe.StatusError)
                        : null;
                    lock (_lock)
                    {
                        if (!string.Equals(slot.WallpaperError, nextWpeErr, StringComparison.Ordinal))
                        {
                            slot.WallpaperError = nextWpeErr;
                            anyWpeErrorChanged = true;
                        }
                    }

                    if (!streaming || !slotTarget || slotDriver == null) continue;

                    if (IsWaitingForWallpaperFirstFrame(slot, wpe, isRespawning, now))
                    {
                        anyFast = true;
                        long wakeWait = Math.Min(33, Math.Max(4, slot.WakeHoldUntilMs - _engineClock.ElapsedMilliseconds));
                        if (wakeWait < nextWaitMs) nextWaitMs = wakeWait;
                        continue;
                    }

                    bool hasNewFrame = HasNewSourceFrame(src, slot.LastStreamedSourceSeq, slotHasOverlayTick, now, slot.LastPushMs);
                    bool retryDue = slotNeedsRetry && (now - slot.LastPushMs >= failedPushRetryMs);
                    if (slotDirty || retryDue || (ShouldRefresh(now, slot.LastPushMs, intervalMs) && hasNewFrame))
                    {
                        bool ok = PushSlot(slot, slotDriver, now, previewEnabled && hasMultiPreview && slotPrevVis);
                        slot.LastPushMs = now;
                        slot.NeedsRetry = !ok;
                        if (src != null) slot.LastStreamedSourceSeq = src.FrameSequence;
                        lock (_lock)
                        {
                            if (slot.Scene.Version == slotVer)
                                slot.Dirty = false;
                        }
                    }

                    if (intervalMs != int.MaxValue)
                    {
                        if (intervalMs <= 200) anyFast = true;
                        long wait = (slot.LastPushMs + intervalMs) - _engineClock.ElapsedMilliseconds;
                        if (wait < nextWaitMs) nextWaitMs = wait;
                    }
                    else if (slot.NeedsRetry)
                    {
                        long wait = (slot.LastPushMs + failedPushRetryMs) - _engineClock.ElapsedMilliseconds;
                        if (wait < nextWaitMs) nextWaitMs = wait;
                    }
                }

                if (anyWpeErrorChanged)
                    PublishCombinedStatus();
            }
            finally
            {
                _loopSlotSnapshot.Clear();
                _loopSourceSnapshot.Clear();
            }
        }

        private void TickSinglePreview(long now, ref long lastPreview, out long nextWaitMs, out bool anyFast)
        {
            nextWaitMs = long.MaxValue;
            anyFast = false;

            string previewKey;
            ScreenSlot slot;
            IBackgroundSource prevSrc;
            bool prevOverlayTick;
            bool dirtyPreview;
            long capturedVer;
            int previewInterval;
            lock (_lock)
            {
                previewKey = string.IsNullOrEmpty(_previewScreenKey) ? ScreenKeys.Valkyrie : _previewScreenKey;
                slot = GetSlotOrFallbackLocked(previewKey);
                previewKey = slot.ScreenKey;
                prevSrc = slot.Scene.Source;
                prevOverlayTick = slot.Scene.HasTimeOrSensorOverlay();
                dirtyPreview = _dirtyPreview;
                capturedVer = slot.Scene.Version;
                previewInterval = slot.Scene.PreviewIntervalMs();
                if (slot.Scene.Background == BackgroundKind.Wallpaper)
                {
                    int baseFps = GetSlotTargetFpsLocked(slot);
                    int pf = (_wallpaperMaxFps > 0 && _wallpaperMaxFps < baseFps) ? _wallpaperMaxFps : baseFps;
                    if (pf > 0) previewInterval = Math.Max(previewInterval, 1000 / pf);
                }
            }

            bool previewHasNew = !string.Equals(_lastPreviewSeqKey, previewKey, StringComparison.OrdinalIgnoreCase)
                || HasNewSourceFrame(prevSrc, _lastPreviewSeq, prevOverlayTick, now, lastPreview);

            if (dirtyPreview || (ShouldRefresh(now, lastPreview, previewInterval) && previewHasNew))
            {
                RenderSinglePreview(previewKey);
                lastPreview = now;
                lock (_lock)
                {
                    if (slot.Scene.Version == capturedVer)
                        _dirtyPreview = false;
                }
                if (prevSrc != null)
                {
                    _lastPreviewSeq = prevSrc.FrameSequence;
                    _lastPreviewSeqKey = previewKey;
                }
            }

            if (previewInterval != int.MaxValue)
            {
                if (previewInterval <= 200) anyFast = true;
                nextWaitMs = (lastPreview + previewInterval) - _engineClock.ElapsedMilliseconds;
            }
        }

        private bool IsWaitingForWallpaperFirstFrame(ScreenSlot slot, WallpaperFrameSource wpe, bool isRespawning, long now)
        {
            long deadline = slot.WakeHoldUntilMs;
            if (deadline == 0) return false;

            if ((now - deadline) >= 0)
            {
                slot.WakeHoldUntilMs = 0;
                return false;
            }
            if (isRespawning && wpe == null)
                return true;

            if (wpe == null || wpe.HasPendingFrame || wpe.LastFrameSequence > 0 ||
                !string.IsNullOrEmpty(wpe.StatusError))
            {
                slot.WakeHoldUntilMs = 0;
                return false;
            }
            return true;
        }

        private void ApplyDisplayOffTransition(ScreenOffBehavior fromMode, ScreenOffBehavior toMode)
        {
            AppLogger.Info("Power", string.Format("ApplyDisplayOffTransition {0} -> {1}", fromMode, toMode));
            if (toMode == ScreenOffBehavior.Pause)
            {
                // Pause: close wallpaper renderer processes (0% GPU/VRAM) while keeping USB hardware
                // streaming threads alive so every LCD stays frozen on its last rendered frame.
                lock (_lock)
                {
                    foreach (ScreenSlot slot in _slots.Values)
                        UnloadWallpaperSourceLocked(slot.Scene);
                }
                DrainPendingDisposeOffLock(asyncWhenAlive: true);
                Report(true, Loc.T("st.displayOffPaused"));
                return;
            }

            if (toMode == ScreenOffBehavior.Stop)
            {
                // Stop: close wallpaper renderer processes AND stop all USB LCD streaming threads.
                lock (_lock)
                {
                    foreach (ScreenSlot slot in _slots.Values)
                        UnloadWallpaperSourceLocked(slot.Scene);
                }
                DrainPendingDisposeOffLock(asyncWhenAlive: true);
                StopAllDrivers();
                Report(true, Loc.T("st.displayOffStopped"));
                return;
            }

            // Transitioning back to RunNormally (display woke up or user switched option to RunNormally).
            if (fromMode == ScreenOffBehavior.Pause || fromMode == ScreenOffBehavior.Stop)
            {
                bool holdUntilFirstFrame = (fromMode == ScreenOffBehavior.Pause);
                List<string> keys;
                lock (_lock) { keys = new List<string>(_slots.Keys); }
                for (int i = 0; i < keys.Count; i++)
                    RespawnSlotWallpaper(keys[i], onlyWhenUnloaded: true, holdUntilFirstFrame: holdUntilFirstFrame);
            }

            bool isStreaming;
            lock (_lock)
            {
                isStreaming = _streaming;
                foreach (ScreenSlot slot in _slots.Values)
                {
                    slot.HardwareError = null;
                    slot.NeedsRetry = false;
                }
                MarkAllSlotsDirtyLocked();
            }

            if (isStreaming) PublishCombinedStatus();
            else Report(true, Loc.T("st.stopped"));
        }

        private void ReloadActiveWallpapersForGpuChange()
        {
            List<string> keys;
            lock (_lock) { keys = new List<string>(_slots.Keys); }
            for (int i = 0; i < keys.Count; i++)
                RespawnSlotWallpaper(keys[i], onlyWhenUnloaded: false, holdUntilFirstFrame: false);
        }

        private bool RespawnSlotWallpaper(string screenKey, bool onlyWhenUnloaded, bool holdUntilFirstFrame)
        {
            string mediaPath;
            Dictionary<string, string> propsCopy;
            FitMode fit;
            lock (_lock)
            {
                if (_disposed) return false;
                bool displaySuspended = _displayOff && _screenOffBehavior != ScreenOffBehavior.RunNormally;
                if (displaySuspended) return false;

                ScreenSlot slot;
                if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out slot)) return false;
                if (!slot.Target) return false;
                if (onlyWhenUnloaded && slot.Driver == null && !(_previewEnabled && IsKeyVisibleInPreviewLocked(screenKey, slot.Target)))
                    return false;
                if (slot.Scene.Background != BackgroundKind.Wallpaper || string.IsNullOrEmpty(slot.Scene.MediaPath))
                    return false;
                if (onlyWhenUnloaded && slot.Scene.Source != null) return false;
                if (!onlyWhenUnloaded && slot.Scene.Source == null) return false;
                if (!_respawningWallpapers.Add(screenKey)) return false;

                if (holdUntilFirstFrame)
                    slot.WakeHoldUntilMs = _engineClock.ElapsedMilliseconds + 2500L;

                mediaPath = slot.Scene.MediaPath;
                propsCopy = new Dictionary<string, string>(slot.Scene.WallpaperProps, StringComparer.OrdinalIgnoreCase);
                fit = slot.Scene.Fit;
            }

            // Spawn child process asynchronously off the render loop so multi-screen/pipe startup never stalls frames.
            Task.Run(delegate
            {
                WallpaperFrameSource source = null;
                try
                {
                    if (!Directory.Exists(mediaPath)) return;
                    WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(mediaPath);
                    string rendererExe = ResolvedWallpaperRendererPath();
                    if (entry == null || string.IsNullOrEmpty(rendererExe)) return;

                    int rw, rh, lw, lh;
                    EffectiveWallpaperSizes(screenKey, out rw, out rh, out lw, out lh);
                    int fps = EffectiveWallpaperFps(screenKey);
                    source = new WallpaperFrameSource(
                        screenKey,
                        rendererExe,
                        entry.Directory,
                        ResolvedWallpaperAssetsDir(),
                        rw, rh, fps,
                        WallpaperCatalog.ConvertPropsToTypedMap(propsCopy, entry.Properties),
                        SnapshotWallpaperGpuPayload(),
                        fit,
                        lw, lh);

                    SensorReading snapSensors = null;
                    bool installed = false;
                    lock (_lock)
                    {
                        bool displaySuspended = _displayOff && _screenOffBehavior != ScreenOffBehavior.RunNormally;
                        ScreenSlot slot;
                        if (!_disposed && !displaySuspended &&
                            _slots.TryGetValue(screenKey, out slot) &&
                            slot.Target &&
                            slot.Scene.Background == BackgroundKind.Wallpaper &&
                            string.Equals(slot.Scene.MediaPath, mediaPath, StringComparison.OrdinalIgnoreCase) &&
                            (!onlyWhenUnloaded || slot.Scene.Source == null))
                        {
                            ReplaceSourceLocked(slot.Scene, source);
                            installed = true;
                            if (holdUntilFirstFrame)
                                slot.WakeHoldUntilMs = _engineClock.ElapsedMilliseconds + 2500L;
                            if (slot.Scene.IsWebWallpaper() && _sensors != null && _sensors.Available)
                                snapSensors = _sensors;
                            MarkSlotDirtyLocked(slot);
                        }
                    }
                    if (!installed)
                    {
                        try { source.Dispose(); } catch { }
                        source = null;
                        return;
                    }
                    if (snapSensors != null)
                        source.SetSensors(BuildSensorPayload(snapSensors));
                    source = null;
                }
                catch (Exception ex)
                {
                    if (source != null) { try { source.Dispose(); } catch { } }
                    Report(false, Loc.T("err.wallpaper") + ex.Message);
                }
                finally
                {
                    lock (_lock) { _respawningWallpapers.Remove(screenKey); }
                    SignalLoopWake();
                    SignalSensorWake();
                }
            });
            return true;
        }

        private static double SafeRound(double v, int digits)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return 0.0;
            return Math.Round(v, digits, MidpointRounding.AwayFromZero);
        }

        private static Dictionary<string, object> BuildSensorPayload(SensorReading r)
        {
            if (r == null) r = new SensorReading();
            var cpu = new Dictionary<string, object>
            {
                { "name", r.CpuName ?? "" },
                { "hasTemp", r.HasCpuTemp },
                { "tempC", SafeRound(r.CpuTempC, 1) },
                { "hasLoad", r.HasCpuLoad },
                { "load", SafeRound(r.CpuLoad, 1) },
                { "hasClock", r.HasCpuClock },
                { "clockMhz", SafeRound(r.CpuClockMhz, 0) },
                { "hasPower", r.HasCpuPower },
                { "powerW", SafeRound(r.CpuPowerW, 1) },
                { "coreLoads", r.CpuCoreLoads != null ? Array.ConvertAll(r.CpuCoreLoads, v => SafeRound(v, 1)) : new double[0] }
            };
            var gpu = new Dictionary<string, object>
            {
                { "name", r.GpuName ?? "" },
                { "hasTemp", r.HasGpuTemp },
                { "tempC", SafeRound(r.GpuTempC, 1) },
                { "hasHotSpot", r.HasGpuHotSpot },
                { "hotSpotC", SafeRound(r.GpuHotSpotC, 1) },
                { "hasLoad", r.HasGpuLoad },
                { "load", SafeRound(r.GpuLoad, 1) },
                { "hasClock", r.HasGpuClock },
                { "clockMhz", SafeRound(r.GpuClockMhz, 0) },
                { "hasMemClock", r.HasGpuMemClock },
                { "memClockMhz", SafeRound(r.GpuMemClockMhz, 0) },
                { "hasPower", r.HasGpuPower },
                { "powerW", SafeRound(r.GpuPowerW, 1) },
                { "hasVram", r.HasGpuVram },
                { "vramUsedMb", SafeRound(r.GpuVramUsedMb, 0) },
                { "vramTotalMb", SafeRound(r.GpuVramTotalMb, 0) },
                { "hasFan", r.HasGpuFan },
                { "fanRpm", SafeRound(r.GpuFanRpm, 0) },
                { "hasFanPct", r.HasGpuFanPct },
                { "fanPct", SafeRound(r.GpuFanPct, 0) }
            };
            var ram = new Dictionary<string, object>
            {
                { "hasLoad", r.HasRamLoad },
                { "load", SafeRound(r.RamLoad, 1) },
                { "usedGb", SafeRound(r.RamUsedGb, 2) },
                { "totalGb", SafeRound(r.RamTotalGb, 2) }
            };
            return new Dictionary<string, object>
            {
                { "available", r.Available },
                { "source", r.Source ?? "" },
                { "timestamp", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
                { "cpu", cpu },
                { "gpu", gpu },
                { "ram", ram }
            };
        }

        private static bool ShouldRefresh(long now, long last, int intervalMs)
        {
            return intervalMs != int.MaxValue && now - last >= intervalMs;
        }

        /// <summary>
        /// Zero-GDI+ wallpaper fast-path: returns true when the scene is a plain identity-transform wallpaper
        /// matching (targetW, targetH) and SHM pixels have been copied directly into bgraBuf.
        /// </summary>
        private bool TryAcquireDirectWallpaperBgra(LcdScene sceneRef, int targetW, int targetH, ref byte[] bgraBuf, ref ulong callerSeq, out long capturedVersion)
        {
            WallpaperFrameSource wpe = null;
            lock (_lock)
            {
                capturedVersion = sceneRef.Version;
                if (sceneRef.Background == BackgroundKind.Wallpaper &&
                    sceneRef.Overlays.Count == 0 &&
                    !sceneRef.RoundMask &&
                    sceneRef.Fit == FitMode.Fill &&
                    !sceneRef.FlipH &&
                    Math.Abs(sceneRef.Rotation) < 0.001 &&
                    Math.Abs(sceneRef.Scale - 1.0) < 0.001 &&
                    Math.Abs(sceneRef.PanX) < 0.0001 &&
                    Math.Abs(sceneRef.PanY) < 0.0001)
                {
                    wpe = sceneRef.Source as WallpaperFrameSource;
                }
            }
            if (wpe == null || wpe.RenderWidth != targetW || wpe.RenderHeight != targetH)
                return false;
            return wpe.TryCopyDirectBgra(ref bgraBuf, targetW, targetH, ref callerSeq);
        }

        private static byte[] RotateBgraIfNeeded(byte[] src, int canvasW, int canvasH, int rot, ref byte[] rotBuf)
        {
            if (rot == 0) return src;
            int totalBytes = canvasW * canvasH * 4;
            if (rotBuf == null || rotBuf.Length != totalBytes)
                rotBuf = new byte[totalBytes];
            PixelEncoders.RotateBgraInto(src, canvasW, canvasH, rot, rotBuf);
            return rotBuf;
        }

        private bool PushSlot(ScreenSlot slot, ILcdDriver driver, long now, bool shareWithPreview)
        {
            try
            {
                if (driver == null) return false;
                int wireW = Math.Max(1, driver.NativeWidth);
                int wireH = Math.Max(1, driver.NativeHeight);
                int rot = EffectiveRotation(slot.ScreenKey);
                int canvasW = (rot == 90 || rot == 270) ? wireH : wireW;
                int canvasH = (rot == 90 || rot == 270) ? wireW : wireH;
                bool prefersBitmap = driver.Capabilities != null && driver.Capabilities.PreferredInput == FrameInputFormat.GdiBitmap;
                string label = !string.IsNullOrEmpty(driver.DisplayName) ? driver.DisplayName : slot.ScreenKey;

                long ver;
                if (!prefersBitmap)
                {
                    ulong seq = slot.LastStreamedSourceSeq;
                    if (TryAcquireDirectWallpaperBgra(slot.Scene, canvasW, canvasH, ref slot.BgraBuf, ref seq, out ver))
                    {
                        slot.LastStreamedSourceSeq = seq;
                        if (shareWithPreview)
                            TryShareStreamedBgraWithPreview(slot.ScreenKey, slot.BgraBuf, canvasW, canvasH, now, seq, ver);
                        byte[] wireBgra = RotateBgraIfNeeded(slot.BgraBuf, canvasW, canvasH, rot, ref slot.RotBuf);
                        DirectSendResult fastRes = driver.PushBgra(wireBgra, wireW, wireH);
                        RecordSlotStatus(slot, fastRes.Success ? null : (label + ": " + fastRes.Message));
                        return fastRes.Success;
                    }
                }

                Bitmap bmp = RenderSceneObject(slot.Scene, canvasW, canvasH, ref slot.RenderBitmap, out ver);
                if (prefersBitmap)
                {
                    if (shareWithPreview)
                        TryShareStreamedBitmapWithPreview(slot.ScreenKey, bmp, canvasW, canvasH, now, slot.Scene.Source, ver);
                    DirectSendResult result;
                    if (rot == 0)
                    {
                        result = driver.PushBitmap(bmp);
                    }
                    else
                    {
                        using (Bitmap rotated = (Bitmap)bmp.Clone())
                        {
                            ApplyHardwareRotation(rotated, rot);
                            result = driver.PushBitmap(rotated);
                        }
                    }
                    RecordSlotStatus(slot, result.Success ? null : (label + ": " + result.Message));
                    return result.Success;
                }
                else
                {
                    byte[] canvasBgra = BgraFromBitmap(bmp, ref slot.BgraBuf);
                    if (shareWithPreview)
                        TryShareStreamedBgraWithPreview(slot.ScreenKey, canvasBgra, canvasW, canvasH, now, slot.Scene.Source != null ? slot.Scene.Source.FrameSequence : 0UL, ver);
                    byte[] wireBgra = RotateBgraIfNeeded(canvasBgra, canvasW, canvasH, rot, ref slot.RotBuf);
                    DirectSendResult result = driver.PushBgra(wireBgra, wireW, wireH);
                    RecordSlotStatus(slot, result.Success ? null : (label + ": " + result.Message));
                    return result.Success;
                }
            }
            catch (Exception ex)
            {
                string name = (driver != null && !string.IsNullOrEmpty(driver.DisplayName)) ? driver.DisplayName : slot.ScreenKey;
                RecordSlotStatus(slot, name + ": " + ex.Message);
                return false;
            }
        }

        private void RecordSlotStatus(ScreenSlot slot, string error)
        {
            string prev;
            lock (_lock)
            {
                prev = slot.HardwareError;
                slot.HardwareError = error;
            }
            if (!string.Equals(prev, error, StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(error))
                    AppLogger.Info("Hardware", "Screen[" + slot.ScreenKey + "] stream status OK");
                else
                    AppLogger.Warn("Hardware", "Screen[" + slot.ScreenKey + "] stream error: " + error);
                PublishCombinedStatus();
            }
        }

        private void PublishCombinedStatus()
        {
            string combined = null;
            bool isStreaming;
            lock (_lock)
            {
                isStreaming = _streaming;
                var errors = new List<string>();
                foreach (ScreenSlot slot in _slots.Values)
                {
                    if (slot.Target && !string.IsNullOrEmpty(slot.HardwareError))
                        errors.Add(slot.HardwareError);
                    if (!string.IsNullOrEmpty(slot.WallpaperError))
                        errors.Add(slot.WallpaperError);
                }
                if (errors.Count > 0) combined = string.Join(" | ", errors);
            }

            if (string.IsNullOrEmpty(combined))
                Report(true, isStreaming ? Loc.T("st.active") : Loc.T("st.ready"));
            else
                Report(false, combined);
        }

        // ---- scene rendering --------------------------------------------------------

        private static readonly Color BgTop = Color.FromArgb(11, 16, 32);
        private static readonly Color BgBottom = Color.FromArgb(20, 27, 45);
        private static readonly Color Muted = Color.FromArgb(150, 165, 190);

        private sealed class RenderGdiCache : IDisposable
        {
            public readonly SolidBrush BlackBrush = new SolidBrush(Color.Black);
            public readonly SolidBrush MutedBrush = new SolidBrush(Muted);
            public readonly SolidBrush LoadLowBrush = new SolidBrush(Color.FromArgb(63, 209, 139));
            public readonly SolidBrush LoadMidBrush = new SolidBrush(Color.FromArgb(245, 200, 80));
            public readonly SolidBrush LoadHighBrush = new SolidBrush(Color.FromArgb(255, 107, 129));
            public readonly Pen MutedPen = new Pen(Muted, 1f);
            public readonly StringFormat CenteredFormat = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };
            private readonly Dictionary<long, GraphicsPath> _maskPaths = new Dictionary<long, GraphicsPath>(8);
            private readonly Dictionary<int, Font> _fonts = new Dictionary<int, Font>(24);
            private readonly Dictionary<int, SolidBrush> _brushes = new Dictionary<int, SolidBrush>(16);

            public GraphicsPath GetCircularMaskPath(int w, int h)
            {
                long key = ((long)w << 32) | (uint)h;
                GraphicsPath path;
                if (!_maskPaths.TryGetValue(key, out path))
                {
                    if (_maskPaths.Count >= 16)
                    {
                        foreach (GraphicsPath old in _maskPaths.Values) { try { old.Dispose(); } catch { } }
                        _maskPaths.Clear();
                    }
                    float d = Math.Min(w, h);
                    float cx = (w - d) * 0.5f;
                    float cy = (h - d) * 0.5f;
                    path = new GraphicsPath(FillMode.Alternate);
                    path.AddRectangle(new RectangleF(-1f, -1f, w + 2f, h + 2f));
                    path.AddEllipse(cx, cy, d, d);
                    _maskPaths[key] = path;
                }
                return path;
            }

            public Font GetOverlayFont(float px, FontStyle style)
            {
                int qPx = Math.Max(7, (int)Math.Round(px * 2f)); // 0.5px buckets
                int key = (qPx << 4) | ((int)style & 0xF);
                Font f;
                if (!_fonts.TryGetValue(key, out f))
                {
                    if (_fonts.Count >= 64)
                    {
                        foreach (Font old in _fonts.Values) { try { old.Dispose(); } catch { } }
                        _fonts.Clear();
                    }
                    f = new Font("Segoe UI", qPx * 0.5f, style, GraphicsUnit.Pixel);
                    _fonts[key] = f;
                }
                return f;
            }

            public SolidBrush GetBrush(Color c)
            {
                int argb = c.ToArgb();
                SolidBrush b;
                if (!_brushes.TryGetValue(argb, out b))
                {
                    if (_brushes.Count >= 32)
                    {
                        foreach (SolidBrush old in _brushes.Values) { try { old.Dispose(); } catch { } }
                        _brushes.Clear();
                    }
                    b = new SolidBrush(c);
                    _brushes[argb] = b;
                }
                return b;
            }

            public void Dispose()
            {
                try { BlackBrush.Dispose(); } catch { }
                try { MutedBrush.Dispose(); } catch { }
                try { LoadLowBrush.Dispose(); } catch { }
                try { LoadMidBrush.Dispose(); } catch { }
                try { LoadHighBrush.Dispose(); } catch { }
                try { MutedPen.Dispose(); } catch { }
                try { CenteredFormat.Dispose(); } catch { }
                foreach (GraphicsPath p in _maskPaths.Values) { try { p.Dispose(); } catch { } }
                _maskPaths.Clear();
                foreach (Font f in _fonts.Values) { try { f.Dispose(); } catch { } }
                _fonts.Clear();
                foreach (SolidBrush b in _brushes.Values) { try { b.Dispose(); } catch { } }
                _brushes.Clear();
            }
        }

        [ThreadStatic]
        private static RenderGdiCache _gdiCache;

        private static RenderGdiCache Gdi
        {
            get
            {
                RenderGdiCache c = _gdiCache;
                if (c == null) _gdiCache = c = new RenderGdiCache();
                return c;
            }
        }

        internal Bitmap RenderSceneForTest(string screenKey, int w, int h)
        {
            long ignoredVer;
            Bitmap owned = null;
            return RenderSceneObject(Scene(screenKey), w, h, ref owned, out ignoredVer);
        }

        private Bitmap RenderSceneObject(LcdScene sceneRef, int w, int h, ref Bitmap reusableBmp, out long capturedVersion)
        {
            // Snapshot scene fields + overlay copies under lock, then render unlocked.
            // Because old IBackgroundSource instances are disposed only on the Loop thread at tick boundary,
            // the captured source reference remains valid for the duration of this render call.
            BackgroundKind bg; Color bgColor; Color accentColor; string dashboardId; bool roundMask;
            IBackgroundSource bgSource;
            double rotation; bool flip; double scale, scaleX, scaleY, panX, panY; FitMode fit;
            List<Overlay> overlays = null;
            SensorReading sensors;
            lock (_lock)
            {
                LcdScene scene = sceneRef;
                capturedVersion = scene.Version;
                bg = scene.Background; bgColor = scene.BgColor;
                accentColor = scene.AccentColor;
                dashboardId = scene.DashboardId;
                roundMask = scene.RoundMask;
                rotation = scene.Rotation; flip = scene.FlipH; scale = scene.Scale; scaleX = scene.ScaleX; scaleY = scene.ScaleY; panX = scene.PanX; panY = scene.PanY; fit = scene.Fit;
                bgSource = (bg == BackgroundKind.Image || bg == BackgroundKind.Gif || bg == BackgroundKind.Wallpaper) ? scene.Source : null;
                if (scene.Overlays.Count > 0)
                {
                    overlays = new List<Overlay>(scene.Overlays.Count);
                    for (int i = 0; i < scene.Overlays.Count; i++)
                        overlays.Add(scene.Overlays[i].Clone());
                }
                sensors = _sensors;
            }

            Image sourceFrame = null;
            if (bgSource != null)
            {
                sourceFrame = bgSource.AcquireFrame();
                bgSource.MarkFrameConsumed();
            }

            bool opaqueFullBleedMedia = sourceFrame != null
                && (bg == BackgroundKind.Wallpaper || !Image.IsAlphaPixelFormat(sourceFrame.PixelFormat))
                && (fit == FitMode.Fill || fit == FitMode.Stretch)
                && Math.Abs(rotation) < 0.001
                && Math.Abs(panX) < 0.0001
                && Math.Abs(panY) < 0.0001
                && scale >= 1.0
                && (fit != FitMode.Stretch || (scaleX >= 1.0 && scaleY >= 1.0));

            if (reusableBmp == null || reusableBmp.Width != w || reusableBmp.Height != h || reusableBmp.PixelFormat != PixelFormat.Format32bppPArgb)
            {
                if (reusableBmp != null) { try { reusableBmp.Dispose(); } catch { } }
                reusableBmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            }
            Bitmap bmp = reusableBmp;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = (bg == BackgroundKind.Wallpaper || bg == BackgroundKind.Gif)
                    ? InterpolationMode.Bilinear
                    : InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;

                if (bg == BackgroundKind.Dashboard)
                {
                    DashboardRenderer.Render(g, dashboardId, sensors, accentColor, w, h, roundMask);
                }
                else if (bg == BackgroundKind.Color)
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.FillRectangle(Gdi.GetBrush(bgColor), 0, 0, w, h);
                    g.CompositingMode = CompositingMode.SourceOver;
                }
                else if (!opaqueFullBleedMedia)
                {
                    using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, 0, w, h), BgTop, BgBottom, 90f))
                        g.FillRectangle(b, 0, 0, w, h);
                }

                if (sourceFrame != null)
                {
                    if (opaqueFullBleedMedia)
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        DrawTransformed(g, sourceFrame, w, h, rotation, flip, scale, scaleX, scaleY, panX, panY, fit);
                        g.CompositingMode = CompositingMode.SourceOver;
                    }
                    else
                    {
                        DrawTransformed(g, sourceFrame, w, h, rotation, flip, scale, scaleX, scaleY, panX, panY, fit);
                    }
                }

                if (overlays != null && overlays.Count > 0)
                {
                    DateTime nowLocal = DateTime.Now;
                    for (int i = 0; i < overlays.Count; i++)
                        DrawOverlay(g, overlays[i], sensors, nowLocal, w, h);
                }

                if (roundMask)
                    ApplyCircularMask(g, w, h);
            }
            return bmp;
        }

        private static void ApplyCircularMask(Graphics g, int w, int h)
        {
            g.FillPath(Gdi.BlackBrush, Gdi.GetCircularMaskPath(w, h));
        }

        private static void DrawTransformed(Graphics g, Image src, int w, int h, double rotation, bool flip,
                                            double scale, double scaleX, double scaleY, double panX, double panY, FitMode fit)
        {
            double userScale = scale <= 0 ? 0.01 : scale;
            float dw, dh;
            if (fit == FitMode.Stretch)
            {
                double sx = scaleX <= 0 ? 1.0 : scaleX;
                double sy = scaleY <= 0 ? 1.0 : scaleY;
                dw = (float)(w * userScale * sx);
                dh = (float)(h * userScale * sy);
            }
            else
            {
                double baseScale = fit == FitMode.Fill
                    ? Math.Max((double)w / src.Width, (double)h / src.Height)
                    : Math.Min((double)w / src.Width, (double)h / src.Height);
                double sc = baseScale * userScale;
                dw = (float)(src.Width * sc);
                dh = (float)(src.Height * sc);
            }

            // Fast identity path without GraphicsState save/restore overhead.
            if (!flip && Math.Abs(rotation) < 0.001 && Math.Abs(panX) < 0.0001 && Math.Abs(panY) < 0.0001)
            {
                g.DrawImage(src, (w - dw) * 0.5f, (h - dh) * 0.5f, dw, dh);
                return;
            }

            GraphicsState state = g.Save();
            g.TranslateTransform((float)(w / 2.0 + panX * w), (float)(h / 2.0 + panY * h));
            if (Math.Abs(rotation) >= 0.001) g.RotateTransform((float)rotation);
            if (flip) g.ScaleTransform(-1f, 1f);
            g.DrawImage(src, -dw / 2f, -dh / 2f, dw, dh);
            g.Restore(state);
        }

        private static void DrawOverlay(Graphics g, Overlay o, SensorReading sensors, DateTime nowLocal, int w, int h)
        {
            string value = OverlayValue(o, sensors, nowLocal);
            string label = o.ShowLabel ? OverlayLabel(o) : "";
            float fontPx = Math.Max(8f, (float)(o.Size * h));
            float cx = (float)(o.X * w);
            float cy = (float)(o.Y * h);
            RenderGdiCache gdi = Gdi;

            GraphicsState st = g.Save();
            g.TranslateTransform(cx, cy);
            if (o.Rotation != 0) g.RotateTransform((float)o.Rotation);
            if (label.Length > 0)
            {
                float labelPx = Math.Max(7f, fontPx * 0.32f);
                DrawCenteredAt(g, label, gdi.GetOverlayFont(labelPx, FontStyle.Regular), gdi.MutedBrush, 0f, -fontPx * 0.55f, w, h);
            }
            if (o.Kind == OverlayKind.CpuCores)
            {
                DrawCoreBars(g, o, sensors, h);
            }
            else
            {
                DrawCenteredAt(g, value, gdi.GetOverlayFont(fontPx, FontStyle.Bold), gdi.GetBrush(o.Color), 0f, 0f, w, h);
            }
            g.Restore(st);
        }

        private static void DrawCoreBars(Graphics g, Overlay o, SensorReading s, int h)
        {
            RenderGdiCache gdi = Gdi;
            double[] loads = s != null ? s.CpuCoreLoads : null;
            int n = loads != null ? loads.Length : 0;
            float boxH = Math.Max(10f, (float)(o.Size * h));
            if (n == 0)
            {
                DrawCenteredAt(g, "CPU --", gdi.GetOverlayFont(Math.Max(8f, boxH * 0.5f), FontStyle.Bold), gdi.MutedBrush, 0f, 0f, 4000, 4000);
                return;
            }
            float barW = boxH * 0.16f;
            float gap = barW * 0.45f;
            float totalW = n * barW + (n - 1) * gap;
            float left = -totalW / 2f;
            float bottom = boxH / 2f;
            g.DrawLine(gdi.MutedPen, left, bottom, left + totalW, bottom);
            for (int i = 0; i < n; i++)
            {
                double load = loads[i];
                if (load < 0) load = 0; else if (load > 100) load = 100;
                float bh = (float)(load / 100.0) * boxH;
                float x = left + i * (barW + gap);
                SolidBrush br = load < 50 ? gdi.LoadLowBrush : (load < 80 ? gdi.LoadMidBrush : gdi.LoadHighBrush);
                g.FillRectangle(br, x, bottom - bh, barW, bh);
            }
        }

        private static void DrawCenteredAt(Graphics g, string text, Font font, Brush brush, float cx, float cy, int w, int h)
        {
            g.DrawString(text, font, brush, new RectangleF(cx - w, cy - h, w * 2f, h * 2f), Gdi.CenteredFormat);
        }

        private static string OverlayValue(Overlay o, SensorReading s, DateTime nowLocal)
        {
            switch (o.Kind)
            {
                case OverlayKind.Text: return o.Text;
                case OverlayKind.CpuTemp: return s != null && s.HasCpuTemp ? Round(s.CpuTempC) + "°C" : "--";
                case OverlayKind.GpuTemp: return s != null && s.HasGpuTemp ? Round(s.GpuTempC) + "°C" : "--";
                case OverlayKind.CpuLoad: return s != null && s.HasCpuLoad ? Round(s.CpuLoad) + "%" : "--";
                case OverlayKind.GpuLoad: return s != null && s.HasGpuLoad ? Round(s.GpuLoad) + "%" : "--";
                case OverlayKind.CpuClock: return s != null && s.HasCpuClock ? (s.CpuClockMhz / 1000.0).ToString("0.0") + " GHz" : "--";
                case OverlayKind.GpuClock: return s != null && s.HasGpuClock ? Round(s.GpuClockMhz) + " MHz" : "--";
                case OverlayKind.CpuPower: return s != null && s.HasCpuPower ? Round(s.CpuPowerW) + " W" : "--";
                case OverlayKind.GpuPower: return s != null && s.HasGpuPower ? Round(s.GpuPowerW) + " W" : "--";
                case OverlayKind.GpuVram: return s != null && s.HasGpuVram ? (s.GpuVramUsedMb / 1024.0).ToString("0.0") + " GB" : "--";
                case OverlayKind.RamLoad: return s != null && s.HasRamLoad ? Round(s.RamLoad) + "%" : "--";
                case OverlayKind.GpuFan: return s != null && s.HasGpuFan ? Round(s.GpuFanRpm) + " RPM" : "--";
                case OverlayKind.CpuCores: return "";
                case OverlayKind.Clock: return nowLocal.ToString("HH:mm:ss");
                case OverlayKind.Date: return nowLocal.ToString("ddd dd MMM");
            }
            return "";
        }

        private static string OverlayLabel(Overlay o)
        {
            switch (o.Kind)
            {
                case OverlayKind.CpuTemp: return "CPU";
                case OverlayKind.GpuTemp: return "GPU";
                case OverlayKind.CpuLoad: return "CPU";
                case OverlayKind.GpuLoad: return "GPU";
                case OverlayKind.CpuClock: return "CPU CLOCK";
                case OverlayKind.GpuClock: return "GPU CLOCK";
                case OverlayKind.CpuPower: return "CPU";
                case OverlayKind.GpuPower: return "GPU";
                case OverlayKind.GpuVram: return "VRAM";
                case OverlayKind.RamLoad: return "RAM";
                case OverlayKind.GpuFan: return "VENTOLA";
                case OverlayKind.CpuCores: return "CORE CPU";
                default: return "";
            }
        }

        private static string Round(double v) { return ((int)Math.Round(v, MidpointRounding.AwayFromZero)).ToString(); }

        // ---- pixel access -----------------------------------------------------------

        private static byte[] BgraFromBitmap(Bitmap bmp, ref byte[] buffer)
        {
            PixelFormat lockFmt = bmp.PixelFormat == PixelFormat.Format32bppPArgb
                ? PixelFormat.Format32bppPArgb
                : PixelFormat.Format32bppArgb;
            Rectangle rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, lockFmt);
            try
            {
                int rowBytes = bmp.Width * 4;
                int totalBytes = rowBytes * bmp.Height;
                if (buffer == null || buffer.Length != totalBytes)
                    buffer = new byte[totalBytes];
                if (data.Stride == rowBytes)
                {
                    Marshal.Copy(data.Scan0, buffer, 0, totalBytes);
                }
                else
                {
                    for (int y = 0; y < bmp.Height; y++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), buffer, y * rowBytes, rowBytes);
                }
                return buffer;
            }
            finally { bmp.UnlockBits(data); }
        }

        // ---- status -----------------------------------------------------------------

        private void Report(bool ok, string message)
        {
            bool changed;
            lock (_lock) { changed = message != _status || ok != _statusOk; _status = message; _statusOk = ok; }
            Action<bool, string> handler = StatusChanged;
            if (changed && handler != null) handler(ok, message);
        }
    }
}
