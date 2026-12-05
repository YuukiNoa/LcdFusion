using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using LcdFusion.Drivers;

namespace LcdFusion
{
    internal sealed partial class ContentEngine
    {
        private sealed class DynamicScreenSlot
        {
            public string ScreenKey;
            public ILcdDriver Driver;
            public LcdScene Scene = new LcdScene();
            public int Rotation;
            public bool Target = true;
            public bool Dirty = true;
            public long LastPushMs;
            public ulong LastStreamedWallpaperSeq;
            public byte[] BgraBuf;
            public string LastError;
        }

        private sealed class PreviewSlot
        {
            public string ScreenKey;
            public byte[] Front;
            public byte[] Back;
            public int Width;
            public int Height;
            public long Seq;
            public long LastRenderMs;
            public ulong LastWallpaperSeq;
            public bool Dirty = true;
        }

        private readonly Dictionary<string, DynamicScreenSlot> _dynamicSlots =
            new Dictionary<string, DynamicScreenSlot>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ScreenProfileEntry> _pendingDynamicProfiles =
            new Dictionary<string, ScreenProfileEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PreviewSlot> _previewSlots =
            new Dictionary<string, PreviewSlot>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _visiblePreviewKeys = new List<string>();
        private bool _focusedPreviewMode;
        private string _previewScreenKey = ScreenKeys.Valkyrie;

        private static bool IsLegacyKey(string key)
        {
            ScreenId id;
            return ScreenKeys.TryToLegacy(key, out id);
        }

        // ---- Multi-Screen Preview Pool API ------------------------------------------

        public void SetVisiblePreviewKeys(IReadOnlyList<string> keys, bool isFocusedMode)
        {
            bool changed = false;
            lock (_lock)
            {
                bool modeChanged = _focusedPreviewMode != isFocusedMode;
                if (modeChanged) changed = true;
                _focusedPreviewMode = isFocusedMode;

                var nextKeys = new List<string>(keys != null ? keys.Count : 0);
                if (keys != null)
                {
                    for (int i = 0; i < keys.Count; i++)
                    {
                        string k = keys[i];
                        if (string.IsNullOrWhiteSpace(k)) continue;
                        if (!ContainsKey(nextKeys, k)) nextKeys.Add(k);
                    }
                }

                if (nextKeys.Count != _visiblePreviewKeys.Count)
                {
                    changed = true;
                }
                else
                {
                    for (int i = 0; i < nextKeys.Count; i++)
                    {
                        if (!string.Equals(nextKeys[i], _visiblePreviewKeys[i], StringComparison.OrdinalIgnoreCase))
                        {
                            changed = true;
                            break;
                        }
                    }
                }

                _visiblePreviewKeys.Clear();
                for (int i = 0; i < nextKeys.Count; i++)
                {
                    string k = nextKeys[i];
                    _visiblePreviewKeys.Add(k);
                    PreviewSlot slot = GetOrCreatePreviewSlotLocked(k);
                    if (modeChanged || slot.Seq == 0)
                        slot.Dirty = true;
                }
            }
            if (changed) _sensorWake.Set();
        }

        public bool TryConsumePreview(string screenKey, ref long lastSeq, Action<byte[], int, int, int> consumer)
        {
            if (string.IsNullOrWhiteSpace(screenKey) || consumer == null) return false;
            lock (_previewLock)
            {
                PreviewSlot slot;
                if (!_previewSlots.TryGetValue(screenKey, out slot) ||
                    slot.Seq == 0 || slot.Seq == lastSeq ||
                    slot.Front == null || slot.Width <= 0 || slot.Height <= 0)
                {
                    return false;
                }
                consumer(slot.Front, slot.Width, slot.Height, slot.Width * 4);
                lastSeq = slot.Seq;
                return true;
            }
        }

        internal void RenderVisiblePreviewsNowForTest()
        {
            long waitMs;
            bool anyFast;
            RenderVisiblePreviews(_engineClock.ElapsedMilliseconds, out waitMs, out anyFast);
        }

        private static bool ContainsKey(List<string> list, string key)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i], key, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private PreviewSlot GetOrCreatePreviewSlotLocked(string screenKey)
        {
            lock (_previewLock)
            {
                PreviewSlot slot;
                if (!_previewSlots.TryGetValue(screenKey, out slot))
                {
                    slot = new PreviewSlot { ScreenKey = screenKey, Dirty = true };
                    _previewSlots[screenKey] = slot;
                }
                return slot;
            }
        }

        private void MarkPreviewSlotDirtyLocked(string screenKey)
        {
            if (string.IsNullOrWhiteSpace(screenKey)) return;
            lock (_previewLock)
            {
                PreviewSlot slot;
                if (_previewSlots.TryGetValue(screenKey, out slot))
                    slot.Dirty = true;
            }
        }

        private void MarkAllPreviewSlotsDirtyLocked()
        {
            lock (_previewLock)
            {
                foreach (PreviewSlot slot in _previewSlots.Values)
                    slot.Dirty = true;
            }
        }

        private bool HasVisiblePreviewKeys()
        {
            lock (_lock) { return _visiblePreviewKeys.Count > 0; }
        }

