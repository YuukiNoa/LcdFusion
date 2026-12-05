using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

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

    // Everything shown on one LCD: a background plus movable overlays.
    internal sealed class LcdScene
    {
        public BackgroundKind Background = BackgroundKind.None;
        public string MediaName = "";
        public string MediaPath = "";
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

        public int PreviewIntervalMs()
        {
            return RefreshIntervalMs(33);
        }

        public int StreamIntervalMs(ScreenId screen)
        {
            int dynamicMs = screen == ScreenId.BoWei ? 33 : (screen == ScreenId.Valkyrie ? 40 : 150);
            return RefreshIntervalMs(dynamicMs);
        }

        public int TargetRendererFps(ScreenId screen)
        {
            switch (screen)
            {
                case ScreenId.BoWei: return 30;
                case ScreenId.Valkyrie: return 25;
                case ScreenId.Thermalright: return 10;
                default: return 25;
            }
        }

        private int RefreshIntervalMs(int dynamicIntervalMs)
        {
            if (Background == BackgroundKind.Gif || Background == BackgroundKind.Wallpaper) return dynamicIntervalMs;
            if (Background == BackgroundKind.Dashboard) return 1500;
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

    // Renders each LCD's scene independently and streams it, with a live preview
    // of whichever LCD is being edited.
    internal sealed partial class ContentEngine
    {
        private readonly object _lock = new object();
        private readonly object _previewLock = new object();
        private readonly Stopwatch _engineClock = Stopwatch.StartNew();
        private readonly AutoResetEvent _sensorWake = new AutoResetEvent(false);
        private Thread _thread;
        private Thread _sensorThread;
        private volatile bool _alive;
        private volatile bool _streaming;

        private readonly LcdScene _valk = new LcdScene();
        private readonly LcdScene _bowei = new LcdScene();
        private readonly LcdScene _thermal = new LcdScene();
        private readonly List<IBackgroundSource> _pendingDispose = new List<IBackgroundSource>();
        private string _wallpaperRendererPath = "";
        private string _wallpaperAssetsDir = "";
        private string _wallpaperGpuKey = GpuCatalog.AutoKey;
        private GpuAdapterInfo _wallpaperGpu;
        private bool _reloadWallpapersRequested;
        private int _wallpaperMaxFps = 0;         // 0 = per-screen default
        private int _wallpaperRenderScale = 100;  // 50..100 (%)
        private readonly ulong[] _lastStreamedSeq = new ulong[3];
        private ulong _lastPreviewSeq;
        private ScreenId _lastPreviewSeqScreen = ScreenId.Valkyrie;
        private ScreenOffBehavior _screenOffBehavior = ScreenOffBehavior.RunNormally;
        private bool _displayOff;
        private ScreenOffBehavior _appliedDisplayOffMode = ScreenOffBehavior.RunNormally;
        private readonly long[] _wakeHoldUntilMs = new long[3];
        private bool _targetValk = true;
        private bool _targetBoWei;
        private bool _targetThermal;
        private int _valkRotation = -1; // -1 = auto (90° for 360x960 landscape secondary screen)
        private int _boweiRotation;
        private int _thermalRotation;
        private ScreenId _previewScreen = ScreenId.Valkyrie;
        private bool _previewEnabled = true;

        private SensorReading _sensors = new SensorReading();
        private byte[] _previewFront;
        private byte[] _previewBack;
        private int _previewWidth;
        private int _previewHeight;
        private long _previewSeq;
        private byte[] _valkBgraBuf;
        private byte[] _boweiBgraBuf;
        private bool _dirtyValk = true, _dirtyBoWei = true, _dirtyThermal = true, _dirtyPreview = true;
        private bool _valkNeedsRetry, _boweiNeedsRetry, _thermalNeedsRetry;

        private string _valkError, _boweiError, _thermalError;
        private string _valkWpeError, _boweiWpeError, _thermalWpeError;
        private string _status = "Pronto";
        private bool _statusOk = true;
        public Action<bool, string> StatusChanged;

        public ContentEngine(int valkRotation = -1, int boweiRotation = 0, int thermalRotation = 0)
        {
            _valkRotation = NormalizeRotationSetting(valkRotation, true);
            _boweiRotation = NormalizeRotationSetting(boweiRotation, false);
            _thermalRotation = NormalizeRotationSetting(thermalRotation, false);

            // Default each screen to the built-in adaptive Glacier Ring dashboard.
            InitDefaultScene(_valk);
            InitDefaultScene(_bowei);
            InitDefaultScene(_thermal);
        }

        private static void InitDefaultScene(LcdScene scene)
        {
            scene.Background = BackgroundKind.Dashboard;
            scene.DashboardId = DashboardRenderer.DefaultId;
            scene.AccentColor = Color.FromArgb(94, 139, 255);
            scene.BgColor = Color.FromArgb(11, 13, 18);
            scene.Fit = FitMode.Fill;
            scene.Overlays.Clear();
        }

        private static int NormalizeRotationSetting(int degrees, bool allowAuto)
        {
            if (allowAuto && degrees < 0) return -1;
            int r = ((degrees % 360) + 360) % 360;
            if (r == 90 || r == 180 || r == 270) return r;
            return 0;
        }

        public int EffectiveRotation(ScreenId screen)
        {
            int raw;
            lock (_lock)
            {
                switch (screen)
                {
                    case ScreenId.BoWei: raw = _boweiRotation; break;
                    case ScreenId.Thermalright: raw = _thermalRotation; break;
                    default: raw = _valkRotation; break;
                }
            }
            if (screen == ScreenId.Valkyrie && raw < 0)
            {
                // The 360x960 secondary display is physically mounted landscape (960x360, wire rotated 90° CCW).
                // Rotating the 960x360 canvas 90° CW before sending makes the physical display upright.
                return (ValkyrieDirectService.Width == 360 && ValkyrieDirectService.Height == 960) ? 90 : 0;
            }
            return raw < 0 ? 0 : raw;
        }

        public void SetScreenRotation(ScreenId screen, int degrees)
        {
            int norm = NormalizeRotationSetting(degrees, screen == ScreenId.Valkyrie);
            lock (_lock)
            {
                switch (screen)
                {
                    case ScreenId.BoWei: _boweiRotation = norm; break;
                    case ScreenId.Thermalright: _thermalRotation = norm; break;
                    default: _valkRotation = norm; break;
                }
                MarkDirty(screen);
            }
        }

        public void CanvasSize(ScreenId screen, out int width, out int height)
        {
            int wireW, wireH;
            NativeSize(screen, out wireW, out wireH);
            int rot = EffectiveRotation(screen);
            if (rot == 90 || rot == 270)
            {
                width = wireH;
                height = wireW;
            }
            else
            {
                width = wireW;
                height = wireH;
            }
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
            _sensorWake.Set();
        }

        public void Shutdown()
        {
            _alive = false; _streaming = false;
            _sensorWake.Set();
            try { ValkyrieDirectService.Stop(); } catch { }
            try { BoWeiDirectService.Stop(); } catch { }
            try { ThermalrightDirectService.Stop(); } catch { }
            try { ShutdownDynamic(); } catch { }
            Thread thread = _thread;
            if (thread != null && thread != Thread.CurrentThread) thread.Join(2000);
            Thread sensorThread = _sensorThread;
            if (sensorThread != null && sensorThread != Thread.CurrentThread) sensorThread.Join(2000);
            ProcessScheduling.SetHighPerformanceMode(false);
            lock (_lock)
            {
                _valk.DisposeSources();
                _bowei.DisposeSources();
                _thermal.DisposeSources();
                DisposeDynamicSourcesLocked();
                DrainPendingDisposeLocked();
            }
        }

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
            lock (_lock)
            {
                _wallpaperRendererPath = rendererPath ?? "";
                _wallpaperAssetsDir = assetsDir ?? "";
            }
        }

        public void SetWallpaperGpu(string gpuKey, List<GpuAdapterInfo> knownGpus = null)
        {
            string norm = GpuCatalog.NormalizeKey(gpuKey);
            GpuAdapterInfo resolved = GpuCatalog.Resolve(norm, knownGpus);
            lock (_lock)
            {
                bool changed = !string.Equals(_wallpaperGpuKey, norm, StringComparison.OrdinalIgnoreCase);
                _wallpaperGpuKey = norm;
                _wallpaperGpu = resolved;
                bool hasActiveWallpaper = _valk.Source is WallpaperFrameSource
                    || _bowei.Source is WallpaperFrameSource
                    || _thermal.Source is WallpaperFrameSource
                    || HasActiveDynamicWallpaperLocked();
                if (changed && hasActiveWallpaper) _reloadWallpapersRequested = true;
            }
        }

        public void SetScreenOffBehavior(ScreenOffBehavior behavior)
        {
            lock (_lock)
            {
                _screenOffBehavior = behavior;
            }
            _sensorWake.Set();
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
                _dirtyValk = true;
                _dirtyBoWei = true;
                _dirtyThermal = true;
                _dirtyPreview = true;
                MarkAllDynamicAndPreviewsDirtyLocked();
            }
        }

        public int EffectiveWallpaperFps(ScreenId screen)
        {
            int baseFps;
            int cap;
            lock (_lock)
            {
                baseFps = Scene(screen).TargetRendererFps(screen);
                cap = _wallpaperMaxFps;
            }
            return (cap > 0 && cap < baseFps) ? cap : baseFps;
        }

        public void EffectiveWallpaperRenderSize(ScreenId screen, out int width, out int height)
        {
            int cw, ch;
            CanvasSize(screen, out cw, out ch);
            int scalePct;
            lock (_lock) { scalePct = _wallpaperRenderScale; }
            if (scalePct >= 100)
            {
                width = cw;
                height = ch;
                return;
            }
            double s = scalePct / 100.0;
            int w = (int)Math.Round(cw * s);
            int h = (int)Math.Round(ch * s);
            w = Math.Max(64, (w + 1) & ~1);
            h = Math.Max(64, (h + 1) & ~1);
            if (w > cw) w = cw;
            if (h > ch) h = ch;
            width = w;
            height = h;
        }

        public void SetDisplayOff(bool off)
        {
            lock (_lock)
            {
                _displayOff = off;
            }
            _sensorWake.Set();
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

        private void DrainPendingDisposeLocked()
        {
            if (_pendingDispose.Count == 0) return;
            for (int i = 0; i < _pendingDispose.Count; i++)
            {
                try { _pendingDispose[i].Dispose(); } catch { }
            }
            _pendingDispose.Clear();
        }

        // ---- editing API ------------------------------------------------------------

        public LcdScene Scene(ScreenId screen)
        {
            switch (screen)
            {
                case ScreenId.BoWei: return _bowei;
                case ScreenId.Thermalright: return _thermal;
                default: return _valk;
            }
        }

        public static void NativeSize(ScreenId screen, out int width, out int height)
        {
            switch (screen)
            {
                case ScreenId.BoWei:
                    width = BoWeiDirectService.Width;
                    height = BoWeiDirectService.Height;
                    break;
                case ScreenId.Thermalright:
                    width = ThermalrightDirectService.CanvasWidth;
                    height = ThermalrightDirectService.CanvasHeight;
                    break;
                default:
                    width = ValkyrieDirectService.Width;
                    height = ValkyrieDirectService.Height;
                    break;
            }
        }

        public void InvalidateScreen(ScreenId screen)
        {
            lock (_lock) { MarkDirty(screen); }
        }

        public void Edit(ScreenId screen, Action<LcdScene> mutation)
        {
            lock (_lock)
            {
                mutation(Scene(screen));
                MarkDirty(screen);
            }
        }

        public bool LoadImage(ScreenId screen, string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                Image loaded;
                using (MemoryStream ms = new MemoryStream(bytes))
                using (Image tmp = Image.FromStream(ms)) loaded = new Bitmap(tmp);
                lock (_lock)
                {
                    LcdScene scene = Scene(screen);
                    ReplaceSourceLocked(scene, new StaticImageSource(loaded));
                    scene.MediaBytes = bytes;
                    scene.MediaName = Path.GetFileName(path);
                    scene.MediaPath = path;
                    scene.WallpaperType = "";
                    scene.WallpaperProps.Clear();
                    scene.Background = BackgroundKind.Image;
                    scene.Scale = 1.0; scene.ScaleX = 1.0; scene.ScaleY = 1.0; scene.PanX = 0; scene.PanY = 0; scene.Rotation = 0; scene.FlipH = false;
                    MarkDirty(screen);
                }
                return true;
            }
            catch (Exception ex) { Report(false, Loc.T("err.image") + ex.Message); return false; }
        }

        public bool LoadGif(ScreenId screen, string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                GifState loaded = GifState.LoadBytes(bytes);
                lock (_lock)
                {
                    LcdScene scene = Scene(screen);
                    ReplaceSourceLocked(scene, loaded);
                    scene.MediaBytes = bytes;
                    scene.MediaName = Path.GetFileName(path);
                    scene.MediaPath = path;
                    scene.WallpaperType = "";
                    scene.WallpaperProps.Clear();
                    scene.Background = BackgroundKind.Gif;
                    scene.Scale = 1.0; scene.ScaleX = 1.0; scene.ScaleY = 1.0; scene.PanX = 0; scene.PanY = 0; scene.Rotation = 0; scene.FlipH = false;
                    MarkDirty(screen);
                }
                return true;
            }
            catch (Exception ex) { Report(false, Loc.T("err.gif") + ex.Message); return false; }
        }

        public bool LoadWallpaper(ScreenId screen, string wallpaperDir, Dictionary<string, string> initialProps = null)
        {
            try
            {
                WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(wallpaperDir);
                if (entry == null)
                    throw new DirectoryNotFoundException(wallpaperDir ?? "");

                string rendererExe = ResolvedWallpaperRendererPath();
                if (string.IsNullOrEmpty(rendererExe))
                    throw new FileNotFoundException(Loc.T("err.wpeNoRenderer"));

                string assetsDir = ResolvedWallpaperAssetsDir();
                int rw, rh;
                EffectiveWallpaperRenderSize(screen, out rw, out rh);
                int fps = EffectiveWallpaperFps(screen);

                Dictionary<string, object> typedProps = WallpaperCatalog.ConvertPropsToTypedMap(initialProps, entry.Properties);
                Dictionary<string, object> gpuPayload = SnapshotWallpaperGpuPayload();
                WallpaperFrameSource source = new WallpaperFrameSource(screen, rendererExe, entry.Directory, assetsDir, rw, rh, fps, typedProps, gpuPayload);
                SensorReading snapSensors = null;
                lock (_lock)
                {
                    LcdScene scene = Scene(screen);
                    ReplaceSourceLocked(scene, source);
                    scene.MediaBytes = null;
                    scene.MediaName = entry.DisplayTitle;
                    scene.MediaPath = entry.Directory;
                    scene.WallpaperType = entry.Type ?? "scene";
                    scene.WallpaperProps.Clear();
                    if (initialProps != null)
                    {
                        foreach (KeyValuePair<string, string> kv in initialProps)
                            if (!string.IsNullOrEmpty(kv.Key)) scene.WallpaperProps[kv.Key] = kv.Value ?? "";
                    }
                    scene.Background = BackgroundKind.Wallpaper;
                    scene.Scale = 1.0; scene.ScaleX = 1.0; scene.ScaleY = 1.0; scene.PanX = 0; scene.PanY = 0; scene.Rotation = 0; scene.FlipH = false;
                    scene.Fit = FitMode.Fill;
                    if (scene.IsWebWallpaper() && _sensors != null && _sensors.Available)
                        snapSensors = _sensors;
                    MarkDirty(screen);
                }
                if (snapSensors != null)
                    source.SetSensors(BuildSensorPayload(snapSensors));
                return true;
            }
            catch (Exception ex)
            {
                Report(false, Loc.T("err.wallpaper") + ex.Message);
                return false;
            }
        }

        public void SetWallpaperProperties(ScreenId screen, Dictionary<string, string> overrides, List<WallpaperPropertyDef> defs = null)
        {
            if (overrides == null) return;
            WallpaperFrameSource wpe;
            string mediaPath;
            lock (_lock)
            {
                LcdScene scene = Scene(screen);
                if (scene.Background != BackgroundKind.Wallpaper) return;
                foreach (KeyValuePair<string, string> kv in overrides)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    scene.WallpaperProps[kv.Key] = kv.Value ?? "";
                }
                wpe = scene.Source as WallpaperFrameSource;
                mediaPath = scene.MediaPath;
                MarkDirty(screen);
            }
            if (wpe == null) return;
            if (defs == null && !string.IsNullOrEmpty(mediaPath))
            {
                WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(mediaPath);
                if (entry != null) defs = entry.Properties;
            }
            wpe.SetProperties(WallpaperCatalog.ConvertPropsToTypedMap(overrides, defs));
        }

        public void ResetWallpaperProperties(ScreenId screen, List<WallpaperPropertyDef> defs)
        {
            var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (defs != null)
            {
                foreach (WallpaperPropertyDef d in defs)
                    if (!string.IsNullOrEmpty(d.Key)) defaults[d.Key] = d.DefaultValue ?? "";
            }
            WallpaperFrameSource wpe;
            lock (_lock)
            {
                LcdScene scene = Scene(screen);
                scene.WallpaperProps.Clear();
                wpe = scene.Source as WallpaperFrameSource;
                MarkDirty(screen);
            }
            if (wpe != null && defaults.Count > 0)
                wpe.SetProperties(WallpaperCatalog.ConvertPropsToTypedMap(defaults, defs));
        }

        public void SetBackgroundKind(ScreenId screen, BackgroundKind kind)
        {
            lock (_lock)
            {
                LcdScene scene = Scene(screen);
                if (kind == BackgroundKind.None || kind == BackgroundKind.Color || kind == BackgroundKind.Dashboard)
                {
                    ReplaceSourceLocked(scene, null);
                    scene.MediaBytes = null; scene.MediaName = ""; scene.MediaPath = ""; scene.WallpaperType = "";
                    scene.WallpaperProps.Clear();
                }
                scene.Background = kind;
                MarkDirty(screen);
            }
        }

        public void SetTargets(bool valkyrie, bool bowei, bool thermalright)
        {
            bool stopValk, stopBoWei, stopThermal;
            lock (_lock)
            {
                stopValk = _targetValk && !valkyrie;
                stopBoWei = _targetBoWei && !bowei;
                stopThermal = _targetThermal && !thermalright;
                _targetValk = valkyrie;
                _targetBoWei = bowei;
                _targetThermal = thermalright;
                if (!valkyrie) _valkError = null; else _dirtyValk = true;
                if (!bowei) _boweiError = null; else _dirtyBoWei = true;
                if (!thermalright) _thermalError = null; else _dirtyThermal = true;
            }
            if (stopValk) try { ValkyrieDirectService.Stop(); } catch { }
            if (stopBoWei) try { BoWeiDirectService.Stop(); } catch { }
            if (stopThermal) try { ThermalrightDirectService.Stop(); } catch { }
        }

        public void SetPreviewTarget(ScreenId screen)
        {
            lock (_lock) { _previewScreen = screen; _dirtyPreview = true; }
        }

        public void SetPreviewEnabled(bool enabled)
        {
            lock (_lock)
            {
                _previewEnabled = enabled;
                if (enabled)
                {
                    _dirtyPreview = true;
                    MarkAllPreviewSlotsDirtyLocked();
                }
            }
            if (enabled) _sensorWake.Set();
        }

        public ScreenId PreviewScreen { get { lock (_lock) { return _previewScreen; } } }

        public void StartStreaming()
        {
            _streaming = true;
            lock (_lock)
            {
                _valkError = null; _boweiError = null; _thermalError = null;
                MarkDirty(ScreenId.Valkyrie);
                MarkDirty(ScreenId.BoWei);
                MarkDirty(ScreenId.Thermalright);
            }
            Start();
        }

        public void StopStreaming()
        {
            _streaming = false;
            lock (_lock) { _valkError = null; _boweiError = null; _thermalError = null; }
            try { ValkyrieDirectService.Stop(); } catch { }
            try { BoWeiDirectService.Stop(); } catch { }
            try { ThermalrightDirectService.Stop(); } catch { }
            try { ShutdownDynamic(); } catch { }
            Report(true, Loc.T("st.stopped"));
        }

        public bool IsStreaming { get { return _streaming; } }

        public bool TryConsumePreview(ref long lastSeq, Action<byte[], int, int, int> consumer)
        {
            if (consumer == null) return false;
            lock (_previewLock)
            {
                if (_previewSeq == 0 || _previewSeq == lastSeq || _previewFront == null || _previewWidth <= 0 || _previewHeight <= 0)
                    return false;
                consumer(_previewFront, _previewWidth, _previewHeight, _previewWidth * 4);
                lastSeq = _previewSeq;
                return true;
            }
        }

        // ---- profiles ---------------------------------------------------------------

        public ProfileData Capture(bool targetValk, bool targetBoWei, bool targetThermal, ScreenId activeScreen)
        {
            lock (_lock)
            {
                var p = new ProfileData
                {
                    Valk = ToData(_valk),
                    BoWei = ToData(_bowei),
                    Thermal = ToData(_thermal),
                    TargetValk = targetValk,
                    TargetBoWei = targetBoWei,
                    TargetThermal = targetThermal,
                    ActiveValk = activeScreen == ScreenId.Valkyrie,
                    ActiveScreen = (int)activeScreen,
                    ActiveScreenKey = string.IsNullOrEmpty(_previewScreenKey) ? LcdFusion.Drivers.ScreenKeys.FromLegacy(activeScreen) : _previewScreenKey,
                    Streaming = _streaming
                };
                CaptureDynamicLocked(p);
                return p;
            }
        }

        public void Apply(ProfileData p)
        {
            if (p == null) return;
            ApplyScene(ScreenId.Valkyrie, p.Valk);
            if (p.BoWei != null) ApplyScene(ScreenId.BoWei, p.BoWei);
            ApplyScene(ScreenId.Thermalright, p.Thermal);
            ApplyDynamic(p);
        }

        public void CopyScene(ScreenId from, ScreenId to)
        {
            if (from == to) return;
            SceneData data;
            lock (_lock) { data = ToData(Scene(from)); }
            ApplyScene(to, data);
        }

        private static SceneData ToData(LcdScene s)
        {
            SceneData d = new SceneData
            {
                Background = (int)s.Background,
                MediaPath = s.MediaPath,
                MediaData = s.Background == BackgroundKind.Wallpaper ? null : s.MediaBytes,
                WallpaperType = s.WallpaperType ?? "",
                BgColorArgb = s.BgColor.ToArgb(),
                Rotation = s.Rotation,
                FlipH = s.FlipH,
                Scale = s.Scale,
                ScaleX = s.ScaleX,
                ScaleY = s.ScaleY,
                PanX = s.PanX,
                PanY = s.PanY,
                Fit = (int)s.Fit,
                DashboardId = s.DashboardId ?? DashboardRenderer.DefaultId,
                AccentColorArgb = s.AccentColor.ToArgb(),
                RoundMask = s.RoundMask
            };
            foreach (KeyValuePair<string, string> kv in s.WallpaperProps)
                d.WallpaperProps.Add(new WallpaperPropEntry { Key = kv.Key, Value = kv.Value ?? "" });
            foreach (Overlay o in s.Overlays)
                d.Overlays.Add(new OverlayData
                {
                    Kind = (int)o.Kind, Text = o.Text, X = o.X, Y = o.Y, Size = o.Size,
                    Rotation = o.Rotation, ColorArgb = o.Color.ToArgb(), ShowLabel = o.ShowLabel
                });
            return d;
        }

        private void ApplyScene(ScreenId screen, SceneData d)
        {
            if (d == null) return;
            BackgroundKind bg = (BackgroundKind)d.Background;
            byte[] data = bg == BackgroundKind.Wallpaper ? null : d.MediaData;
            IBackgroundSource source = null;
            string mediaName = string.IsNullOrEmpty(d.MediaPath) ? "" : Path.GetFileName(d.MediaPath);
            string wallpaperType = d.WallpaperType ?? "";
            try
            {
                if (bg == BackgroundKind.Image && data != null && data.Length > 0)
                {
                    using (MemoryStream ms = new MemoryStream(data))
                    using (Image tmp = Image.FromStream(ms)) source = new StaticImageSource(new Bitmap(tmp));
                }
                else if (bg == BackgroundKind.Gif && data != null && data.Length > 0)
                {
                    source = GifState.LoadBytes(data);
                }
                else if (bg == BackgroundKind.Image && !string.IsNullOrEmpty(d.MediaPath) && File.Exists(d.MediaPath))
                {
                    data = File.ReadAllBytes(d.MediaPath);
                    using (MemoryStream ms = new MemoryStream(data))
                    using (Image tmp = Image.FromStream(ms)) source = new StaticImageSource(new Bitmap(tmp));
                }
                else if (bg == BackgroundKind.Gif && !string.IsNullOrEmpty(d.MediaPath) && File.Exists(d.MediaPath))
                {
                    data = File.ReadAllBytes(d.MediaPath);
                    source = GifState.LoadBytes(data);
                }
                else if (bg == BackgroundKind.Wallpaper && !string.IsNullOrEmpty(d.MediaPath) && Directory.Exists(d.MediaPath))
                {
                    WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(d.MediaPath);
                    string rendererExe = ResolvedWallpaperRendererPath();
                    if (entry != null && !string.IsNullOrEmpty(rendererExe))
                    {
                        int rw, rh;
                        EffectiveWallpaperRenderSize(screen, out rw, out rh);
                        int fps = EffectiveWallpaperFps(screen);
                        var propStrings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (d.WallpaperProps != null)
                        {
                            foreach (WallpaperPropEntry pe in d.WallpaperProps)
                                if (pe != null && !string.IsNullOrEmpty(pe.Key)) propStrings[pe.Key] = pe.Value ?? "";
                        }
                        Dictionary<string, object> typedProps = WallpaperCatalog.ConvertPropsToTypedMap(propStrings, entry.Properties);
                        Dictionary<string, object> gpuPayload = SnapshotWallpaperGpuPayload();
                        AppLogger.Info("Engine", string.Format(
                            "ApplyScene[{0}]: Loading Wallpaper type='{1}' dir='{2}' size={3}x{4} fps={5} fit={6} renderer='{7}'",
                            screen, entry.Type ?? "scene", entry.Directory, rw, rh, fps, (FitMode)d.Fit, rendererExe));
                        source = new WallpaperFrameSource(screen, rendererExe, entry.Directory, ResolvedWallpaperAssetsDir(), rw, rh, fps, typedProps, gpuPayload);
                        mediaName = entry.DisplayTitle;
                        wallpaperType = entry.Type ?? "scene";
                    }
                    else
                    {
                        AppLogger.Warn("Engine", string.Format(
                            "ApplyScene[{0}]: Downgrading Wallpaper to None (entryNull={1}, rendererExe='{2}', dir='{3}')",
                            screen, entry == null, rendererExe ?? "", d.MediaPath ?? ""));
                        bg = BackgroundKind.None;
                    }
                }
                else if (bg == BackgroundKind.Image || bg == BackgroundKind.Gif || bg == BackgroundKind.Wallpaper)
                {
                    AppLogger.Warn("Engine", string.Format(
                        "ApplyScene[{0}]: Downgrading {1} to None (mediaPath='{2}', dirExists={3}, fileExists={4})",
                        screen, bg, d.MediaPath ?? "",
                        !string.IsNullOrEmpty(d.MediaPath) && Directory.Exists(d.MediaPath),
                        !string.IsNullOrEmpty(d.MediaPath) && File.Exists(d.MediaPath)));
                    bg = BackgroundKind.None;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Engine", string.Format(
                    "ApplyScene[{0}]: Exception while loading {1} ('{2}'), downgrading to None",
                    screen, bg, d.MediaPath ?? ""), ex);
                bg = BackgroundKind.None; source = null; data = null;
            }

            SensorReading snapSensors = null;
            lock (_lock)
            {
                LcdScene s = Scene(screen);
                ReplaceSourceLocked(s, source);
                s.MediaBytes = data;
                s.Background = bg;
                s.MediaPath = d.MediaPath ?? "";
                s.MediaName = mediaName;
                s.WallpaperType = wallpaperType;
                s.WallpaperProps.Clear();
                if (bg == BackgroundKind.Wallpaper && d.WallpaperProps != null)
                {
                    foreach (WallpaperPropEntry pe in d.WallpaperProps)
                        if (pe != null && !string.IsNullOrEmpty(pe.Key)) s.WallpaperProps[pe.Key] = pe.Value ?? "";
                }
                s.BgColor = Color.FromArgb(d.BgColorArgb == 0 ? Color.FromArgb(11, 13, 18).ToArgb() : d.BgColorArgb);
                s.Rotation = d.Rotation;
                s.FlipH = d.FlipH;
                s.Scale = d.Scale <= 0 ? 1.0 : d.Scale;
                s.ScaleX = d.ScaleX <= 0 ? 1.0 : d.ScaleX;
                s.ScaleY = d.ScaleY <= 0 ? 1.0 : d.ScaleY;
                s.PanX = d.PanX;
                s.PanY = d.PanY;
                s.Fit = Enum.IsDefined(typeof(FitMode), d.Fit) ? (FitMode)d.Fit : FitMode.Fill;
                s.DashboardId = DashboardRenderer.NormalizeId(d.DashboardId);
                s.AccentColor = d.AccentColorArgb == 0 ? Color.FromArgb(94, 139, 255) : Color.FromArgb(d.AccentColorArgb);
                s.RoundMask = d.RoundMask;
                s.Overlays.Clear();
                if (d.Overlays != null)
                    foreach (OverlayData od in d.Overlays)
                        s.Overlays.Add(new Overlay
                        {
                            Kind = (OverlayKind)od.Kind, Text = od.Text, X = od.X, Y = od.Y,
                            Size = od.Size, Rotation = od.Rotation, Color = Color.FromArgb(od.ColorArgb), ShowLabel = od.ShowLabel
                        });
                if (s.IsWebWallpaper() && _sensors != null && _sensors.Available)
                    snapSensors = _sensors;
                MarkDirty(screen);
            }
            WallpaperFrameSource wpeSource = source as WallpaperFrameSource;
            if (snapSensors != null && wpeSource != null)
                wpeSource.SetSensors(BuildSensorPayload(snapSensors));
        }

        private void MarkDirty(ScreenId screen)
        {
            switch (screen)
            {
                case ScreenId.BoWei: _dirtyBoWei = true; break;
                case ScreenId.Thermalright: _dirtyThermal = true; break;
                default: _dirtyValk = true; break;
            }
            _dirtyPreview = true;
            MarkPreviewSlotDirtyLocked(LcdFusion.Drivers.ScreenKeys.FromLegacy(screen));
        }

        // ---- engine loop ------------------------------------------------------------

        private const int SensorPollIntervalMs = 1500;

        private void SensorLoop()
        {
            long lastPollMs = -SensorPollIntervalMs;
            while (_alive)
            {
                bool activeAndNeeded;
                bool needWebPayload;
                bool hasReading;
                lock (_lock)
                {
                    bool displaySuspended = _displayOff && _screenOffBehavior != ScreenOffBehavior.RunNormally;
                    bool anyConsumer = _streaming || _previewEnabled;
                    bool valkNeeds = _valk.NeedsSensorData();
                    bool boweiNeeds = _bowei.NeedsSensorData();
                    bool thermalNeeds = _thermal.NeedsSensorData();
                    bool dynNeeds = AnyDynamicNeedsSensorDataLocked();
                    activeAndNeeded = !displaySuspended && anyConsumer && (valkNeeds || boweiNeeds || thermalNeeds || dynNeeds);
                    needWebPayload = _valk.IsWebWallpaper() || _bowei.IsWebWallpaper() || _thermal.IsWebWallpaper() || AnyDynamicIsWebWallpaperLocked();
                    hasReading = _sensors != null && _sensors.Available;
                }

                if (!activeAndNeeded)
                {
                    _sensorWake.WaitOne(500);
                    continue;
                }

                // Enforce a steady minimum polling interval so spurious _sensorWake.Set() calls
                // (e.g. from UI status ticks or scene edits) never cause rapid double-polling.
                long nowMs = _engineClock.ElapsedMilliseconds;
                long elapsed = nowMs - lastPollMs;
                if (hasReading && elapsed < SensorPollIntervalMs)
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
                WallpaperFrameSource vWpe = null, bWpe = null, tWpe = null;
                List<WallpaperFrameSource> dynWpes = null;
                lock (_lock)
                {
                    _sensors = r;
                    if (_valk.NeedsSensorData())
                    {
                        _dirtyValk = true;
                        MarkPreviewSlotDirtyLocked(LcdFusion.Drivers.ScreenKeys.Valkyrie);
                    }
                    if (_bowei.NeedsSensorData())
                    {
                        _dirtyBoWei = true;
                        MarkPreviewSlotDirtyLocked(LcdFusion.Drivers.ScreenKeys.BoWei);
                    }
                    if (_thermal.NeedsSensorData())
                    {
                        _dirtyThermal = true;
                        MarkPreviewSlotDirtyLocked(LcdFusion.Drivers.ScreenKeys.Thermalright);
                    }
                    if (Scene(_previewScreen).NeedsSensorData()) _dirtyPreview = true;
                    if (_valk.IsWebWallpaper()) vWpe = _valk.Source as WallpaperFrameSource;
                    if (_bowei.IsWebWallpaper()) bWpe = _bowei.Source as WallpaperFrameSource;
                    if (_thermal.IsWebWallpaper()) tWpe = _thermal.Source as WallpaperFrameSource;
                    dynWpes = OnSensorsUpdatedDynamicLocked();
                }
                if (webPayload != null)
                {
                    if (vWpe != null) vWpe.SetSensors(webPayload);
                    if (bWpe != null) bWpe.SetSensors(webPayload);
                    if (tWpe != null) tWpe.SetSensors(webPayload);
                    if (dynWpes != null)
                    {
                        for (int i = 0; i < dynWpes.Count; i++)
                            dynWpes[i].SetSensors(webPayload);
                    }
                }

                _sensorWake.WaitOne(SensorPollIntervalMs);
            }
        }

        private void Loop()
        {
            long lastValk = 0, lastBoWei = 0, lastThermal = 0, lastPreview = 0;
            long lastTick = _engineClock.ElapsedMilliseconds;

            try
            {
                while (_alive)
                {
                    long now = _engineClock.ElapsedMilliseconds;
                    int delta = (int)Math.Max(0, Math.Min(int.MaxValue, now - lastTick));
                    lastTick = now;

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
                        lock (_lock) { DrainPendingDisposeLocked(); }
                        Thread.Sleep(100);
                        continue;
                    }

                    bool reloadWallpapers;
                    lock (_lock)
                    {
                        reloadWallpapers = _reloadWallpapersRequested;
                        if (reloadWallpapers) _reloadWallpapersRequested = false;
                    }
                    if (reloadWallpapers)
                    {
                        ReloadActiveWallpapersForGpuChange();
                    }

                    lock (_lock)
                    {
                        DrainPendingDisposeLocked();
                        if (_valk.Source != null) _valk.Source.Advance(delta);
                        if (_bowei.Source != null) _bowei.Source.Advance(delta);
                        if (_thermal.Source != null) _thermal.Source.Advance(delta);
                    }

                    int valkInterval, boweiInterval, thermalInterval, previewInterval;
                    ScreenId previewScreen;
                    bool previewEnabled, streaming, tv, tb, tt;
                    WallpaperFrameSource valkWpe, boweiWpe, thermalWpe;
                    int valkFps, boweiFps, thermalFps;
                    FitMode valkFit, boweiFit, thermalFit;
                    lock (_lock)
                    {
                        int fpsCap = _wallpaperMaxFps;
                        valkFps = _valk.TargetRendererFps(ScreenId.Valkyrie);
                        boweiFps = _bowei.TargetRendererFps(ScreenId.BoWei);
                        thermalFps = _thermal.TargetRendererFps(ScreenId.Thermalright);
                        if (fpsCap > 0)
                        {
                            if (fpsCap < valkFps) valkFps = fpsCap;
                            if (fpsCap < boweiFps) boweiFps = fpsCap;
                            if (fpsCap < thermalFps) thermalFps = fpsCap;
                        }
                        valkInterval = _valk.StreamIntervalMs(ScreenId.Valkyrie);
                        boweiInterval = _bowei.StreamIntervalMs(ScreenId.BoWei);
                        thermalInterval = _thermal.StreamIntervalMs(ScreenId.Thermalright);
                        if (_valk.Background == BackgroundKind.Wallpaper && valkFps > 0)
                            valkInterval = Math.Max(valkInterval, 1000 / valkFps);
                        if (_bowei.Background == BackgroundKind.Wallpaper && boweiFps > 0)
                            boweiInterval = Math.Max(boweiInterval, 1000 / boweiFps);
                        if (_thermal.Background == BackgroundKind.Wallpaper && thermalFps > 0)
                            thermalInterval = Math.Max(thermalInterval, 1000 / thermalFps);

                        previewScreen = _previewScreen; previewEnabled = _previewEnabled; streaming = _streaming;
                        tv = _targetValk; tb = _targetBoWei; tt = _targetThermal;
                        previewInterval = Scene(previewScreen).PreviewIntervalMs();
                        if (Scene(previewScreen).Background == BackgroundKind.Wallpaper)
                        {
                            int pf = previewScreen == ScreenId.BoWei ? boweiFps : (previewScreen == ScreenId.Thermalright ? thermalFps : valkFps);
                            if (pf > 0) previewInterval = Math.Max(previewInterval, 1000 / pf);
                        }
                        valkWpe = _valk.Source as WallpaperFrameSource;
                        boweiWpe = _bowei.Source as WallpaperFrameSource;
                        thermalWpe = _thermal.Source as WallpaperFrameSource;
                        valkFit = _valk.Fit;
                        boweiFit = _bowei.Fit;
                        thermalFit = _thermal.Fit;
                    }

                    ProcessScheduling.SetHighPerformanceMode(streaming && (tv || tb || tt || HasAnyDynamicTarget()));

                    bool valkPrevVis = previewEnabled && IsKeyVisibleInPreview(LcdFusion.Drivers.ScreenKeys.Valkyrie, tv);
                    bool boweiPrevVis = previewEnabled && IsKeyVisibleInPreview(LcdFusion.Drivers.ScreenKeys.BoWei, tb);
                    bool thermalPrevVis = previewEnabled && IsKeyVisibleInPreview(LcdFusion.Drivers.ScreenKeys.Thermalright, tt);

                    SyncWallpaperSource(ScreenId.Valkyrie, valkWpe, (streaming && tv) || valkPrevVis, valkFps, valkFit);
                    SyncWallpaperSource(ScreenId.BoWei, boweiWpe, (streaming && tb) || boweiPrevVis, boweiFps, boweiFit);
                    SyncWallpaperSource(ScreenId.Thermalright, thermalWpe, (streaming && tt) || thermalPrevVis, thermalFps, thermalFit);
                    SyncWallpaperErrors(valkWpe, boweiWpe, thermalWpe, streaming, tv, tb, tt, previewEnabled, previewScreen);

                    bool hasMultiPreview = HasVisiblePreviewKeys();
                    long multiPreviewWaitMs = long.MaxValue;
                    bool anyFastPreview = false;
                    if (previewEnabled)
                    {
                        if (hasMultiPreview)
                        {
                            RenderVisiblePreviews(now, out multiPreviewWaitMs, out anyFastPreview);
                        }
                        else
                        {
                            WallpaperFrameSource previewWpe = previewScreen == ScreenId.BoWei ? boweiWpe : (previewScreen == ScreenId.Thermalright ? thermalWpe : valkWpe);
                            bool previewHasNewWallpaperFrame = previewWpe == null || previewWpe.HasPendingFrame || previewWpe.LastFrameSequence != _lastPreviewSeq || _lastPreviewSeqScreen != previewScreen;
                            if (_dirtyPreview || (ShouldRefresh(now, lastPreview, previewInterval) && previewHasNewWallpaperFrame))
                            {
                                if (!string.IsNullOrEmpty(_previewScreenKey) && !IsLegacyKey(_previewScreenKey))
                                    RenderDynamicPreview(_previewScreenKey);
                                else
                                    RenderPreview(previewScreen);
                                lastPreview = now;
                                _dirtyPreview = false;
                                if (previewWpe != null)
                                {
                                    _lastPreviewSeq = previewWpe.LastFrameSequence;
                                    _lastPreviewSeqScreen = previewScreen;
                                }
                            }
                        }
                    }

                    if (streaming)
                    {
                        const long failedPushRetryMs = 1500;
                        bool valkHasNew = valkWpe == null || valkWpe.HasPendingFrame || valkWpe.LastFrameSequence != _lastStreamedSeq[0];
                        bool valkRetryDue = _valkNeedsRetry && (now - lastValk >= failedPushRetryMs);
                        if (tv && !IsWaitingForWallpaperFirstFrame(ScreenId.Valkyrie, valkWpe, now) && (_dirtyValk || valkRetryDue || (ShouldRefresh(now, lastValk, valkInterval) && valkHasNew)))
                        {
                            bool ok = PushValkyrie();
                            lastValk = now;
                            _dirtyValk = false;
                            _valkNeedsRetry = !ok;
                            if (valkWpe != null) _lastStreamedSeq[0] = valkWpe.LastFrameSequence;
                        }
                        bool boweiHasNew = boweiWpe == null || boweiWpe.HasPendingFrame || boweiWpe.LastFrameSequence != _lastStreamedSeq[1];
                        bool boweiRetryDue = _boweiNeedsRetry && (now - lastBoWei >= failedPushRetryMs);
                        if (tb && !IsWaitingForWallpaperFirstFrame(ScreenId.BoWei, boweiWpe, now) && (_dirtyBoWei || boweiRetryDue || (ShouldRefresh(now, lastBoWei, boweiInterval) && boweiHasNew)))
                        {
                            bool ok = PushBoWei();
                            lastBoWei = now;
                            _dirtyBoWei = false;
                            _boweiNeedsRetry = !ok;
                            if (boweiWpe != null) _lastStreamedSeq[1] = boweiWpe.LastFrameSequence;
                        }
                        bool thermalHasNew = thermalWpe == null || thermalWpe.HasPendingFrame || thermalWpe.LastFrameSequence != _lastStreamedSeq[2];
                        bool thermalRetryDue = _thermalNeedsRetry && (now - lastThermal >= failedPushRetryMs);
                        if (tt && !IsWaitingForWallpaperFirstFrame(ScreenId.Thermalright, thermalWpe, now) && (_dirtyThermal || thermalRetryDue || (ShouldRefresh(now, lastThermal, thermalInterval) && thermalHasNew)))
                        {
                            bool ok = PushThermalright();
                            lastThermal = now;
                            _dirtyThermal = false;
                            _thermalNeedsRetry = !ok;
                            if (thermalWpe != null) _lastStreamedSeq[2] = thermalWpe.LastFrameSequence;
                        }
                    }

                    long dynamicWaitMs;
                    bool anyFastDynamic;
                    TickDynamicScreens(now, delta, streaming, out dynamicWaitMs, out anyFastDynamic);

                    int sleepMs = ComputeLoopSleepMs(
                        _engineClock.ElapsedMilliseconds,
                        previewEnabled && !hasMultiPreview, lastPreview, previewInterval,
                        previewEnabled && hasMultiPreview, multiPreviewWaitMs, anyFastPreview,
                        streaming && tv, lastValk, valkInterval,
                        streaming && tb, lastBoWei, boweiInterval,
                        streaming && tt, lastThermal, thermalInterval,
                        dynamicWaitMs, anyFastDynamic);
                    Thread.Sleep(sleepMs);
                }
            }
            finally
            {
                ProcessScheduling.SetHighPerformanceMode(false);
            }
        }

        internal static int ComputeLoopSleepMs(
            long now,
            bool legacyPreviewActive, long lastPreview, int previewInterval,
            bool multiPreviewActive, long multiPreviewWaitMs, bool anyFastMultiPreview,
            bool valkActive, long lastValk, int valkInterval,
            bool boweiActive, long lastBoWei, int boweiInterval,
            bool thermalActive, long lastThermal, int thermalInterval,
            long dynamicWaitMs, bool anyFastDynamic)
        {
            long minWait = 50;
            bool anyFast = false;

            AccumulateWait(now, legacyPreviewActive, lastPreview, previewInterval, ref minWait, ref anyFast);
            if (multiPreviewActive)
            {
                if (anyFastMultiPreview) anyFast = true;
                if (multiPreviewWaitMs < minWait) minWait = multiPreviewWaitMs;
            }
            AccumulateWait(now, valkActive, lastValk, valkInterval, ref minWait, ref anyFast);
            AccumulateWait(now, boweiActive, lastBoWei, boweiInterval, ref minWait, ref anyFast);
            AccumulateWait(now, thermalActive, lastThermal, thermalInterval, ref minWait, ref anyFast);
            if (anyFastDynamic) anyFast = true;
            if (dynamicWaitMs < minWait) minWait = dynamicWaitMs;

            if (anyFast)
            {
                if (minWait <= 0) return 4;
                if (minWait > 12) return 12;
                return (int)minWait;
            }
            if (minWait <= 5) return 5;
            if (minWait > 50) return 50;
            return (int)minWait;
        }

        private static void AccumulateWait(long now, bool active, long last, int interval, ref long minWait, ref bool anyFast)
        {
            if (!active || interval == int.MaxValue) return;
            if (interval <= 200) anyFast = true;
            long wait = (last + interval) - now;
            if (wait < minWait) minWait = wait;
        }

        private bool IsWaitingForWallpaperFirstFrame(ScreenId screen, WallpaperFrameSource wpe, long now)
        {
            int idx = (int)screen;
            if (idx < 0 || idx >= _wakeHoldUntilMs.Length) return false;
            long deadline = _wakeHoldUntilMs[idx];
            if (deadline == 0) return false;

            if (wpe == null || wpe.HasPendingFrame || wpe.LastFrameSequence > 0 ||
                !string.IsNullOrEmpty(wpe.StatusError) || (now - deadline) >= 0)
            {
                _wakeHoldUntilMs[idx] = 0;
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
                    UnloadWallpaperSourceLocked(_valk);
                    UnloadWallpaperSourceLocked(_bowei);
                    UnloadWallpaperSourceLocked(_thermal);
                    UnloadDynamicWallpapersLocked();
                    DrainPendingDisposeLocked();
                }
                Report(true, Loc.T("st.displayOffPaused"));
                return;
            }

            if (toMode == ScreenOffBehavior.Stop)
            {
                // Stop: close wallpaper renderer processes AND stop all USB LCD streaming threads.
                lock (_lock)
                {
                    UnloadWallpaperSourceLocked(_valk);
                    UnloadWallpaperSourceLocked(_bowei);
                    UnloadWallpaperSourceLocked(_thermal);
                    UnloadDynamicWallpapersLocked();
                    DrainPendingDisposeLocked();
                }
                StopAllHardwareServices();
                Report(true, Loc.T("st.displayOffStopped"));
                return;
            }

            // Transitioning back to RunNormally (display woke up or user switched option to RunNormally)
            if (fromMode == ScreenOffBehavior.Pause || fromMode == ScreenOffBehavior.Stop)
            {
                bool holdUntilFirstFrame = (fromMode == ScreenOffBehavior.Pause);
                RestoreWallpaperIfUnloaded(ScreenId.Valkyrie, holdUntilFirstFrame);
                RestoreWallpaperIfUnloaded(ScreenId.BoWei, holdUntilFirstFrame);
                RestoreWallpaperIfUnloaded(ScreenId.Thermalright, holdUntilFirstFrame);
                RestoreDynamicWallpapersIfUnloaded();
            }

            bool isStreaming;
            lock (_lock)
            {
                isStreaming = _streaming;
                _valkError = null;
                _boweiError = null;
                _thermalError = null;
                _dirtyValk = true;
                _dirtyBoWei = true;
                _dirtyThermal = true;
                _dirtyPreview = true;
                MarkAllDynamicAndPreviewsDirtyLocked();
            }

            if (isStreaming) PublishCombinedStatus();
            else Report(true, Loc.T("st.stopped"));
        }

        private void StopAllHardwareServices()
        {
            try { ValkyrieDirectService.Stop(); } catch { }
            try { BoWeiDirectService.Stop(); } catch { }
            try { ThermalrightDirectService.Stop(); } catch { }
            try { ShutdownDynamic(); } catch { }
        }

        private void UnloadWallpaperSourceLocked(LcdScene scene)
        {
            if (scene != null && scene.Background == BackgroundKind.Wallpaper && scene.Source is WallpaperFrameSource)
            {
                ReplaceSourceLocked(scene, null);
            }
        }

        private void RestoreWallpaperIfUnloaded(ScreenId screen, bool holdUntilFirstFrame)
        {
            string mediaPath;
            Dictionary<string, string> propsCopy;
            FitMode fit;
            int fps;
            lock (_lock)
            {
                LcdScene s = Scene(screen);
                if (s.Background != BackgroundKind.Wallpaper || s.Source != null || string.IsNullOrEmpty(s.MediaPath))
                    return;
                mediaPath = s.MediaPath;
                propsCopy = new Dictionary<string, string>(s.WallpaperProps, StringComparer.OrdinalIgnoreCase);
                fit = s.Fit;
            }
            fps = EffectiveWallpaperFps(screen);
            if (RespawnWallpaperSource(screen, mediaPath, propsCopy, fit, fps) && holdUntilFirstFrame)
            {
                int idx = (int)screen;
                if (idx >= 0 && idx < _wakeHoldUntilMs.Length)
                    _wakeHoldUntilMs[idx] = _engineClock.ElapsedMilliseconds + 2500L;
            }
        }

        private void ReloadActiveWallpapersForGpuChange()
        {
            foreach (ScreenId screen in new[] { ScreenId.Valkyrie, ScreenId.BoWei, ScreenId.Thermalright })
            {
                string mediaPath;
                Dictionary<string, string> propsCopy;
                FitMode fit;
                int fps;
                lock (_lock)
                {
                    LcdScene s = Scene(screen);
                    if (s.Background != BackgroundKind.Wallpaper || s.Source == null || string.IsNullOrEmpty(s.MediaPath))
                        continue;
                    mediaPath = s.MediaPath;
                    propsCopy = new Dictionary<string, string>(s.WallpaperProps, StringComparer.OrdinalIgnoreCase);
                    fit = s.Fit;
                }
                fps = EffectiveWallpaperFps(screen);
                RespawnWallpaperSource(screen, mediaPath, propsCopy, fit, fps);
            }
            ReloadDynamicWallpapersForGpuChange();
        }

        private bool RespawnWallpaperSource(ScreenId screen, string mediaPath, Dictionary<string, string> propStrings, FitMode fit, int fps)
        {
            try
            {
                if (string.IsNullOrEmpty(mediaPath) || !Directory.Exists(mediaPath)) return false;
                WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(mediaPath);
                string rendererExe = ResolvedWallpaperRendererPath();
                if (entry == null || string.IsNullOrEmpty(rendererExe)) return false;

                int rw, rh;
                EffectiveWallpaperRenderSize(screen, out rw, out rh);
                Dictionary<string, object> typedProps = WallpaperCatalog.ConvertPropsToTypedMap(propStrings, entry.Properties);
                Dictionary<string, object> gpuPayload = SnapshotWallpaperGpuPayload();
                var source = new WallpaperFrameSource(screen, rendererExe, entry.Directory, ResolvedWallpaperAssetsDir(), rw, rh, fps, typedProps, gpuPayload);
                source.EnsureSizeAndFps(rw, rh, fps, fit);

                SensorReading snapSensors = null;
                bool installed = false;
                lock (_lock)
                {
                    LcdScene s = Scene(screen);
                    if (s.Background == BackgroundKind.Wallpaper &&
                        string.Equals(s.MediaPath, mediaPath, StringComparison.OrdinalIgnoreCase))
                    {
                        ReplaceSourceLocked(s, source);
                        installed = true;
                        if (s.IsWebWallpaper() && _sensors != null && _sensors.Available)
                            snapSensors = _sensors;
                        MarkDirty(screen);
                    }
                }
                if (!installed)
                {
                    try { source.Dispose(); } catch { }
                    return false;
                }
                if (snapSensors != null)
                    source.SetSensors(BuildSensorPayload(snapSensors));
                return true;
            }
            catch (Exception ex)
            {
                Report(false, Loc.T("err.wallpaper") + ex.Message);
                return false;
            }
        }

        private static Dictionary<string, object> BuildSensorPayload(SensorReading r)
        {
            if (r == null) r = new SensorReading();
            var cpu = new Dictionary<string, object>
            {
                { "name", r.CpuName ?? "" },
                { "hasTemp", r.HasCpuTemp },
                { "tempC", Math.Round(r.CpuTempC, 1, MidpointRounding.AwayFromZero) },
                { "hasLoad", r.HasCpuLoad },
                { "load", Math.Round(r.CpuLoad, 1, MidpointRounding.AwayFromZero) },
                { "hasClock", r.HasCpuClock },
                { "clockMhz", Math.Round(r.CpuClockMhz, 0, MidpointRounding.AwayFromZero) },
                { "hasPower", r.HasCpuPower },
                { "powerW", Math.Round(r.CpuPowerW, 1, MidpointRounding.AwayFromZero) },
                { "coreLoads", r.CpuCoreLoads != null ? Array.ConvertAll(r.CpuCoreLoads, v => Math.Round(v, 1, MidpointRounding.AwayFromZero)) : new double[0] }
            };
            var gpu = new Dictionary<string, object>
            {
                { "name", r.GpuName ?? "" },
                { "hasTemp", r.HasGpuTemp },
                { "tempC", Math.Round(r.GpuTempC, 1, MidpointRounding.AwayFromZero) },
                { "hasHotSpot", r.HasGpuHotSpot },
                { "hotSpotC", Math.Round(r.GpuHotSpotC, 1, MidpointRounding.AwayFromZero) },
                { "hasLoad", r.HasGpuLoad },
                { "load", Math.Round(r.GpuLoad, 1, MidpointRounding.AwayFromZero) },
                { "hasClock", r.HasGpuClock },
                { "clockMhz", Math.Round(r.GpuClockMhz, 0, MidpointRounding.AwayFromZero) },
                { "hasMemClock", r.HasGpuMemClock },
                { "memClockMhz", Math.Round(r.GpuMemClockMhz, 0, MidpointRounding.AwayFromZero) },
                { "hasPower", r.HasGpuPower },
                { "powerW", Math.Round(r.GpuPowerW, 1, MidpointRounding.AwayFromZero) },
                { "hasVram", r.HasGpuVram },
                { "vramUsedMb", Math.Round(r.GpuVramUsedMb, 0, MidpointRounding.AwayFromZero) },
                { "vramTotalMb", Math.Round(r.GpuVramTotalMb, 0, MidpointRounding.AwayFromZero) },
                { "hasFan", r.HasGpuFan },
                { "fanRpm", Math.Round(r.GpuFanRpm, 0, MidpointRounding.AwayFromZero) },
                { "hasFanPct", r.HasGpuFanPct },
                { "fanPct", Math.Round(r.GpuFanPct, 0, MidpointRounding.AwayFromZero) }
            };
            var ram = new Dictionary<string, object>
            {
                { "hasLoad", r.HasRamLoad },
                { "load", Math.Round(r.RamLoad, 1, MidpointRounding.AwayFromZero) },
                { "usedGb", Math.Round(r.RamUsedGb, 2, MidpointRounding.AwayFromZero) },
                { "totalGb", Math.Round(r.RamTotalGb, 2, MidpointRounding.AwayFromZero) }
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

        private void SyncWallpaperSource(ScreenId screen, WallpaperFrameSource wpe, bool active, int targetFps, FitMode fit)
        {
            if (wpe == null) return;
            wpe.SetPaused(!active);
            if (active)
            {
                int rw, rh;
                EffectiveWallpaperRenderSize(screen, out rw, out rh);
                wpe.EnsureSizeAndFps(rw, rh, targetFps, fit);
            }
        }

        private static bool ShouldRefresh(long now, long last, int intervalMs)
        {
            return intervalMs != int.MaxValue && now - last >= intervalMs;
        }

        private bool PushValkyrie()
        {
            try
            {
                int wireW = ValkyrieDirectService.Width;
                int wireH = ValkyrieDirectService.Height;
                int rot = EffectiveRotation(ScreenId.Valkyrie);
                int canvasW = (rot == 90 || rot == 270) ? wireH : wireW;
                int canvasH = (rot == 90 || rot == 270) ? wireW : wireH;
                using (Bitmap bmp = RenderScene(ScreenId.Valkyrie, canvasW, canvasH))
                {
                    ApplyHardwareRotation(bmp, rot);
                    DirectSendResult result = ValkyrieDirectService.ShowBgra(BgraFromBitmap(bmp, ref _valkBgraBuf), wireW, wireH);
                    RecordScreenStatus(ScreenId.Valkyrie, result.Success ? null : "Valkyrie: " + result.Message);
                    return result.Success;
                }
            }
            catch (Exception ex) { RecordScreenStatus(ScreenId.Valkyrie, "Valkyrie: " + ex.Message); return false; }
        }

        private bool PushBoWei()
        {
            try
            {
                int wireW = BoWeiDirectService.Width;
                int wireH = BoWeiDirectService.Height;
                int rot = EffectiveRotation(ScreenId.BoWei);
                int canvasW = (rot == 90 || rot == 270) ? wireH : wireW;
                int canvasH = (rot == 90 || rot == 270) ? wireW : wireH;
                using (Bitmap bmp = RenderScene(ScreenId.BoWei, canvasW, canvasH))
                {
                    ApplyHardwareRotation(bmp, rot);
                    DirectSendResult result = BoWeiDirectService.ShowBgra(BgraFromBitmap(bmp, ref _boweiBgraBuf), wireW, wireH);
                    RecordScreenStatus(ScreenId.BoWei, result.Success ? null : "BoWei: " + result.Message);
                    return result.Success;
                }
            }
            catch (Exception ex) { RecordScreenStatus(ScreenId.BoWei, "BoWei: " + ex.Message); return false; }
        }

        private bool PushThermalright()
        {
            try
            {
                int wireW = ThermalrightDirectService.CanvasWidth;
                int wireH = ThermalrightDirectService.CanvasHeight;
                int rot = EffectiveRotation(ScreenId.Thermalright);
                int canvasW = (rot == 90 || rot == 270) ? wireH : wireW;
                int canvasH = (rot == 90 || rot == 270) ? wireW : wireH;
                using (Bitmap bmp = RenderScene(ScreenId.Thermalright, canvasW, canvasH))
                {
                    ApplyHardwareRotation(bmp, rot);
                    DirectSendResult result = ThermalrightDirectService.ShowBitmap(bmp);
                    RecordScreenStatus(ScreenId.Thermalright, result.Success ? null : "Thermalright: " + result.Message);
                    return result.Success;
                }
            }
            catch (Exception ex) { RecordScreenStatus(ScreenId.Thermalright, "Thermalright: " + ex.Message); return false; }
        }

        private void RecordScreenStatus(ScreenId screen, string error)
        {
            string prev;
            lock (_lock)
            {
                switch (screen)
                {
                    case ScreenId.BoWei: prev = _boweiError; _boweiError = error; break;
                    case ScreenId.Thermalright: prev = _thermalError; _thermalError = error; break;
                    default: prev = _valkError; _valkError = error; break;
                }
            }
            if (!string.Equals(prev, error, StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(error))
                    AppLogger.Info("Hardware", "Screen[" + screen + "] stream status OK");
                else
                    AppLogger.Warn("Hardware", "Screen[" + screen + "] stream error: " + error);
            }
            PublishCombinedStatus();
        }

        private void SyncWallpaperErrors(
            WallpaperFrameSource valkWpe,
            WallpaperFrameSource boweiWpe,
            WallpaperFrameSource thermalWpe,
            bool streaming, bool tv, bool tb, bool tt,
            bool previewEnabled, ScreenId previewScreen)
        {
            bool valkActive = (streaming && tv) || (previewEnabled && previewScreen == ScreenId.Valkyrie);
            bool boweiActive = (streaming && tb) || (previewEnabled && previewScreen == ScreenId.BoWei);
            bool thermalActive = (streaming && tt) || (previewEnabled && previewScreen == ScreenId.Thermalright);

            string nextValk = (valkActive && valkWpe != null && !string.IsNullOrEmpty(valkWpe.StatusError)) ? "Valkyrie: " + valkWpe.StatusError : null;
            string nextBoWei = (boweiActive && boweiWpe != null && !string.IsNullOrEmpty(boweiWpe.StatusError)) ? "BoWei: " + boweiWpe.StatusError : null;
            string nextThermal = (thermalActive && thermalWpe != null && !string.IsNullOrEmpty(thermalWpe.StatusError)) ? "Thermalright: " + thermalWpe.StatusError : null;

            bool changed;
            lock (_lock)
            {
                changed = !string.Equals(_valkWpeError, nextValk, StringComparison.Ordinal)
                       || !string.Equals(_boweiWpeError, nextBoWei, StringComparison.Ordinal)
                       || !string.Equals(_thermalWpeError, nextThermal, StringComparison.Ordinal);
                if (changed)
                {
                    _valkWpeError = nextValk;
                    _boweiWpeError = nextBoWei;
                    _thermalWpeError = nextThermal;
                }
            }

            if (changed)
            {
                AppLogger.Info("Wallpaper", string.Format(
                    "SyncWallpaperErrors changed: Valk='{0}' BoWei='{1}' Thermal='{2}'",
                    nextValk ?? "", nextBoWei ?? "", nextThermal ?? ""));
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
                var errors = new List<string>(6);
                if (_targetValk && !string.IsNullOrEmpty(_valkError)) errors.Add(_valkError);
                if (_targetBoWei && !string.IsNullOrEmpty(_boweiError)) errors.Add(_boweiError);
                if (_targetThermal && !string.IsNullOrEmpty(_thermalError)) errors.Add(_thermalError);
                if (!string.IsNullOrEmpty(_valkWpeError)) errors.Add(_valkWpeError);
                if (!string.IsNullOrEmpty(_boweiWpeError)) errors.Add(_boweiWpeError);
                if (!string.IsNullOrEmpty(_thermalWpeError)) errors.Add(_thermalWpeError);
                if (errors.Count > 0) combined = string.Join(" | ", errors);
            }

            if (string.IsNullOrEmpty(combined))
                Report(true, isStreaming ? Loc.T("st.active") : Loc.T("st.ready"));
            else
                Report(false, combined);
        }

        private void RenderPreview(ScreenId screen)
        {
            try
            {
                int canvasW, canvasH;
                CanvasSize(screen, out canvasW, out canvasH);
                double sc = Math.Min(1.0, Math.Min(768.0 / canvasW, 768.0 / canvasH));
                int w = Math.Max(1, (int)Math.Round(canvasW * sc));
                int h = Math.Max(1, (int)Math.Round(canvasH * sc));
                using (Bitmap bmp = RenderScene(screen, w, h))
                {
                    BgraFromBitmap(bmp, ref _previewBack);
                    lock (_previewLock)
                    {
                        byte[] swap = _previewFront;
                        _previewFront = _previewBack;
                        _previewBack = swap;
                        _previewWidth = w;
                        _previewHeight = h;
                        _previewSeq++;
                    }
                }
            }
            catch { }
        }

        // ---- scene rendering --------------------------------------------------------

        private static readonly Color BgTop = Color.FromArgb(11, 16, 32);
        private static readonly Color BgBottom = Color.FromArgb(20, 27, 45);
        private static readonly Color Muted = Color.FromArgb(150, 165, 190);

        private Bitmap RenderScene(ScreenId screen, int w, int h)
        {
            return RenderSceneObject(Scene(screen), w, h);
        }

        internal Bitmap RenderSceneForTest(string screenKey, int w, int h)
        {
            return RenderSceneObject(Scene(screenKey), w, h);
        }

        private Bitmap RenderSceneObject(LcdScene sceneRef, int w, int h)
        {
            // Snapshot scene fields + overlay copies under lock, then render unlocked.
            // Because old IBackgroundSource instances are disposed only on the Loop thread,
            // the captured source reference remains valid for the duration of this render call.
            BackgroundKind bg; Color bgColor; Color accentColor; string dashboardId; bool roundMask;
            IBackgroundSource bgSource;
            double rotation; bool flip; double scale, scaleX, scaleY, panX, panY; FitMode fit;
            List<Overlay> overlays = new List<Overlay>();
            SensorReading sensors;
            lock (_lock)
            {
                LcdScene scene = sceneRef;
                bg = scene.Background; bgColor = scene.BgColor;
                accentColor = scene.AccentColor;
                dashboardId = scene.DashboardId;
                roundMask = scene.RoundMask;
                rotation = scene.Rotation; flip = scene.FlipH; scale = scene.Scale; scaleX = scene.ScaleX; scaleY = scene.ScaleY; panX = scene.PanX; panY = scene.PanY; fit = scene.Fit;
                bgSource = (bg == BackgroundKind.Image || bg == BackgroundKind.Gif || bg == BackgroundKind.Wallpaper) ? scene.Source : null;
                foreach (Overlay o in scene.Overlays) overlays.Add(o.Clone());
                sensors = _sensors;
            }

            Image sourceFrame = null;
            if (bgSource != null)
            {
                sourceFrame = bgSource.AcquireFrame();
                bgSource.MarkFrameConsumed();
            }

            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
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
                    using (SolidBrush b = new SolidBrush(bgColor)) g.FillRectangle(b, 0, 0, w, h);
                }
                else
                {
                    using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, 0, w, h), BgTop, BgBottom, 90f))
                        g.FillRectangle(b, 0, 0, w, h);
                }

                if (sourceFrame != null) DrawTransformed(g, sourceFrame, w, h, rotation, flip, scale, scaleX, scaleY, panX, panY, fit);

                if (overlays.Count > 0)
                    foreach (Overlay o in overlays) DrawOverlay(g, o, sensors, w, h);

                if (roundMask)
                    ApplyCircularMask(g, w, h);
            }
            return bmp;
        }

        private static void ApplyCircularMask(Graphics g, int w, int h)
        {
            float d = Math.Min(w, h);
            float cx = (w - d) * 0.5f;
            float cy = (h - d) * 0.5f;
            using (var path = new GraphicsPath(FillMode.Alternate))
            {
                path.AddRectangle(new RectangleF(-1f, -1f, w + 2f, h + 2f));
                path.AddEllipse(cx, cy, d, d);
                using (var maskBrush = new SolidBrush(Color.Black))
                    g.FillPath(maskBrush, path);
            }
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

            GraphicsState state = g.Save();
            g.TranslateTransform((float)(w / 2.0 + panX * w), (float)(h / 2.0 + panY * h));
            g.RotateTransform((float)rotation);
            g.ScaleTransform(flip ? -1f : 1f, 1f);
            g.DrawImage(src, -dw / 2f, -dh / 2f, dw, dh);
            g.Restore(state);
        }

        private static void DrawOverlay(Graphics g, Overlay o, SensorReading sensors, int w, int h)
        {
            string value = OverlayValue(o, sensors);
            string label = o.ShowLabel ? OverlayLabel(o) : "";
            float fontPx = Math.Max(8f, (float)(o.Size * h));
            float cx = (float)(o.X * w);
            float cy = (float)(o.Y * h);

            GraphicsState st = g.Save();
            g.TranslateTransform(cx, cy);
            if (o.Rotation != 0) g.RotateTransform((float)o.Rotation);
            if (label.Length > 0)
            {
                float labelPx = Math.Max(7f, fontPx * 0.32f);
                using (Font labelFont = new Font("Segoe UI", labelPx, FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush labelBrush = new SolidBrush(Muted))
                    DrawCenteredAt(g, label, labelFont, labelBrush, 0f, -fontPx * 0.55f, w, h);
            }
            if (o.Kind == OverlayKind.CpuCores)
            {
                DrawCoreBars(g, o, sensors, h);
            }
            else
            {
                using (Font font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Brush brush = new SolidBrush(o.Color))
                    DrawCenteredAt(g, value, font, brush, 0f, 0f, w, h);
            }
            g.Restore(st);
        }

        private static void DrawCoreBars(Graphics g, Overlay o, SensorReading s, int h)
        {
            double[] loads = s != null ? s.CpuCoreLoads : null;
            int n = loads != null ? loads.Length : 0;
            float boxH = Math.Max(10f, (float)(o.Size * h));
            if (n == 0)
            {
                using (Font f = new Font("Segoe UI", Math.Max(8f, boxH * 0.5f), FontStyle.Bold, GraphicsUnit.Pixel))
                using (Brush b = new SolidBrush(Muted))
                    DrawCenteredAt(g, "CPU --", f, b, 0f, 0f, 4000, 4000);
                return;
            }
            float barW = boxH * 0.16f;
            float gap = barW * 0.45f;
            float totalW = n * barW + (n - 1) * gap;
            float left = -totalW / 2f;
            float bottom = boxH / 2f;
            using (Pen baseline = new Pen(Muted, 1f))
                g.DrawLine(baseline, left, bottom, left + totalW, bottom);
            for (int i = 0; i < n; i++)
            {
                double load = loads[i];
                if (load < 0) load = 0; else if (load > 100) load = 100;
                float bh = (float)(load / 100.0) * boxH;
                float x = left + i * (barW + gap);
                using (SolidBrush br = new SolidBrush(LoadColor(load)))
                    g.FillRectangle(br, x, bottom - bh, barW, bh);
            }
        }

        private static Color LoadColor(double v)
        {
            if (v < 50) return Color.FromArgb(63, 209, 139);
            if (v < 80) return Color.FromArgb(245, 200, 80);
            return Color.FromArgb(255, 107, 129);
        }

        private static void DrawCenteredAt(Graphics g, string text, Font font, Brush brush, float cx, float cy, int w, int h)
        {
            using (StringFormat fmt = new StringFormat())
            {
                fmt.Alignment = StringAlignment.Center;
                fmt.LineAlignment = StringAlignment.Center;
                g.DrawString(text, font, brush, new RectangleF(cx - w, cy - h, w * 2f, h * 2f), fmt);
            }
        }

        private static string OverlayValue(Overlay o, SensorReading s)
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
                case OverlayKind.Clock: return DateTime.Now.ToString("HH:mm:ss");
                case OverlayKind.Date: return DateTime.Now.ToString("ddd dd MMM");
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
            Rectangle rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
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
            if (changed && StatusChanged != null) StatusChanged(ok, message);
        }
    }
}