        private bool IsKeyVisibleInPreview(string screenKey, bool isPoweredOn)
        {
            lock (_lock)
            {
                if (_visiblePreviewKeys.Count == 0)
                    return string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase);
                if (!ContainsKey(_visiblePreviewKeys, screenKey)) return false;
                return isPoweredOn;
            }
        }

        // Renders visible powered-on previews and outputs the earliest next wait time + fast-cadence flag.
        private void RenderVisiblePreviews(long now, out long nextWaitMs, out bool anyFast)
        {
            nextWaitMs = long.MaxValue;
            anyFast = false;

            List<string> keys;
            bool focused;
            int fpsCap;
            lock (_lock)
            {
                if (_visiblePreviewKeys.Count == 0) return;
                keys = new List<string>(_visiblePreviewKeys);
                focused = _focusedPreviewMode;
                fpsCap = _wallpaperMaxFps;
            }

            double maxEdge = focused ? 768.0 : (keys.Count <= 2 ? 540.0 : 360.0);
            int baseDynamicInterval = focused ? 33 : 50; // 30 FPS focused, 20 FPS overview

            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                bool poweredOn = GetTarget(key);
                if (!poweredOn) continue;

                LcdScene scene;
                BackgroundKind bg;
                WallpaperFrameSource wpe;
                int interval;
                lock (_lock)
                {
                    scene = Scene(key);
                    bg = scene.Background;
                    wpe = scene.Source as WallpaperFrameSource;
                    if (bg == BackgroundKind.Gif || bg == BackgroundKind.Wallpaper)
                    {
                        interval = baseDynamicInterval;
                        if (bg == BackgroundKind.Wallpaper && fpsCap > 0)
                            interval = Math.Max(interval, 1000 / fpsCap);
                        anyFast = true;
                    }
                    else if (bg == BackgroundKind.Dashboard)
                    {
                        interval = 1000;
                    }
                    else
                    {
                        interval = scene.PreviewIntervalMs();
                        if (interval <= 200) anyFast = true;
                    }
                }

                PreviewSlot slot = GetOrCreatePreviewSlotLocked(key);
                bool isDirty;
                long lastRender;
                ulong lastWpeSeq;
                lock (_previewLock)
                {
                    isDirty = slot.Dirty;
                    lastRender = slot.LastRenderMs;
                    lastWpeSeq = slot.LastWallpaperSeq;
                }

                bool hasNewWallpaperFrame = wpe == null || wpe.HasPendingFrame || wpe.LastFrameSequence != lastWpeSeq;
                if (isDirty || (ShouldRefresh(now, lastRender, interval) && hasNewWallpaperFrame))
                {
                    try
                    {
                        int canvasW, canvasH;
                        CanvasSize(key, out canvasW, out canvasH);
                        double sc = Math.Min(1.0, Math.Min(maxEdge / Math.Max(1, canvasW), maxEdge / Math.Max(1, canvasH)));
                        int w = Math.Max(1, (int)Math.Round(canvasW * sc));
                        int h = Math.Max(1, (int)Math.Round(canvasH * sc));
                        using (Bitmap bmp = RenderSceneObject(scene, w, h))
                        {
                            byte[] backBuf;
                            lock (_previewLock) { backBuf = slot.Back; }
                            BgraFromBitmap(bmp, ref backBuf);
                            lock (_previewLock)
                            {
                                slot.Back = slot.Front;
                                slot.Front = backBuf;
                                slot.Width = w;
                                slot.Height = h;
                                slot.Seq++;
                                slot.LastRenderMs = now;
                                slot.Dirty = false;
                                if (wpe != null) slot.LastWallpaperSeq = wpe.LastFrameSequence;
                            }
                        }
                        lastRender = now;
                    }
                    catch { }
                }

                if (interval != int.MaxValue)
                {
                    long wait = (lastRender + interval) - _engineClock.ElapsedMilliseconds;
                    if (wait < nextWaitMs) nextWaitMs = wait;
                }
            }
        }

        // ---- Dynamic Screen Sync & Registry -----------------------------------------

        public void SyncDynamicScreens(DeviceSnapshot snapshot, AppSettings settings)
        {
            if (snapshot == null || snapshot.Devices == null) return;
            List<KeyValuePair<string, ScreenProfileEntry>> toApply = null;
            lock (_lock)
            {
                var presentDynamicKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < snapshot.Devices.Length; i++)
                {
                    DeviceInfo dev = snapshot.Devices[i];
                    if (dev == null || !dev.Present || !dev.IsDynamic || dev.Registration == null) continue;
                    presentDynamicKeys.Add(dev.ScreenKey);

                    DynamicScreenSlot slot;
                    if (!_dynamicSlots.TryGetValue(dev.ScreenKey, out slot))
                    {
                        ILcdDriver driver = DeviceRegistry.GetOrCreateDriver(dev.Registration);
                        if (driver == null) continue;

                        slot = new DynamicScreenSlot
                        {
                            ScreenKey = dev.ScreenKey,
                            Driver = driver,
                            Rotation = settings != null ? NormalizeRotationSetting(settings.GetRotation(dev.ScreenKey), false) : 0,
                            Target = true,
                            Dirty = true
                        };

                        InitDefaultScene(slot.Scene);
                        if (settings != null)
                        {
                            slot.Scene.RoundMask = settings.GetRoundMask(dev.ScreenKey);
                            int br = settings.GetBrightness(dev.ScreenKey);
                            if (br > 0 && br <= 100)
                            {
                                try { driver.SetBrightness(br); } catch { }
                            }
                        }

                        _dynamicSlots[dev.ScreenKey] = slot;

                        ScreenProfileEntry pending;
                        if (_pendingDynamicProfiles.TryGetValue(dev.ScreenKey, out pending))
                        {
                            slot.Target = pending.Target;
                            _pendingDynamicProfiles.Remove(dev.ScreenKey);
                            if (toApply == null) toApply = new List<KeyValuePair<string, ScreenProfileEntry>>();
                            toApply.Add(new KeyValuePair<string, ScreenProfileEntry>(dev.ScreenKey, pending));
                        }
                    }
                }

                // Stop drivers for unplugged dynamic screens (keep scenes in memory for hot-replug).
                foreach (KeyValuePair<string, DynamicScreenSlot> kv in _dynamicSlots)
                {
                    if (!presentDynamicKeys.Contains(kv.Key) && kv.Value.Driver != null)
                    {
                        try { kv.Value.Driver.Stop(); } catch { }
                    }
                }
            }

            if (toApply != null)
            {
                for (int i = 0; i < toApply.Count; i++)
                    ApplyDynamicScene(toApply[i].Key, toApply[i].Value.Scene);
            }
        }

        public ILcdDriver GetDriver(string screenKey)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
                return DeviceRegistry.GetDriver(screenKey);
            lock (_lock)
            {
                DynamicScreenSlot slot;
                return _dynamicSlots.TryGetValue(screenKey ?? "", out slot) ? slot.Driver : DeviceRegistry.GetDriver(screenKey);
            }
        }

        public LcdScene Scene(string screenKey)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy)) return Scene(legacy);
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (_dynamicSlots.TryGetValue(screenKey ?? "", out slot))
                    return slot.Scene;
                return _valk;
            }
        }

        public void NativeSize(string screenKey, out int width, out int height)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                NativeSize(legacy, out width, out height);
                return;
            }
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (_dynamicSlots.TryGetValue(screenKey ?? "", out slot) && slot.Driver != null)
                {
                    width = Math.Max(1, slot.Driver.NativeWidth);
                    height = Math.Max(1, slot.Driver.NativeHeight);
                    return;
                }
            }
            width = 480;
            height = 480;
        }

        public int EffectiveRotation(string screenKey)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy)) return EffectiveRotation(legacy);
            lock (_lock)
            {
                DynamicScreenSlot slot;
                return _dynamicSlots.TryGetValue(screenKey ?? "", out slot) ? slot.Rotation : 0;
            }
        }

        public void SetScreenRotation(string screenKey, int degrees)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                SetScreenRotation(legacy, degrees);
                return;
            }
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (_dynamicSlots.TryGetValue(screenKey ?? "", out slot))
                {
                    slot.Rotation = NormalizeRotationSetting(degrees, false);
                    slot.Dirty = true;
                    MarkPreviewSlotDirtyLocked(screenKey);
                    if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                        _dirtyPreview = true;
                }
            }
        }

        public void CanvasSize(string screenKey, out int width, out int height)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                CanvasSize(legacy, out width, out height);
                return;
            }
            int wireW, wireH;
            NativeSize(screenKey, out wireW, out wireH);
            int rot = EffectiveRotation(screenKey);
            if (rot == 90 || rot == 270) { width = wireH; height = wireW; }
            else { width = wireW; height = wireH; }
        }

        public void SetTarget(string screenKey, bool enabled)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                lock (_lock)
                {
                    if (legacy == ScreenId.Valkyrie) { _targetValk = enabled; if (!enabled) _valkError = null; }
                    else if (legacy == ScreenId.BoWei) { _targetBoWei = enabled; if (!enabled) _boweiError = null; }
                    else { _targetThermal = enabled; if (!enabled) _thermalError = null; }
                    MarkPreviewSlotDirtyLocked(screenKey);
                }
                if (!enabled)
                {
                    if (legacy == ScreenId.Valkyrie) try { ValkyrieDirectService.Stop(); } catch { }
                    else if (legacy == ScreenId.BoWei) try { BoWeiDirectService.Stop(); } catch { }
                    else try { ThermalrightDirectService.Stop(); } catch { }
                }
                else
                {
                    InvalidateScreen(legacy);
                    if (!_streaming) { _streaming = true; Start(); }
                }
                return;
            }

            ILcdDriver stopDriver = null;
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (_dynamicSlots.TryGetValue(screenKey ?? "", out slot))
                {
                    slot.Target = enabled;
                    MarkPreviewSlotDirtyLocked(screenKey);
                    if (enabled) slot.Dirty = true;
                    else stopDriver = slot.Driver;
                }
            }
            if (stopDriver != null)
            {
                try { stopDriver.ScreenOff(); } catch { }
                try { stopDriver.Stop(); } catch { }
            }
            else if (enabled && !_streaming)
            {
                _streaming = true;
                Start();
            }
        }

        public bool GetTarget(string screenKey)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                lock (_lock)
                {
                    if (legacy == ScreenId.BoWei) return _targetBoWei;
                    if (legacy == ScreenId.Thermalright) return _targetThermal;
                    return _targetValk;
                }
            }
            lock (_lock)
            {
                DynamicScreenSlot slot;
                return _dynamicSlots.TryGetValue(screenKey ?? "", out slot) && slot.Target;
            }
        }

        public void SetPreviewTarget(string screenKey)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                lock (_lock) { _previewScreenKey = screenKey; MarkPreviewSlotDirtyLocked(screenKey); }
                SetPreviewTarget(legacy);
                return;
            }
            lock (_lock)
            {
                _previewScreenKey = screenKey ?? ScreenKeys.Valkyrie;
                _dirtyPreview = true;
                MarkPreviewSlotDirtyLocked(_previewScreenKey);
            }
        }

        public void InvalidateScreen(string screenKey)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                InvalidateScreen(legacy);
                return;
            }
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (_dynamicSlots.TryGetValue(screenKey ?? "", out slot)) slot.Dirty = true;
                MarkPreviewSlotDirtyLocked(screenKey);
                if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                    _dirtyPreview = true;
            }
        }

        public void Edit(string screenKey, Action<LcdScene> mutation)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                Edit(legacy, mutation);
                _sensorWake.Set();
                return;
            }
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (_dynamicSlots.TryGetValue(screenKey ?? "", out slot))
                {
                    mutation(slot.Scene);
                    slot.Dirty = true;
                    MarkPreviewSlotDirtyLocked(screenKey);
                    if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                        _dirtyPreview = true;
                }
            }
            _sensorWake.Set();
        }

        // ---- Unified Content Loading API (Legacy + Dynamic) -------------------------

        public void LoadDashboard(string screenKey, string dashboardId)
        {
            string normId = DashboardRenderer.NormalizeId(dashboardId);
            Edit(screenKey, s =>
            {
                ReplaceSourceLocked(s, null);
                s.Background = BackgroundKind.Dashboard;
                s.DashboardId = normId;
                s.MediaBytes = null;
                s.MediaName = "";
                s.MediaPath = "";
                s.WallpaperType = "";
                s.WallpaperProps.Clear();
                s.Overlays.Clear();
            });
        }

        public void LoadSolidColor(string screenKey, Color color)
        {
            Edit(screenKey, s =>
            {
                ReplaceSourceLocked(s, null);
                s.Background = BackgroundKind.Color;
                s.BgColor = color;
                s.MediaBytes = null;
                s.MediaName = "";
                s.MediaPath = "";
                s.WallpaperType = "";
                s.WallpaperProps.Clear();
                s.Overlays.Clear();
            });
        }

        public bool LoadMediaAuto(string screenKey, string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            bool isGif = string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);
            if (!isGif)
            {
                try
                {
                    using (Image probe = Image.FromFile(path))
                    {
                        if (probe.FrameDimensionsList != null && probe.FrameDimensionsList.Length > 0)
                        {
                            var dim = new FrameDimension(probe.FrameDimensionsList[0]);
                            if (probe.GetFrameCount(dim) > 1) isGif = true;
                        }
                    }
                }
                catch { }
            }

            if (isGif) return LoadGif(screenKey, path);
            return LoadImage(screenKey, path);
        }

        private static StaticImageSource CreateStaticImageSource(byte[] bytes)
        {
            using (MemoryStream ms = new MemoryStream(bytes))
            using (Image tmp = Image.FromStream(ms))
                return new StaticImageSource(new Bitmap(tmp));
        }

        public bool LoadImage(string screenKey, string path)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                bool ok = LoadImage(legacy, path);
                if (ok) Edit(legacy, s => { s.Fit = FitMode.Fill; s.Overlays.Clear(); });
                return ok;
            }
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                StaticImageSource source = CreateStaticImageSource(bytes);
                lock (_lock)
                {
                    DynamicScreenSlot slot;
                    if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot)) { source.Dispose(); return false; }
                    ReplaceSourceLocked(slot.Scene, source);
                    slot.Scene.Background = BackgroundKind.Image;
                    slot.Scene.MediaName = Path.GetFileName(path);
                    slot.Scene.MediaPath = path;
                    slot.Scene.MediaBytes = bytes;
                    slot.Scene.WallpaperType = "";
                    slot.Scene.WallpaperProps.Clear();
                    slot.Scene.Overlays.Clear();
                    slot.Scene.Rotation = 0; slot.Scene.FlipH = false;
                    slot.Scene.Scale = 1.0; slot.Scene.ScaleX = 1.0; slot.Scene.ScaleY = 1.0;
                    slot.Scene.PanX = 0; slot.Scene.PanY = 0;
                    slot.Scene.Fit = FitMode.Fill;
                    slot.Dirty = true;
                    MarkPreviewSlotDirtyLocked(screenKey);
                    if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase)) _dirtyPreview = true;
                }
                return true;
            }
            catch (Exception ex) { Report(false, Loc.T("err.image") + ex.Message); return false; }
        }

        public bool LoadGif(string screenKey, string path)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                bool ok = LoadGif(legacy, path);
                if (ok) Edit(legacy, s => { s.Fit = FitMode.Fill; s.Overlays.Clear(); });
                return ok;
            }
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                GifState gif = GifState.LoadBytes(bytes);
                lock (_lock)
                {
                    DynamicScreenSlot slot;
                    if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot)) { gif.Dispose(); return false; }
                    ReplaceSourceLocked(slot.Scene, gif);
                    slot.Scene.Background = BackgroundKind.Gif;
                    slot.Scene.MediaName = Path.GetFileName(path);
                    slot.Scene.MediaPath = path;
                    slot.Scene.MediaBytes = bytes;
                    slot.Scene.WallpaperType = "";
                    slot.Scene.WallpaperProps.Clear();
                    slot.Scene.Overlays.Clear();
                    slot.Scene.Rotation = 0; slot.Scene.FlipH = false;
                    slot.Scene.Scale = 1.0; slot.Scene.ScaleX = 1.0; slot.Scene.ScaleY = 1.0;
                    slot.Scene.PanX = 0; slot.Scene.PanY = 0;
                    slot.Scene.Fit = FitMode.Fill;
                    slot.Dirty = true;
                    MarkPreviewSlotDirtyLocked(screenKey);
                    if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase)) _dirtyPreview = true;
                }
                return true;
            }
            catch (Exception ex) { Report(false, Loc.T("err.gif") + ex.Message); return false; }
        }

        public int EffectiveWallpaperFps(string screenKey)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy)) return EffectiveWallpaperFps(legacy);
            int baseFps = 25;
            int cap;
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (_dynamicSlots.TryGetValue(screenKey ?? "", out slot) && slot.Driver != null && slot.Driver.Capabilities != null)
                    baseFps = Math.Max(5, slot.Driver.Capabilities.DefaultFps);
                cap = _wallpaperMaxFps;
            }
            return (cap > 0 && cap < baseFps) ? cap : baseFps;
        }

        public void EffectiveWallpaperRenderSize(string screenKey, out int width, out int height)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                EffectiveWallpaperRenderSize(legacy, out width, out height);
                return;
            }
            int cw, ch;
            CanvasSize(screenKey, out cw, out ch);
            int scalePct;
            lock (_lock) { scalePct = _wallpaperRenderScale; }
            if (scalePct >= 100) { width = cw; height = ch; return; }
            double s = scalePct / 100.0;
            int w = Math.Max(64, ((int)Math.Round(cw * s) + 1) & ~1);
            int h = Math.Max(64, ((int)Math.Round(ch * s) + 1) & ~1);
            width = Math.Min(cw, w);
            height = Math.Min(ch, h);
        }

        public bool LoadWallpaper(string screenKey, string wallpaperDir, Dictionary<string, string> initialProps = null)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                bool ok = LoadWallpaper(legacy, wallpaperDir, initialProps);
                if (ok) Edit(legacy, s => s.Overlays.Clear());
                return ok;
            }
            try
            {
                WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(wallpaperDir);
                if (entry == null) throw new DirectoryNotFoundException(wallpaperDir ?? "");
                string rendererExe = ResolvedWallpaperRendererPath();
                if (string.IsNullOrEmpty(rendererExe)) throw new FileNotFoundException(Loc.T("err.wpeNoRenderer"));

                string assetsDir = ResolvedWallpaperAssetsDir();
                int rw, rh;
                EffectiveWallpaperRenderSize(screenKey, out rw, out rh);
                int fps = EffectiveWallpaperFps(screenKey);

                Dictionary<string, object> typedProps = WallpaperCatalog.ConvertPropsToTypedMap(initialProps, entry.Properties);
                Dictionary<string, object> gpuPayload = SnapshotWallpaperGpuPayload();
                var source = new WallpaperFrameSource(screenKey, rendererExe, entry.Directory, assetsDir, rw, rh, fps, typedProps, gpuPayload);
                SensorReading snapSensors = null;
                lock (_lock)
                {
                    DynamicScreenSlot slot;
                    if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot)) { source.Dispose(); return false; }
                    ReplaceSourceLocked(slot.Scene, source);
                    slot.Scene.MediaBytes = null;
                    slot.Scene.MediaName = entry.DisplayTitle;
                    slot.Scene.MediaPath = entry.Directory;
                    slot.Scene.WallpaperType = entry.Type ?? "scene";
                    slot.Scene.WallpaperProps.Clear();
                    if (initialProps != null)
                    {
                        foreach (KeyValuePair<string, string> kv in initialProps)
                            if (!string.IsNullOrEmpty(kv.Key)) slot.Scene.WallpaperProps[kv.Key] = kv.Value ?? "";
                    }
                    slot.Scene.Overlays.Clear();
                    slot.Scene.Background = BackgroundKind.Wallpaper;
                    slot.Scene.Scale = 1.0; slot.Scene.ScaleX = 1.0; slot.Scene.ScaleY = 1.0;
                    slot.Scene.PanX = 0; slot.Scene.PanY = 0; slot.Scene.Rotation = 0; slot.Scene.FlipH = false;
                    slot.Scene.Fit = FitMode.Fill;
                    if (slot.Scene.IsWebWallpaper() && _sensors != null && _sensors.Available)
                        snapSensors = _sensors;
                    slot.Dirty = true;
                    MarkPreviewSlotDirtyLocked(screenKey);
                    if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase)) _dirtyPreview = true;
                }
                if (snapSensors != null) source.SetSensors(BuildSensorPayload(snapSensors));
                _sensorWake.Set();
                return true;
            }
            catch (Exception ex)
            {
                Report(false, Loc.T("err.wallpaper") + ex.Message);
                return false;
            }
        }

        public void SetWallpaperProperties(string screenKey, Dictionary<string, string> overrides, List<WallpaperPropertyDef> defs = null)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                SetWallpaperProperties(legacy, overrides, defs);
                return;
            }
            if (overrides == null) return;
            WallpaperFrameSource wpe = null;
            string mediaPath = "";
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot) || slot.Scene.Background != BackgroundKind.Wallpaper)
                    return;
                foreach (KeyValuePair<string, string> kv in overrides)
                    if (!string.IsNullOrEmpty(kv.Key)) slot.Scene.WallpaperProps[kv.Key] = kv.Value ?? "";
                wpe = slot.Scene.Source as WallpaperFrameSource;
                mediaPath = slot.Scene.MediaPath;
                slot.Dirty = true;
                MarkPreviewSlotDirtyLocked(screenKey);
            }
            if (wpe == null) return;
            if (defs == null && !string.IsNullOrEmpty(mediaPath))
            {
                WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(mediaPath);
                if (entry != null) defs = entry.Properties;
            }
            wpe.SetProperties(WallpaperCatalog.ConvertPropsToTypedMap(overrides, defs));
        }

        public void ResetWallpaperProperties(string screenKey, List<WallpaperPropertyDef> defs)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                ResetWallpaperProperties(legacy, defs);
                return;
            }
            var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (defs != null)
            {
                foreach (WallpaperPropertyDef d in defs)
                    if (!string.IsNullOrEmpty(d.Key)) defaults[d.Key] = d.DefaultValue ?? "";
            }
            WallpaperFrameSource wpe = null;
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot)) return;
                slot.Scene.WallpaperProps.Clear();
                wpe = slot.Scene.Source as WallpaperFrameSource;
                slot.Dirty = true;
                MarkPreviewSlotDirtyLocked(screenKey);
            }
            if (wpe != null && defaults.Count > 0)
                wpe.SetProperties(WallpaperCatalog.ConvertPropsToTypedMap(defaults, defs));
        }

        public void SetBackgroundKind(string screenKey, BackgroundKind kind)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy)) { SetBackgroundKind(legacy, kind); return; }
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot)) return;
                if (kind == BackgroundKind.None || kind == BackgroundKind.Color || kind == BackgroundKind.Dashboard)
                    ReplaceSourceLocked(slot.Scene, null);
                slot.Scene.Background = kind;
                slot.Dirty = true;
                MarkPreviewSlotDirtyLocked(screenKey);
                if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase)) _dirtyPreview = true;
            }
        }

        public void CopyScene(string fromKey, string toKey)
        {
            if (string.Equals(fromKey, toKey, StringComparison.OrdinalIgnoreCase)) return;
            ScreenId fLegacy, tLegacy;
            if (ScreenKeys.TryToLegacy(fromKey, out fLegacy) && ScreenKeys.TryToLegacy(toKey, out tLegacy))
            {
                CopyScene(fLegacy, tLegacy);
                return;
            }
            SceneData data;
            lock (_lock) { data = ToData(Scene(fromKey)); }
            if (ScreenKeys.TryToLegacy(toKey, out tLegacy)) ApplyScene(tLegacy, data);
            else ApplyDynamicScene(toKey, data);
        }

        private void ApplyDynamicScene(string screenKey, SceneData d)
        {
            if (d == null) return;
            BackgroundKind bg = (BackgroundKind)d.Background;
            IBackgroundSource newSource = null;
            byte[] mediaBytes = bg == BackgroundKind.Wallpaper ? null : d.MediaData;
            string mediaName = string.IsNullOrEmpty(d.MediaPath) ? "" : Path.GetFileName(d.MediaPath);
            string wallpaperType = d.WallpaperType ?? "";

            if (mediaBytes == null && (bg == BackgroundKind.Image || bg == BackgroundKind.Gif) && !string.IsNullOrEmpty(d.MediaPath) && File.Exists(d.MediaPath))
            {
                try { mediaBytes = File.ReadAllBytes(d.MediaPath); } catch { }
            }
            try
            {
                if (bg == BackgroundKind.Image && mediaBytes != null)
                    newSource = CreateStaticImageSource(mediaBytes);
                else if (bg == BackgroundKind.Gif && mediaBytes != null)
                    newSource = GifState.LoadBytes(mediaBytes);
                else if (bg == BackgroundKind.Wallpaper && !string.IsNullOrEmpty(d.MediaPath) && Directory.Exists(d.MediaPath))
                {
                    WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(d.MediaPath);
                    string rendererExe = ResolvedWallpaperRendererPath();
                    if (entry != null && !string.IsNullOrEmpty(rendererExe))
                    {
                        int rw, rh;
                        EffectiveWallpaperRenderSize(screenKey, out rw, out rh);
                        int fps = EffectiveWallpaperFps(screenKey);
                        var propStrings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (d.WallpaperProps != null)
                            foreach (WallpaperPropEntry pe in d.WallpaperProps)
                                if (pe != null && !string.IsNullOrEmpty(pe.Key)) propStrings[pe.Key] = pe.Value ?? "";
                        Dictionary<string, object> typedProps = WallpaperCatalog.ConvertPropsToTypedMap(propStrings, entry.Properties);
                        newSource = new WallpaperFrameSource(screenKey, rendererExe, entry.Directory, ResolvedWallpaperAssetsDir(), rw, rh, fps, typedProps, SnapshotWallpaperGpuPayload());
                        mediaName = entry.DisplayTitle;
                        wallpaperType = entry.Type ?? "scene";
                    }
                    else
                    {
                        bg = BackgroundKind.Dashboard;
                    }
                }
            }
            catch { newSource = null; if (bg == BackgroundKind.Wallpaper) bg = BackgroundKind.Dashboard; }

            SensorReading snapSensors = null;
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot))
                {
                    if (newSource != null) newSource.Dispose();
                    return;
                }
                ReplaceSourceLocked(slot.Scene, newSource);
                slot.Scene.Background = bg;
                slot.Scene.MediaPath = d.MediaPath ?? "";
                slot.Scene.MediaName = mediaName;
                slot.Scene.WallpaperType = wallpaperType;
                slot.Scene.WallpaperProps.Clear();
                if (bg == BackgroundKind.Wallpaper && d.WallpaperProps != null)
                {
                    foreach (WallpaperPropEntry pe in d.WallpaperProps)
                        if (pe != null && !string.IsNullOrEmpty(pe.Key)) slot.Scene.WallpaperProps[pe.Key] = pe.Value ?? "";
                }
                slot.Scene.MediaBytes = mediaBytes;
                slot.Scene.BgColor = Color.FromArgb(d.BgColorArgb == 0 ? Color.FromArgb(11, 13, 18).ToArgb() : d.BgColorArgb);
                slot.Scene.DashboardId = DashboardRenderer.NormalizeId(d.DashboardId);
                slot.Scene.AccentColor = d.AccentColorArgb == 0 ? Color.FromArgb(94, 139, 255) : Color.FromArgb(d.AccentColorArgb);
                slot.Scene.RoundMask = d.RoundMask;
                slot.Scene.Rotation = d.Rotation;
                slot.Scene.FlipH = d.FlipH;
                slot.Scene.Scale = d.Scale > 0 ? d.Scale : 1.0;
                slot.Scene.ScaleX = d.ScaleX > 0 ? d.ScaleX : 1.0;
                slot.Scene.ScaleY = d.ScaleY > 0 ? d.ScaleY : 1.0;
                slot.Scene.PanX = d.PanX;
                slot.Scene.PanY = d.PanY;
                slot.Scene.Fit = Enum.IsDefined(typeof(FitMode), d.Fit) ? (FitMode)d.Fit : FitMode.Fill;
                slot.Scene.Overlays.Clear();
                if (d.Overlays != null)
                {
                    foreach (OverlayData od in d.Overlays)
                    {
                        slot.Scene.Overlays.Add(new Overlay
                        {
                            Kind = (OverlayKind)od.Kind,
                            Text = od.Text ?? "",
                            X = od.X,
                            Y = od.Y,
                            Size = od.Size > 0 ? od.Size : 0.2,
                            Rotation = od.Rotation,
                            Color = Color.FromArgb(od.ColorArgb == 0 ? Color.White.ToArgb() : od.ColorArgb),
                            ShowLabel = od.ShowLabel
                        });
                    }
                }
                if (slot.Scene.IsWebWallpaper() && _sensors != null && _sensors.Available)
                    snapSensors = _sensors;
                slot.Dirty = true;
                MarkPreviewSlotDirtyLocked(screenKey);
                if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase)) _dirtyPreview = true;
            }
            var wpeSource = newSource as WallpaperFrameSource;
            if (snapSensors != null && wpeSource != null)
                wpeSource.SetSensors(BuildSensorPayload(snapSensors));
        }

        // ---- Dynamic Engine Hooks (Sensors, Power, GPU, Loop) -----------------------

        private bool HasActiveDynamicWallpaperLocked()
        {
            foreach (DynamicScreenSlot slot in _dynamicSlots.Values)
                if (slot.Scene.Source is WallpaperFrameSource) return true;
            return false;
        }

        private bool HasAnyDynamicTarget()
        {
            lock (_lock)
            {
                foreach (DynamicScreenSlot slot in _dynamicSlots.Values)
                    if (slot.Target) return true;
                return false;
            }
        }

        private void MarkAllDynamicAndPreviewsDirtyLocked()
        {
            foreach (DynamicScreenSlot slot in _dynamicSlots.Values)
                slot.Dirty = true;
            MarkAllPreviewSlotsDirtyLocked();
        }

        private bool AnyDynamicNeedsSensorDataLocked()
        {
            foreach (DynamicScreenSlot slot in _dynamicSlots.Values)
                if (slot.Scene.NeedsSensorData()) return true;
            return false;
        }

        private bool AnyDynamicIsWebWallpaperLocked()
        {
            foreach (DynamicScreenSlot slot in _dynamicSlots.Values)
                if (slot.Scene.IsWebWallpaper()) return true;
            return false;
        }

        private List<WallpaperFrameSource> OnSensorsUpdatedDynamicLocked()
        {
            List<WallpaperFrameSource> wpes = null;
            foreach (DynamicScreenSlot slot in _dynamicSlots.Values)
            {
                if (slot.Scene.NeedsSensorData())
                {
                    slot.Dirty = true;
                    MarkPreviewSlotDirtyLocked(slot.ScreenKey);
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
            return wpes;
        }

        private void UnloadDynamicWallpapersLocked()
        {
            foreach (DynamicScreenSlot slot in _dynamicSlots.Values)
                UnloadWallpaperSourceLocked(slot.Scene);
        }

        private void RestoreDynamicWallpapersIfUnloaded()
        {
            List<string> keys;
            lock (_lock) { keys = new List<string>(_dynamicSlots.Keys); }
            for (int i = 0; i < keys.Count; i++)
                RespawnDynamicWallpaperIfNeeded(keys[i], onlyWhenUnloaded: true);
        }

        private void ReloadDynamicWallpapersForGpuChange()
        {
            List<string> keys;
            lock (_lock) { keys = new List<string>(_dynamicSlots.Keys); }
            for (int i = 0; i < keys.Count; i++)
                RespawnDynamicWallpaperIfNeeded(keys[i], onlyWhenUnloaded: false);
        }

        private void RespawnDynamicWallpaperIfNeeded(string screenKey, bool onlyWhenUnloaded)
        {
            string mediaPath;
            Dictionary<string, string> propsCopy;
            FitMode fit;
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (!_dynamicSlots.TryGetValue(screenKey, out slot)) return;
                if (slot.Scene.Background != BackgroundKind.Wallpaper || string.IsNullOrEmpty(slot.Scene.MediaPath)) return;
                if (onlyWhenUnloaded && slot.Scene.Source != null) return;
                if (!onlyWhenUnloaded && slot.Scene.Source == null) return;
                mediaPath = slot.Scene.MediaPath;
                propsCopy = new Dictionary<string, string>(slot.Scene.WallpaperProps, StringComparer.OrdinalIgnoreCase);
                fit = slot.Scene.Fit;
            }
            try
            {
                if (!Directory.Exists(mediaPath)) return;
                WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(mediaPath);
                string rendererExe = ResolvedWallpaperRendererPath();
                if (entry == null || string.IsNullOrEmpty(rendererExe)) return;

                int rw, rh;
                EffectiveWallpaperRenderSize(screenKey, out rw, out rh);
                int fps = EffectiveWallpaperFps(screenKey);
                var source = new WallpaperFrameSource(
                    screenKey, rendererExe, entry.Directory, ResolvedWallpaperAssetsDir(),
                    rw, rh, fps,
                    WallpaperCatalog.ConvertPropsToTypedMap(propsCopy, entry.Properties),
                    SnapshotWallpaperGpuPayload());
                source.EnsureSizeAndFps(rw, rh, fps, fit);

                SensorReading snapSensors = null;
                bool installed = false;
                lock (_lock)
                {
                    DynamicScreenSlot slot;
                    if (_dynamicSlots.TryGetValue(screenKey, out slot) &&
                        slot.Scene.Background == BackgroundKind.Wallpaper &&
                        string.Equals(slot.Scene.MediaPath, mediaPath, StringComparison.OrdinalIgnoreCase))
                    {
                        ReplaceSourceLocked(slot.Scene, source);
                        installed = true;
                        if (slot.Scene.IsWebWallpaper() && _sensors != null && _sensors.Available)
                            snapSensors = _sensors;
                        slot.Dirty = true;
                        MarkPreviewSlotDirtyLocked(screenKey);
                    }
                }
                if (!installed) { try { source.Dispose(); } catch { } return; }
                if (snapSensors != null) source.SetSensors(BuildSensorPayload(snapSensors));
            }
            catch { }
        }

        private void CaptureDynamicLocked(ProfileData p)
        {
            if (p.DynamicScreens == null) p.DynamicScreens = new List<ScreenProfileEntry>();
            p.DynamicScreens.Clear();
            var capturedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, DynamicScreenSlot> kv in _dynamicSlots)
            {
                capturedKeys.Add(kv.Key);
                p.DynamicScreens.Add(new ScreenProfileEntry
                {
                    ScreenKey = kv.Key,
                    Target = kv.Value.Target,
                    Scene = ToData(kv.Value.Scene)
                });
            }
            // Preserve saved profiles for dynamic screens not plugged in during this session.
            foreach (KeyValuePair<string, ScreenProfileEntry> kv in _pendingDynamicProfiles)
            {
                if (!capturedKeys.Contains(kv.Key) && kv.Value != null)
                    p.DynamicScreens.Add(kv.Value);
            }
        }

        private void ApplyDynamic(ProfileData p)
        {
            if (p == null || p.DynamicScreens == null) return;
            for (int i = 0; i < p.DynamicScreens.Count; i++)
            {
                ScreenProfileEntry entry = p.DynamicScreens[i];
                if (entry == null || string.IsNullOrEmpty(entry.ScreenKey)) continue;
                bool existsNow;
                lock (_lock)
                {
                    DynamicScreenSlot slot;
                    existsNow = _dynamicSlots.TryGetValue(entry.ScreenKey, out slot);
                    if (existsNow) slot.Target = entry.Target;
                    else _pendingDynamicProfiles[entry.ScreenKey] = entry;
                }
                if (existsNow) ApplyDynamicScene(entry.ScreenKey, entry.Scene);
            }
        }

        private void TickDynamicScreens(long now, int delta, bool streaming, out long nextWaitMs, out bool anyFast)
        {
            nextWaitMs = long.MaxValue;
            anyFast = false;

            List<DynamicScreenSlot> snapshot;
            bool previewEnabled;
            lock (_lock)
            {
                if (_dynamicSlots.Count == 0) return;
                snapshot = new List<DynamicScreenSlot>(_dynamicSlots.Values);
                previewEnabled = _previewEnabled;
                for (int i = 0; i < snapshot.Count; i++)
                {
                    if (snapshot[i].Scene.Source != null)
                        snapshot[i].Scene.Source.Advance(delta);
                }
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                DynamicScreenSlot slot = snapshot[i];
                WallpaperFrameSource wpe = slot.Scene.Source as WallpaperFrameSource;
                if (wpe != null)
                {
                    bool active = (streaming && slot.Target) || (previewEnabled && IsKeyVisibleInPreview(slot.ScreenKey, slot.Target));
                    wpe.SetPaused(!active);
                    if (active)
                    {
                        int rw, rh;
                        EffectiveWallpaperRenderSize(slot.ScreenKey, out rw, out rh);
                        wpe.EnsureSizeAndFps(rw, rh, EffectiveWallpaperFps(slot.ScreenKey), slot.Scene.Fit);
                    }
                }

                if (!streaming || !slot.Target || slot.Driver == null) continue;

                int intervalMs = slot.Driver.Capabilities != null ? Math.Max(16, slot.Driver.Capabilities.StreamIntervalMs) : 40;
                if (slot.Scene.Background == BackgroundKind.Wallpaper)
                {
                    int fps = EffectiveWallpaperFps(slot.ScreenKey);
                    if (fps > 0) intervalMs = Math.Max(intervalMs, 1000 / fps);
                }
                else if (slot.Scene.Background != BackgroundKind.Gif)
                {
                    intervalMs = slot.Scene.Background == BackgroundKind.Dashboard
                        ? 1500
                        : (slot.Scene.NeedsSensorData() ? 1000 : int.MaxValue);
                }

                bool hasNewWpe = wpe == null || wpe.HasPendingFrame || wpe.LastFrameSequence != slot.LastStreamedWallpaperSeq;
                if (slot.Dirty || (ShouldRefresh(now, slot.LastPushMs, intervalMs) && hasNewWpe))
                {
                    PushDynamicSlot(slot);
                    slot.LastPushMs = now;
                    slot.Dirty = false;
                    if (wpe != null) slot.LastStreamedWallpaperSeq = wpe.LastFrameSequence;
                }

                if (intervalMs != int.MaxValue)
                {
                    if (intervalMs <= 200) anyFast = true;
                    long wait = (slot.LastPushMs + intervalMs) - _engineClock.ElapsedMilliseconds;
                    if (wait < nextWaitMs) nextWaitMs = wait;
                }
            }
        }

        private void PushDynamicSlot(DynamicScreenSlot slot)
        {
            try
            {
                ILcdDriver driver = slot.Driver;
                if (driver == null) return;
                int wireW = Math.Max(1, driver.NativeWidth);
                int wireH = Math.Max(1, driver.NativeHeight);
                int rot = slot.Rotation;
                int canvasW = (rot == 90 || rot == 270) ? wireH : wireW;
                int canvasH = (rot == 90 || rot == 270) ? wireW : wireH;

                using (Bitmap bmp = RenderSceneObject(slot.Scene, canvasW, canvasH))
                {
                    ApplyHardwareRotation(bmp, rot);
                    DirectSendResult result;
                    if (driver.Capabilities != null && driver.Capabilities.PreferredInput == FrameInputFormat.GdiBitmap)
                        result = driver.PushBitmap(bmp);
                    else
                        result = driver.PushBgra(BgraFromBitmap(bmp, ref slot.BgraBuf), wireW, wireH);

                    slot.LastError = result.Success ? null : (driver.DisplayName + ": " + result.Message);
                    if (!result.Success)
                        Report(false, slot.LastError);
                }
            }
            catch (Exception ex)
            {
                slot.LastError = (slot.Driver != null ? slot.Driver.DisplayName : slot.ScreenKey) + ": " + ex.Message;
                Report(false, slot.LastError);
            }
        }

        private void RenderDynamicPreview(string screenKey)
        {
            try
            {
                LcdScene scene = Scene(screenKey);
                int canvasW, canvasH;
                CanvasSize(screenKey, out canvasW, out canvasH);
                double sc = Math.Min(1.0, Math.Min(768.0 / canvasW, 768.0 / canvasH));
                int w = Math.Max(1, (int)Math.Round(canvasW * sc));
                int h = Math.Max(1, (int)Math.Round(canvasH * sc));
                using (Bitmap bmp = RenderSceneObject(scene, w, h))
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

        private void ShutdownDynamic()
        {
            List<ILcdDriver> drivers;
            lock (_lock)
            {
                drivers = new List<ILcdDriver>(_dynamicSlots.Count);
                foreach (DynamicScreenSlot slot in _dynamicSlots.Values)
                    if (slot.Driver != null) drivers.Add(slot.Driver);
            }
            for (int i = 0; i < drivers.Count; i++)
            {
                try { drivers[i].Stop(); } catch { }
            }
        }

        private void DisposeDynamicSourcesLocked()
        {
            foreach (DynamicScreenSlot slot in _dynamicSlots.Values)
            {
                try { slot.Scene.DisposeSources(); } catch { }
            }
        }
    }
}
