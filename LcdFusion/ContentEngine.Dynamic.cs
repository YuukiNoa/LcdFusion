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
        // Triple-buffered preview slot: Writing is engine-owned, Ready is the lock-swapped mailbox,
        // and Reading is UI-consumer-owned so WriteableBitmap.WritePixels never holds _previewLock.
        private sealed class PreviewSlot
        {
            public string ScreenKey;
            public byte[] Ready;
            public byte[] Writing;
            public byte[] Reading;
            public int ReadyWidth;
            public int ReadyHeight;
            public long ReadySeq;
            public int ReadingWidth;
            public int ReadingHeight;
            public long ReadingSeq;
            public long LastRenderMs;
            public ulong LastSourceSeq;
            public bool Dirty = true;
        }

        private readonly Dictionary<string, PreviewSlot> _previewSlots =
            new Dictionary<string, PreviewSlot>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _visiblePreviewKeys = new List<string>();
        private bool _focusedPreviewMode;

        // ---- Unified Screen Slot Helpers --------------------------------------------

        private ScreenSlot GetSlotOrFallbackLocked(string screenKey)
        {
            ScreenSlot slot;
            if (!string.IsNullOrEmpty(screenKey) && _slots.TryGetValue(screenKey, out slot))
                return slot;
            return _slots[ScreenKeys.Valkyrie];
        }

        private static void GetSlotNativeSizeLocked(ScreenSlot slot, out int width, out int height)
        {
            if (slot != null && slot.Driver != null)
            {
                width = Math.Max(1, slot.Driver.NativeWidth);
                height = Math.Max(1, slot.Driver.NativeHeight);
                return;
            }
            if (slot != null)
            {
                width = Math.Max(1, slot.DefaultWidth);
                height = Math.Max(1, slot.DefaultHeight);
                return;
            }
            width = 480;
            height = 480;
        }

        private static int GetSlotTargetFpsLocked(ScreenSlot slot)
        {
            if (slot != null && slot.Driver != null && slot.Driver.Capabilities != null)
                return Math.Max(5, slot.Driver.Capabilities.DefaultFps);
            return slot != null ? Math.Max(5, slot.DefaultFps) : 25;
        }

        // ---- Unified Device Sync ----------------------------------------------------

        public void SyncDynamicScreens(DeviceSnapshot snapshot, AppSettings settings)
        {
            SyncScreens(snapshot, settings);
        }

        public void SyncScreens(DeviceSnapshot snapshot, AppSettings settings)
        {
            if (snapshot == null || snapshot.Devices == null) return;

            var presentKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var devicesNeedingDriver = new List<DeviceInfo>();

            lock (_lock)
            {
                for (int i = 0; i < snapshot.Devices.Length; i++)
                {
                    DeviceInfo dev = snapshot.Devices[i];
                    if (dev == null || !dev.Present || dev.Registration == null || string.IsNullOrEmpty(dev.ScreenKey))
                        continue;
                    presentKeys.Add(dev.ScreenKey);

                    ScreenSlot existing;
                    if (!_slots.TryGetValue(dev.ScreenKey, out existing) || existing.Driver == null)
                        devicesNeedingDriver.Add(dev);
                }
            }

            // Create and configure newly connected drivers OUTSIDE _lock so initial panel/brightness setup
            // never holds _lock and completes before the render loop sees slot.Driver != null.
            var readyDrivers = new List<KeyValuePair<DeviceInfo, ILcdDriver>>(devicesNeedingDriver.Count);
            for (int i = 0; i < devicesNeedingDriver.Count; i++)
            {
                DeviceInfo dev = devicesNeedingDriver[i];
                ILcdDriver driver = DeviceRegistry.GetOrCreateDriver(dev.Registration);
                if (driver == null) continue;

                if (settings != null)
                {
                    IPanelConfigurableDriver panelCfg = driver.AsCapability<IPanelConfigurableDriver>();
                    if (panelCfg != null)
                    {
                        try { panelCfg.ConfigurePanel(settings.ValkyriePanel, settings.LastDetectedValkyriePanel ?? ""); } catch { }
                    }

                    if (driver.Capabilities != null && driver.Capabilities.SupportsAnyBrightness)
                    {
                        int br = settings.GetBrightness(dev.ScreenKey);
                        if (br >= 0 && br <= 100)
                        {
                            try { driver.SetBrightness(br); } catch { }
                        }
                    }
                }

                readyDrivers.Add(new KeyValuePair<DeviceInfo, ILcdDriver>(dev, driver));
            }

            List<KeyValuePair<string, ScreenProfileEntry>> toApply = null;
            List<string> unpluggedKeysToDispose = null;
            bool anyAttached = false;

            lock (_lock)
            {
                for (int i = 0; i < readyDrivers.Count; i++)
                {
                    DeviceInfo dev = readyDrivers[i].Key;
                    ILcdDriver driver = readyDrivers[i].Value;

                    ScreenSlot slot;
                    if (!_slots.TryGetValue(dev.ScreenKey, out slot))
                    {
                        bool allowAutoRot = IsValkyrieKey(dev.ScreenKey);
                        slot = new ScreenSlot
                        {
                            ScreenKey = dev.ScreenKey,
                            Driver = driver,
                            DefaultWidth = Math.Max(1, driver.NativeWidth),
                            DefaultHeight = Math.Max(1, driver.NativeHeight),
                            DefaultFps = driver.Capabilities != null ? Math.Max(5, driver.Capabilities.DefaultFps) : 25,
                            DefaultStreamIntervalMs = driver.Capabilities != null ? Math.Max(16, driver.Capabilities.StreamIntervalMs) : 40,
                            AllowAutoRotation = allowAutoRot,
                            Rotation = settings != null ? NormalizeRotationSetting(settings.GetRotation(dev.ScreenKey), allowAutoRot) : (allowAutoRot ? -1 : 0),
                            Target = true,
                            Dirty = true
                        };

                        InitDefaultScene(slot.Scene);
                        if (settings != null)
                            slot.Scene.RoundMask = settings.GetRoundMask(dev.ScreenKey);

                        _slots[dev.ScreenKey] = slot;
                        anyAttached = true;

                        ScreenProfileEntry pending;
                        if (_pendingProfiles.TryGetValue(dev.ScreenKey, out pending))
                        {
                            slot.Target = pending.Target;
                            _pendingProfiles.Remove(dev.ScreenKey);
                            if (toApply == null) toApply = new List<KeyValuePair<string, ScreenProfileEntry>>();
                            toApply.Add(new KeyValuePair<string, ScreenProfileEntry>(dev.ScreenKey, pending));
                        }
                    }
                    else if (slot.Driver == null)
                    {
                        // First attach of a pre-seeded slot or hot-replug of a previously unplugged screen:
                        // preserve existing scene/target state while binding the fresh driver.
                        slot.Driver = driver;
                        slot.HardwareError = null;
                        slot.NeedsRetry = false;
                        MarkSlotDirtyLocked(slot);
                        anyAttached = true;

                        if (slot.Target && slot.Scene.Background == BackgroundKind.Wallpaper &&
                            slot.Scene.Source == null && !string.IsNullOrEmpty(slot.Scene.MediaPath))
                        {
                            QueueWallpaperRestoreLocked(dev.ScreenKey);
                        }
                    }
                }

                // Detach & queue disposal for unplugged screens (keep ScreenSlot in memory for hot-replug).
                foreach (KeyValuePair<string, ScreenSlot> kv in _slots)
                {
                    if (!presentKeys.Contains(kv.Key) && kv.Value.Driver != null)
                    {
                        kv.Value.Driver = null;
                        kv.Value.HardwareError = null;
                        kv.Value.NeedsRetry = false;
                        UnloadWallpaperSourceLocked(kv.Value.Scene);
                        CancelWallpaperRestoreLocked(kv.Key);
                        if (unpluggedKeysToDispose == null) unpluggedKeysToDispose = new List<string>();
                        unpluggedKeysToDispose.Add(kv.Key);
                    }
                }
            }

            // Execute all USB/HID/serial I/O and driver/renderer teardown OUTSIDE _lock.
            if (unpluggedKeysToDispose != null)
            {
                for (int i = 0; i < unpluggedKeysToDispose.Count; i++)
                {
                    try { DeviceRegistry.RemoveAndDisposeDriver(unpluggedKeysToDispose[i]); } catch { }
                }
                DrainPendingDisposeOffLock(asyncWhenAlive: true);
            }

            if (toApply != null)
            {
                for (int i = 0; i < toApply.Count; i++)
                    ApplyScene(toApply[i].Key, toApply[i].Value.Scene, spawnWallpaper: toApply[i].Value.Target);
            }

            if (anyAttached || unpluggedKeysToDispose != null || toApply != null)
            {
                PublishCombinedStatus();
                SignalLoopWake();
                SignalSensorWake();
            }
        }

        // ---- Unified Screen Query & Editing API (plus thin ScreenId shims) ----------

        public ILcdDriver GetDriver(string screenKey)
        {
            if (string.IsNullOrEmpty(screenKey)) return null;
            lock (_lock)
            {
                ScreenSlot slot;
                if (_slots.TryGetValue(screenKey, out slot) && slot.Driver != null)
                    return slot.Driver;
            }
            return DeviceRegistry.GetDriver(screenKey);
        }

        public LcdScene Scene(ScreenId screen) { return Scene(ScreenKeys.FromLegacy(screen)); }

        public LcdScene Scene(string screenKey)
        {
            lock (_lock) { return GetSlotOrFallbackLocked(screenKey).Scene; }
        }

        public SceneSnapshot GetSceneSnapshot(ScreenId screen) { return GetSceneSnapshot(ScreenKeys.FromLegacy(screen)); }

        public SceneSnapshot GetSceneSnapshot(string screenKey)
        {
            lock (_lock) { return GetSlotOrFallbackLocked(screenKey).Scene.ToSnapshot(); }
        }

        public void NativeSize(ScreenId screen, out int width, out int height)
        {
            NativeSize(ScreenKeys.FromLegacy(screen), out width, out height);
        }

        public void NativeSize(string screenKey, out int width, out int height)
        {
            lock (_lock)
            {
                ScreenSlot slot;
                if (!string.IsNullOrEmpty(screenKey) && _slots.TryGetValue(screenKey, out slot))
                {
                    GetSlotNativeSizeLocked(slot, out width, out height);
                    return;
                }
            }
            width = 480;
            height = 480;
        }

        public int EffectiveRotation(ScreenId screen) { return EffectiveRotation(ScreenKeys.FromLegacy(screen)); }

        public int EffectiveRotation(string screenKey)
        {
            int raw;
            bool allowAuto;
            int nativeW, nativeH;
            lock (_lock)
            {
                ScreenSlot slot;
                if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out slot))
                    return 0;
                raw = slot.Rotation;
                allowAuto = slot.AllowAutoRotation;
                GetSlotNativeSizeLocked(slot, out nativeW, out nativeH);
            }
            if (allowAuto && raw < 0)
            {
                // The 360x960 Valkyrie secondary display is physically mounted landscape (960x360, wire rotated 90° CCW).
                // Rotating the 960x360 canvas 90° CW before sending makes the physical display upright.
                return (nativeW == 360 && nativeH == 960) ? 90 : 0;
            }
            return raw < 0 ? 0 : raw;
        }

        public void SetScreenRotation(ScreenId screen, int degrees) { SetScreenRotation(ScreenKeys.FromLegacy(screen), degrees); }

        public void SetScreenRotation(string screenKey, int degrees)
        {
            lock (_lock)
            {
                ScreenSlot slot;
                if (!string.IsNullOrEmpty(screenKey) && _slots.TryGetValue(screenKey, out slot))
                {
                    slot.Rotation = NormalizeRotationSetting(degrees, slot.AllowAutoRotation);
                    MarkSlotDirtyLocked(slot);
                }
            }
            SignalLoopWake();
        }

        public void CanvasSize(ScreenId screen, out int width, out int height)
        {
            CanvasSize(ScreenKeys.FromLegacy(screen), out width, out height);
        }

        public void CanvasSize(string screenKey, out int width, out int height)
        {
            int wireW, wireH;
            NativeSize(screenKey, out wireW, out wireH);
            int rot = EffectiveRotation(screenKey);
            if (rot == 90 || rot == 270) { width = wireH; height = wireW; }
            else { width = wireW; height = wireH; }
        }

        public int EffectiveWallpaperFps(ScreenId screen) { return EffectiveWallpaperFps(ScreenKeys.FromLegacy(screen)); }

        public int EffectiveWallpaperFps(string screenKey)
        {
            int baseFps;
            int cap;
            lock (_lock)
            {
                ScreenSlot slot;
                baseFps = (!string.IsNullOrEmpty(screenKey) && _slots.TryGetValue(screenKey, out slot))
                    ? GetSlotTargetFpsLocked(slot)
                    : 25;
                cap = _wallpaperMaxFps;
            }
            return (cap > 0 && cap < baseFps) ? cap : baseFps;
        }

        public void EffectiveWallpaperRenderSize(ScreenId screen, out int width, out int height)
        {
            EffectiveWallpaperRenderSize(ScreenKeys.FromLegacy(screen), out width, out height);
        }

        public void EffectiveWallpaperRenderSize(string screenKey, out int width, out int height)
        {
            int ignoredLogW, ignoredLogH;
            EffectiveWallpaperSizes(screenKey, out width, out height, out ignoredLogW, out ignoredLogH);
        }

        private void EffectiveWallpaperSizes(string screenKey, out int renderW, out int renderH, out int logicalW, out int logicalH)
        {
            CanvasSize(screenKey, out logicalW, out logicalH);
            int scalePct;
            lock (_lock) { scalePct = _wallpaperRenderScale; }
            if (scalePct >= 100) { renderW = logicalW; renderH = logicalH; return; }
            double s = scalePct / 100.0;
            int w = Math.Max(64, ((int)Math.Round(logicalW * s) + 1) & ~1);
            int h = Math.Max(64, ((int)Math.Round(logicalH * s) + 1) & ~1);
            renderW = Math.Min(logicalW, w);
            renderH = Math.Min(logicalH, h);
        }

        public void SetTargets(bool valkyrie, bool bowei, bool thermalright)
        {
            var driversToStop = new List<ILcdDriver>(3);
            bool needSyncDrain;
            lock (_lock)
            {
                ApplyTargetChangeLocked(ScreenKeys.Valkyrie, valkyrie, driversToStop);
                ApplyTargetChangeLocked(ScreenKeys.BoWei, bowei, driversToStop);
                ApplyTargetChangeLocked(ScreenKeys.Thermalright, thermalright, driversToStop);
                needSyncDrain = !_alive && _pendingDispose.Count > 0;
            }
            if (needSyncDrain) DrainPendingDisposeOffLock(asyncWhenAlive: false);
            for (int i = 0; i < driversToStop.Count; i++)
            {
                try { driversToStop[i].ScreenOff(); } catch { }
                try { driversToStop[i].Stop(); } catch { }
            }
            SignalLoopWake();
            SignalSensorWake();
        }

        public void SetTarget(string screenKey, bool enabled)
        {
            var driversToStop = new List<ILcdDriver>(1);
            bool needSyncDrain;
            lock (_lock)
            {
                ApplyTargetChangeLocked(screenKey, enabled, driversToStop);
                needSyncDrain = !_alive && _pendingDispose.Count > 0;
            }
            if (needSyncDrain) DrainPendingDisposeOffLock(asyncWhenAlive: false);
            for (int i = 0; i < driversToStop.Count; i++)
            {
                try { driversToStop[i].ScreenOff(); } catch { }
                try { driversToStop[i].Stop(); } catch { }
            }
            if (enabled && !_streaming)
            {
                _streaming = true;
                Start();
            }
            SignalLoopWake();
            SignalSensorWake();
        }

        private void ApplyTargetChangeLocked(string screenKey, bool enabled, List<ILcdDriver> driversToStop)
        {
            ScreenSlot slot;
            if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out slot)) return;
            bool wasOn = slot.Target;
            slot.Target = enabled;
            if (enabled)
            {
                MarkSlotDirtyLocked(slot);
                if (slot.Scene.Background == BackgroundKind.Wallpaper &&
                    slot.Scene.Source == null && !string.IsNullOrEmpty(slot.Scene.MediaPath))
                {
                    QueueWallpaperRestoreLocked(screenKey);
                }
            }
            else
            {
                slot.HardwareError = null;
                slot.WallpaperError = null;
                slot.NeedsRetry = false;
                UnloadWallpaperSourceLocked(slot.Scene);
                CancelWallpaperRestoreLocked(screenKey);
                if (wasOn && slot.Driver != null)
                    driversToStop.Add(slot.Driver);
            }
        }

        public bool GetTarget(string screenKey)
        {
            lock (_lock)
            {
                ScreenSlot slot;
                return !string.IsNullOrEmpty(screenKey) && _slots.TryGetValue(screenKey, out slot) && slot.Target;
            }
        }

        public ScreenId PreviewScreen
        {
            get
            {
                lock (_lock)
                {
                    ScreenId id;
                    return ScreenKeys.TryToLegacy(_previewScreenKey, out id) ? id : ScreenId.Valkyrie;
                }
            }
        }

        public void SetPreviewTarget(ScreenId screen) { SetPreviewTarget(ScreenKeys.FromLegacy(screen)); }

        public void SetPreviewTarget(string screenKey)
        {
            lock (_lock)
            {
                _previewScreenKey = string.IsNullOrEmpty(screenKey) ? ScreenKeys.Valkyrie : screenKey;
                _dirtyPreview = true;
                MarkPreviewSlotDirtyLocked(_previewScreenKey);
            }
            SignalLoopWake();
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
            if (!enabled)
            {
                TrimPreviewBuffers();
            }
            else
            {
                SignalLoopWake();
                SignalSensorWake();
            }
        }

        public void InvalidateScreen(ScreenId screen) { InvalidateScreen(ScreenKeys.FromLegacy(screen)); }

        public void InvalidateScreen(string screenKey)
        {
            lock (_lock)
            {
                ScreenSlot slot;
                if (!string.IsNullOrEmpty(screenKey) && _slots.TryGetValue(screenKey, out slot))
                    MarkSlotDirtyLocked(slot);
                else
                    MarkPreviewSlotDirtyLocked(screenKey);
            }
            SignalLoopWake();
        }

        public void InvalidateAllScreens()
        {
            lock (_lock) { MarkAllSlotsDirtyLocked(); }
            SignalLoopWake();
        }

        public void Edit(ScreenId screen, Action<LcdScene> mutation) { Edit(ScreenKeys.FromLegacy(screen), mutation); }

        public void Edit(string screenKey, Action<LcdScene> mutation)
        {
            if (mutation == null) return;
            lock (_lock)
            {
                ScreenSlot slot;
                if (!string.IsNullOrEmpty(screenKey) && _slots.TryGetValue(screenKey, out slot))
                {
                    mutation(slot.Scene);
                    MarkSlotDirtyLocked(slot);
                }
            }
            SignalLoopWake();
            SignalSensorWake();
        }

        // ---- Unified Content Loading API --------------------------------------------

        public void LoadDashboard(string screenKey, string dashboardId)
        {
            string normId = DashboardRenderer.NormalizeId(dashboardId);
            Edit(screenKey, s =>
            {
                ReplaceSourceLocked(s, null);
                s.Background = BackgroundKind.Dashboard;
                s.DashboardId = normId;
                s.MediaBytes = null;
                s.MediaBlobRef = "";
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
                s.MediaBlobRef = "";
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
            try
            {
                // Single read + single decode pass (avoids reading file twice and decoding twice).
                byte[] bytes = File.ReadAllBytes(path);
                bool isGif = string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);
                Bitmap preDecoded = null;

                if (!isGif)
                {
                    using (MemoryStream ms = new MemoryStream(bytes))
                    using (Image img = Image.FromStream(ms))
                    {
                        if (img.FrameDimensionsList != null && img.FrameDimensionsList.Length > 0)
                        {
                            var dim = new FrameDimension(img.FrameDimensionsList[0]);
                            if (img.GetFrameCount(dim) > 1) isGif = true;
                        }
                        if (!isGif)
                            preDecoded = new Bitmap(img);
                    }
                }

                if (isGif)
                    return LoadGifFromBytes(screenKey, path, bytes, clearOverlays: true);

                return LoadImageFromBytes(screenKey, path, bytes, clearOverlays: true, preDecoded: preDecoded);
            }
            catch (Exception ex)
            {
                Report(false, Loc.T("err.image") + ex.Message);
                return false;
            }
        }

        private static StaticImageSource CreateStaticImageSource(byte[] bytes)
        {
            using (MemoryStream ms = new MemoryStream(bytes))
            using (Image tmp = Image.FromStream(ms))
                return new StaticImageSource(new Bitmap(tmp));
        }

        public bool LoadImage(ScreenId screen, string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                return LoadImageFromBytes(ScreenKeys.FromLegacy(screen), path, bytes, clearOverlays: false);
            }
            catch (Exception ex) { Report(false, Loc.T("err.image") + ex.Message); return false; }
        }

        public bool LoadImage(string screenKey, string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                return LoadImageFromBytes(screenKey, path, bytes, clearOverlays: true);
            }
            catch (Exception ex) { Report(false, Loc.T("err.image") + ex.Message); return false; }
        }

        internal bool LoadImageFromBytes(string screenKey, string path, byte[] bytes, bool clearOverlays, Bitmap preDecoded = null)
        {
            Bitmap ownedBitmap = preDecoded;
            try
            {
                StaticImageSource source = ownedBitmap != null
                    ? new StaticImageSource(ownedBitmap)
                    : CreateStaticImageSource(bytes);
                ownedBitmap = null; // owned by StaticImageSource now
                lock (_lock)
                {
                    ScreenSlot slot;
                    if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out slot))
                    {
                        source.Dispose();
                        return false;
                    }
                    ReplaceSourceLocked(slot.Scene, source);
                    slot.Scene.Background = BackgroundKind.Image;
                    slot.Scene.MediaName = string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path);
                    slot.Scene.MediaPath = path ?? "";
                    slot.Scene.MediaBytes = bytes;
                    slot.Scene.MediaBlobRef = "";
                    slot.Scene.WallpaperType = "";
                    slot.Scene.WallpaperProps.Clear();
                    if (clearOverlays) slot.Scene.Overlays.Clear();
                    slot.Scene.Rotation = 0; slot.Scene.FlipH = false;
                    slot.Scene.Scale = 1.0; slot.Scene.ScaleX = 1.0; slot.Scene.ScaleY = 1.0;
                    slot.Scene.PanX = 0; slot.Scene.PanY = 0;
                    if (clearOverlays) slot.Scene.Fit = FitMode.Fill;
                    MarkSlotDirtyLocked(slot);
                }
                SignalLoopWake();
                return true;
            }
            catch (Exception ex)
            {
                if (ownedBitmap != null) { try { ownedBitmap.Dispose(); } catch { } }
                Report(false, Loc.T("err.image") + ex.Message);
                return false;
            }
        }

        public bool LoadGif(ScreenId screen, string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                return LoadGifFromBytes(ScreenKeys.FromLegacy(screen), path, bytes, clearOverlays: false);
            }
            catch (Exception ex) { Report(false, Loc.T("err.gif") + ex.Message); return false; }
        }

        public bool LoadGif(string screenKey, string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                return LoadGifFromBytes(screenKey, path, bytes, clearOverlays: true);
            }
            catch (Exception ex) { Report(false, Loc.T("err.gif") + ex.Message); return false; }
        }

        internal bool LoadGifFromBytes(string screenKey, string path, byte[] bytes, bool clearOverlays)
        {
            try
            {
                GifState gif = GifState.LoadBytes(bytes);
                lock (_lock)
                {
                    ScreenSlot slot;
                    if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out slot))
                    {
                        gif.Dispose();
                        return false;
                    }
                    ReplaceSourceLocked(slot.Scene, gif);
                    slot.Scene.Background = BackgroundKind.Gif;
                    slot.Scene.MediaName = string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path);
                    slot.Scene.MediaPath = path ?? "";
                    slot.Scene.MediaBytes = bytes;
                    slot.Scene.MediaBlobRef = "";
                    slot.Scene.WallpaperType = "";
                    slot.Scene.WallpaperProps.Clear();
                    if (clearOverlays) slot.Scene.Overlays.Clear();
                    slot.Scene.Rotation = 0; slot.Scene.FlipH = false;
                    slot.Scene.Scale = 1.0; slot.Scene.ScaleX = 1.0; slot.Scene.ScaleY = 1.0;
                    slot.Scene.PanX = 0; slot.Scene.PanY = 0;
                    if (clearOverlays) slot.Scene.Fit = FitMode.Fill;
                    MarkSlotDirtyLocked(slot);
                }
                SignalLoopWake();
                return true;
            }
            catch (Exception ex) { Report(false, Loc.T("err.gif") + ex.Message); return false; }
        }

        public bool LoadWallpaper(ScreenId screen, string wallpaperDir, Dictionary<string, string> initialProps = null)
        {
            return LoadWallpaperCore(ScreenKeys.FromLegacy(screen), wallpaperDir, initialProps, clearOverlays: false);
        }

        public bool LoadWallpaper(string screenKey, string wallpaperDir, Dictionary<string, string> initialProps = null)
        {
            return LoadWallpaperCore(screenKey, wallpaperDir, initialProps, clearOverlays: true);
        }

        private bool LoadWallpaperCore(string screenKey, string wallpaperDir, Dictionary<string, string> initialProps, bool clearOverlays)
        {
            try
            {
                WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(wallpaperDir);
                if (entry == null) throw new DirectoryNotFoundException(wallpaperDir ?? "");
                string rendererExe = ResolvedWallpaperRendererPath();
                if (string.IsNullOrEmpty(rendererExe)) throw new FileNotFoundException(Loc.T("err.wpeNoRenderer"));

                string assetsDir = ResolvedWallpaperAssetsDir();
                int rw, rh, lw, lh;
                EffectiveWallpaperSizes(screenKey, out rw, out rh, out lw, out lh);
                int fps = EffectiveWallpaperFps(screenKey);

                Dictionary<string, object> typedProps = WallpaperCatalog.ConvertPropsToTypedMap(initialProps, entry.Properties);
                Dictionary<string, object> gpuPayload = SnapshotWallpaperGpuPayload();
                bool targetOn;
                lock (_lock)
                {
                    ScreenSlot checkSlot;
                    if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out checkSlot)) return false;
                    targetOn = checkSlot.Target;
                }
                WallpaperFrameSource source = targetOn
                    ? new WallpaperFrameSource(screenKey, rendererExe, entry.Directory, assetsDir, rw, rh, fps, typedProps, gpuPayload, FitMode.Fill, lw, lh)
                    : null;
                SensorReading snapSensors = null;
                lock (_lock)
                {
                    ScreenSlot slot;
                    if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out slot))
                    {
                        if (source != null) source.Dispose();
                        return false;
                    }
                    ReplaceSourceLocked(slot.Scene, source);
                    slot.Scene.MediaBytes = null;
                    slot.Scene.MediaBlobRef = "";
                    slot.Scene.MediaName = entry.DisplayTitle;
                    slot.Scene.MediaPath = entry.Directory;
                    slot.Scene.WallpaperType = entry.Type ?? "scene";
                    slot.Scene.WallpaperProps.Clear();
                    if (initialProps != null)
                    {
                        foreach (KeyValuePair<string, string> kv in initialProps)
                            if (!string.IsNullOrEmpty(kv.Key)) slot.Scene.WallpaperProps[kv.Key] = kv.Value ?? "";
                    }
                    if (clearOverlays) slot.Scene.Overlays.Clear();
                    slot.Scene.Background = BackgroundKind.Wallpaper;
                    slot.Scene.Scale = 1.0; slot.Scene.ScaleX = 1.0; slot.Scene.ScaleY = 1.0;
                    slot.Scene.PanX = 0; slot.Scene.PanY = 0; slot.Scene.Rotation = 0; slot.Scene.FlipH = false;
                    slot.Scene.Fit = FitMode.Fill;
                    if (source != null && slot.Scene.IsWebWallpaper() && _sensors != null && _sensors.Available)
                        snapSensors = _sensors;
                    if (targetOn) MarkSlotDirtyLocked(slot);
                }
                if (snapSensors != null && source != null) source.SetSensors(BuildSensorPayload(snapSensors));
                SignalLoopWake();
                SignalSensorWake();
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
            SetWallpaperProperties(ScreenKeys.FromLegacy(screen), overrides, defs);
        }

        public void SetWallpaperProperties(string screenKey, Dictionary<string, string> overrides, List<WallpaperPropertyDef> defs = null)
        {
            if (overrides == null) return;
            WallpaperFrameSource wpe;
            string mediaPath;
            lock (_lock)
            {
                ScreenSlot slot;
                if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out slot) ||
                    slot.Scene.Background != BackgroundKind.Wallpaper)
                    return;
                foreach (KeyValuePair<string, string> kv in overrides)
                    if (!string.IsNullOrEmpty(kv.Key)) slot.Scene.WallpaperProps[kv.Key] = kv.Value ?? "";
                wpe = slot.Scene.Source as WallpaperFrameSource;
                mediaPath = slot.Scene.MediaPath;
                MarkSlotDirtyLocked(slot);
            }
            SignalLoopWake();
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
            ResetWallpaperProperties(ScreenKeys.FromLegacy(screen), defs);
        }

        public void ResetWallpaperProperties(string screenKey, List<WallpaperPropertyDef> defs)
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
                ScreenSlot slot;
                if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out slot)) return;
                slot.Scene.WallpaperProps.Clear();
                wpe = slot.Scene.Source as WallpaperFrameSource;
                MarkSlotDirtyLocked(slot);
            }
            SignalLoopWake();
            if (wpe != null && defaults.Count > 0)
                wpe.SetProperties(WallpaperCatalog.ConvertPropsToTypedMap(defaults, defs));
        }

        public void SetBackgroundKind(ScreenId screen, BackgroundKind kind)
        {
            SetBackgroundKind(ScreenKeys.FromLegacy(screen), kind);
        }

        public void SetBackgroundKind(string screenKey, BackgroundKind kind)
        {
            lock (_lock)
            {
                ScreenSlot slot;
                if (string.IsNullOrEmpty(screenKey) || !_slots.TryGetValue(screenKey, out slot)) return;
                if (kind == BackgroundKind.None || kind == BackgroundKind.Color || kind == BackgroundKind.Dashboard)
                {
                    ReplaceSourceLocked(slot.Scene, null);
                    slot.Scene.MediaBytes = null;
                    slot.Scene.MediaBlobRef = "";
                    slot.Scene.MediaName = "";
                    slot.Scene.MediaPath = "";
                    slot.Scene.WallpaperType = "";
                    slot.Scene.WallpaperProps.Clear();
                }
                slot.Scene.Background = kind;
                MarkSlotDirtyLocked(slot);
            }
            SignalLoopWake();
            SignalSensorWake();
        }

        public void CopyScene(ScreenId from, ScreenId to)
        {
            CopyScene(ScreenKeys.FromLegacy(from), ScreenKeys.FromLegacy(to));
        }

        public void CopyScene(string fromKey, string toKey)
        {
            if (string.Equals(fromKey, toKey, StringComparison.OrdinalIgnoreCase)) return;
            SceneData data;
            lock (_lock) { data = ToData(GetSlotOrFallbackLocked(fromKey).Scene); }
            ApplyScene(toKey, data);
        }

        // ---- Profiles (100% compatible with existing last-session.xml) --------------

        public ProfileData Capture(bool targetValk, bool targetBoWei, bool targetThermal, ScreenId activeScreen)
        {
            lock (_lock)
            {
                var p = new ProfileData
                {
                    Valk = ToData(_slots[ScreenKeys.Valkyrie].Scene),
                    BoWei = ToData(_slots[ScreenKeys.BoWei].Scene),
                    Thermal = ToData(_slots[ScreenKeys.Thermalright].Scene),
                    TargetValk = targetValk,
                    TargetBoWei = targetBoWei,
                    TargetThermal = targetThermal,
                    ActiveValk = activeScreen == ScreenId.Valkyrie,
                    ActiveScreen = (int)activeScreen,
                    ActiveScreenKey = string.IsNullOrEmpty(_previewScreenKey) ? ScreenKeys.FromLegacy(activeScreen) : _previewScreenKey,
                    Streaming = _streaming,
                    DynamicScreens = new List<ScreenProfileEntry>()
                };

                var capturedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    ScreenKeys.Valkyrie,
                    ScreenKeys.BoWei,
                    ScreenKeys.Thermalright
                };

                foreach (KeyValuePair<string, ScreenSlot> kv in _slots)
                {
                    if (!capturedKeys.Add(kv.Key)) continue;
                    p.DynamicScreens.Add(new ScreenProfileEntry
                    {
                        ScreenKey = kv.Key,
                        Target = kv.Value.Target,
                        Scene = ToData(kv.Value.Scene)
                    });
                }

                // Preserve saved profiles for dynamic screens not plugged in during this session.
                foreach (KeyValuePair<string, ScreenProfileEntry> kv in _pendingProfiles)
                {
                    if (!capturedKeys.Contains(kv.Key) && kv.Value != null)
                        p.DynamicScreens.Add(kv.Value);
                }

                return p;
            }
        }

        public void Apply(ProfileData p)
        {
            if (p == null) return;
            ApplyScene(ScreenKeys.Valkyrie, p.Valk, spawnWallpaper: p.TargetValk);
            if (p.BoWei != null) ApplyScene(ScreenKeys.BoWei, p.BoWei, spawnWallpaper: p.TargetBoWei);
            ApplyScene(ScreenKeys.Thermalright, p.Thermal, spawnWallpaper: p.TargetThermal);

            if (p.DynamicScreens == null) return;
            for (int i = 0; i < p.DynamicScreens.Count; i++)
            {
                ScreenProfileEntry entry = p.DynamicScreens[i];
                if (entry == null || string.IsNullOrEmpty(entry.ScreenKey)) continue;
                bool existsNow;
                lock (_lock)
                {
                    ScreenSlot slot;
                    existsNow = _slots.TryGetValue(entry.ScreenKey, out slot);
                    if (existsNow) slot.Target = entry.Target;
                    else _pendingProfiles[entry.ScreenKey] = entry;
                }
                if (existsNow) ApplyScene(entry.ScreenKey, entry.Scene, spawnWallpaper: entry.Target);
            }
        }

        private static SceneData ToData(LcdScene s)
        {
            string blobRef = "";
            byte[] inlineData = null;
            if (s.Background != BackgroundKind.Wallpaper && s.MediaBytes != null && s.MediaBytes.Length > 0)
            {
                if (string.IsNullOrEmpty(s.MediaBlobRef))
                {
                    string nameHint = !string.IsNullOrEmpty(s.MediaPath) ? s.MediaPath : s.MediaName;
                    s.MediaBlobRef = ProfileService.SaveMediaBlob(s.MediaBytes, nameHint);
                }
                if (!string.IsNullOrEmpty(s.MediaBlobRef))
                    blobRef = s.MediaBlobRef;
                else
                    inlineData = s.MediaBytes; // fallback if blob storage unavailable
            }

            var d = new SceneData
            {
                Background = (int)s.Background,
                MediaPath = s.MediaPath,
                MediaBlobRef = blobRef,
                MediaData = inlineData,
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
                    Kind = (int)o.Kind,
                    Text = o.Text,
                    X = o.X,
                    Y = o.Y,
                    Size = o.Size,
                    Rotation = o.Rotation,
                    ColorArgb = o.Color.ToArgb(),
                    ShowLabel = o.ShowLabel
                });
            return d;
        }

        private static byte[] ResolveSceneMediaBytes(SceneData d, BackgroundKind bg)
        {
            if (d == null || (bg != BackgroundKind.Image && bg != BackgroundKind.Gif)) return null;
            if (d.MediaData != null && d.MediaData.Length > 0) return d.MediaData;
            if (!string.IsNullOrEmpty(d.MediaBlobRef))
            {
                byte[] blob = ProfileService.LoadMediaBlob(d.MediaBlobRef);
                if (blob != null && blob.Length > 0) return blob;
            }
            if (!string.IsNullOrEmpty(d.MediaPath) && File.Exists(d.MediaPath))
            {
                try { return File.ReadAllBytes(d.MediaPath); } catch { }
            }
            return null;
        }

        private void ApplyScene(string screenKey, SceneData d, bool spawnWallpaper = true)
        {
            if (d == null || string.IsNullOrEmpty(screenKey)) return;
            BackgroundKind bg = (BackgroundKind)d.Background;
            FitMode fit = Enum.IsDefined(typeof(FitMode), d.Fit) ? (FitMode)d.Fit : FitMode.Fill;
            byte[] data = ResolveSceneMediaBytes(d, bg);
            string blobRef = d.MediaBlobRef ?? "";
            IBackgroundSource source = null;
            string mediaName = string.IsNullOrEmpty(d.MediaPath) ? "" : Path.GetFileName(d.MediaPath);
            string wallpaperType = d.WallpaperType ?? "";

            try
            {
                if (bg == BackgroundKind.Image && data != null && data.Length > 0)
                {
                    source = CreateStaticImageSource(data);
                }
                else if (bg == BackgroundKind.Gif && data != null && data.Length > 0)
                {
                    source = GifState.LoadBytes(data);
                }
                else if (bg == BackgroundKind.Wallpaper && !string.IsNullOrEmpty(d.MediaPath) && Directory.Exists(d.MediaPath))
                {
                    WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(d.MediaPath);
                    string rendererExe = ResolvedWallpaperRendererPath();
                    if (entry != null && !string.IsNullOrEmpty(rendererExe))
                    {
                        mediaName = entry.DisplayTitle;
                        wallpaperType = entry.Type ?? "scene";
                        if (spawnWallpaper)
                        {
                            int rw, rh, lw, lh;
                            EffectiveWallpaperSizes(screenKey, out rw, out rh, out lw, out lh);
                            int fps = EffectiveWallpaperFps(screenKey);
                            var propStrings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            if (d.WallpaperProps != null)
                            {
                                foreach (WallpaperPropEntry pe in d.WallpaperProps)
                                    if (pe != null && !string.IsNullOrEmpty(pe.Key)) propStrings[pe.Key] = pe.Value ?? "";
                            }
                            Dictionary<string, object> typedProps = WallpaperCatalog.ConvertPropsToTypedMap(propStrings, entry.Properties);
                            Dictionary<string, object> gpuPayload = SnapshotWallpaperGpuPayload();
                            AppLogger.Info("Engine", string.Format(
                                "ApplyScene[{0}]: Loading Wallpaper type='{1}' dir='{2}' size={3}x{4} logical={5}x{6} fps={7} fit={8} renderer='{9}'",
                                screenKey, entry.Type ?? "scene", entry.Directory, rw, rh, lw, lh, fps, fit, rendererExe));
                            source = new WallpaperFrameSource(screenKey, rendererExe, entry.Directory, ResolvedWallpaperAssetsDir(), rw, rh, fps, typedProps, gpuPayload, fit, lw, lh);
                        }
                    }
                    else
                    {
                        AppLogger.Warn("Engine", string.Format(
                            "ApplyScene[{0}]: Downgrading Wallpaper to None (entryNull={1}, rendererExe='{2}', dir='{3}')",
                            screenKey, entry == null, rendererExe ?? "", d.MediaPath ?? ""));
                        bg = BackgroundKind.None;
                    }
                }
                else if (bg == BackgroundKind.Image || bg == BackgroundKind.Gif || bg == BackgroundKind.Wallpaper)
                {
                    AppLogger.Warn("Engine", string.Format(
                        "ApplyScene[{0}]: Downgrading {1} to None (mediaPath='{2}', dirExists={3}, fileExists={4})",
                        screenKey, bg, d.MediaPath ?? "",
                        !string.IsNullOrEmpty(d.MediaPath) && Directory.Exists(d.MediaPath),
                        !string.IsNullOrEmpty(d.MediaPath) && File.Exists(d.MediaPath)));
                    bg = BackgroundKind.None;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Engine", string.Format(
                    "ApplyScene[{0}]: Exception while loading {1} ('{2}'), downgrading to None",
                    screenKey, bg, d.MediaPath ?? ""), ex);
                bg = BackgroundKind.None;
                source = null;
                data = null;
                blobRef = "";
            }

            SensorReading snapSensors = null;
            lock (_lock)
            {
                ScreenSlot slot;
                if (!_slots.TryGetValue(screenKey, out slot))
                {
                    if (source != null) source.Dispose();
                    return;
                }
                LcdScene s = slot.Scene;
                ReplaceSourceLocked(s, source);
                s.MediaBytes = data;
                s.MediaBlobRef = blobRef;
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
                s.Fit = fit;
                s.DashboardId = DashboardRenderer.NormalizeId(d.DashboardId);
                s.AccentColor = d.AccentColorArgb == 0 ? Color.FromArgb(94, 139, 255) : Color.FromArgb(d.AccentColorArgb);
                s.RoundMask = d.RoundMask;
                s.Overlays.Clear();
                if (d.Overlays != null)
                {
                    foreach (OverlayData od in d.Overlays)
                    {
                        s.Overlays.Add(new Overlay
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
                if (s.IsWebWallpaper() && _sensors != null && _sensors.Available)
                    snapSensors = _sensors;
                MarkSlotDirtyLocked(slot);
            }
            var wpeSource = source as WallpaperFrameSource;
            if (snapSensors != null && wpeSource != null)
                wpeSource.SetSensors(BuildSensorPayload(snapSensors));
            SignalLoopWake();
            SignalSensorWake();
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
                    if (modeChanged || (slot.ReadySeq == 0 && slot.ReadingSeq == 0))
                        slot.Dirty = true;
                }
            }
            if (changed)
            {
                SignalLoopWake();
                SignalSensorWake();
            }
        }

        public bool TryConsumePreview(ref long lastSeq, Action<byte[], int, int, int> consumer)
        {
            if (consumer == null) return false;
            lock (_previewConsumeLock)
            {
                byte[] buf;
                int w, h;
                long seq;
                lock (_previewLock)
                {
                    if (_previewReadySeq > _previewReadingSeq && _previewReady != null && _previewReadyWidth > 0 && _previewReadyHeight > 0)
                    {
                        byte[] tmpBuf = _previewReading;
                        int tmpW = _previewReadingWidth;
                        int tmpH = _previewReadingHeight;
                        long tmpSeq = _previewReadingSeq;

                        _previewReading = _previewReady;
                        _previewReadingWidth = _previewReadyWidth;
                        _previewReadingHeight = _previewReadyHeight;
                        _previewReadingSeq = _previewReadySeq;

                        _previewReady = tmpBuf;
                        _previewReadyWidth = tmpW;
                        _previewReadyHeight = tmpH;
                        _previewReadySeq = tmpSeq;
                    }

                    if (_previewReadingSeq == 0 || _previewReadingSeq == lastSeq ||
                        _previewReading == null || _previewReadingWidth <= 0 || _previewReadingHeight <= 0)
                    {
                        return false;
                    }

                    buf = _previewReading;
                    w = _previewReadingWidth;
                    h = _previewReadingHeight;
                    seq = _previewReadingSeq;
                }

                // Invoke WPF WriteableBitmap consumer OUTSIDE _previewLock so engine renders never stall.
                consumer(buf, w, h, w * 4);
                lastSeq = seq;
                return true;
            }
        }

        public bool TryConsumePreview(string screenKey, ref long lastSeq, Action<byte[], int, int, int> consumer)
        {
            if (string.IsNullOrWhiteSpace(screenKey) || consumer == null) return false;
            lock (_previewConsumeLock)
            {
                byte[] buf;
                int w, h;
                long seq;
                lock (_previewLock)
                {
                    PreviewSlot slot;
                    if (!_previewSlots.TryGetValue(screenKey, out slot))
                        return false;

                    if (slot.ReadySeq > slot.ReadingSeq && slot.Ready != null && slot.ReadyWidth > 0 && slot.ReadyHeight > 0)
                    {
                        byte[] tmpBuf = slot.Reading;
                        int tmpW = slot.ReadingWidth;
                        int tmpH = slot.ReadingHeight;
                        long tmpSeq = slot.ReadingSeq;

                        slot.Reading = slot.Ready;
                        slot.ReadingWidth = slot.ReadyWidth;
                        slot.ReadingHeight = slot.ReadyHeight;
                        slot.ReadingSeq = slot.ReadySeq;

                        slot.Ready = tmpBuf;
                        slot.ReadyWidth = tmpW;
                        slot.ReadyHeight = tmpH;
                        slot.ReadySeq = tmpSeq;
                    }

                    if (slot.ReadingSeq == 0 || slot.ReadingSeq == lastSeq ||
                        slot.Reading == null || slot.ReadingWidth <= 0 || slot.ReadingHeight <= 0)
                    {
                        return false;
                    }

                    buf = slot.Reading;
                    w = slot.ReadingWidth;
                    h = slot.ReadingHeight;
                    seq = slot.ReadingSeq;
                }

                // Invoke consumer outside _previewLock so the render loop is never blocked by WPF WritePixels.
                consumer(buf, w, h, w * 4);
                lastSeq = seq;
                return true;
            }
        }

        internal void RenderVisiblePreviewsNowForTest()
        {
            long waitMs;
            bool anyFast;
            RenderVisiblePreviews(_engineClock.ElapsedMilliseconds, out waitMs, out anyFast);
        }

        private void TrimPreviewBuffers()
        {
            lock (_previewConsumeLock)
            {
                lock (_previewLock)
                {
                    _previewReady = null;
                    _previewWriting = null;
                    _previewReading = null;
                    _previewReadyWidth = 0;
                    _previewReadyHeight = 0;
                    _previewReadySeq = 0;
                    _previewReadingWidth = 0;
                    _previewReadingHeight = 0;
                    _previewReadingSeq = 0;
                    foreach (PreviewSlot slot in _previewSlots.Values)
                    {
                        slot.Ready = null;
                        slot.Writing = null;
                        slot.Reading = null;
                        slot.ReadyWidth = 0;
                        slot.ReadyHeight = 0;
                        slot.ReadySeq = 0;
                        slot.ReadingWidth = 0;
                        slot.ReadingHeight = 0;
                        slot.ReadingSeq = 0;
                        slot.Dirty = true;
                    }
                }
            }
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

        private bool IsKeyVisibleInPreviewLocked(string screenKey, bool isPoweredOn)
        {
            if (_visiblePreviewKeys.Count == 0)
                return string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase);
            if (!ContainsKey(_visiblePreviewKeys, screenKey)) return false;
            return isPoweredOn;
        }

        private bool IsKeyVisibleInPreview(string screenKey, bool isPoweredOn)
        {
            lock (_lock) { return IsKeyVisibleInPreviewLocked(screenKey, isPoweredOn); }
        }

        private void ComputePreviewTargetSize(int canvasW, int canvasH, out int w, out int h)
        {
            bool focused;
            int visCount;
            lock (_lock)
            {
                focused = _focusedPreviewMode;
                visCount = _visiblePreviewKeys.Count;
            }
            double maxEdge = focused ? 768.0 : (visCount <= 2 ? 540.0 : 360.0);
            double sc = Math.Min(1.0, Math.Min(maxEdge / Math.Max(1, canvasW), maxEdge / Math.Max(1, canvasH)));
            w = Math.Max(1, (int)Math.Round(canvasW * sc));
            h = Math.Max(1, (int)Math.Round(canvasH * sc));
        }

        private void PublishPreviewSlotWriting(PreviewSlot slot, int w, int h, long now, ulong sourceSeq, bool clearDirty)
        {
            lock (_previewLock)
            {
                byte[] swap = slot.Ready;
                slot.Ready = slot.Writing;
                slot.Writing = swap;
                slot.ReadyWidth = w;
                slot.ReadyHeight = h;
                slot.ReadySeq = Math.Max(slot.ReadySeq, slot.ReadingSeq) + 1;
                slot.LastRenderMs = now;
                if (clearDirty) slot.Dirty = false;
                if (sourceSeq != 0) slot.LastSourceSeq = sourceSeq;
            }
            NotifyPreviewFrameReady(slot.ScreenKey);
        }

        // Shares an already-rendered full-resolution BGRA frame directly into a matching-size preview slot
        // so streaming + preview don't double-render the exact same frame in a single engine tick.
        private void TryShareStreamedBgraWithPreview(string screenKey, byte[] bgra, int canvasW, int canvasH, long now, ulong sourceSeq, long renderedSceneVersion)
        {
            if (bgra == null) return;
            int pw, ph;
            ComputePreviewTargetSize(canvasW, canvasH, out pw, out ph);
            if (pw != canvasW || ph != canvasH) return;

            int bytes = pw * ph * 4;
            if (bgra.Length < bytes) return;

            PreviewSlot slot = GetOrCreatePreviewSlotLocked(screenKey);
            if (slot.Writing == null || slot.Writing.Length != bytes)
                slot.Writing = new byte[bytes];
            Buffer.BlockCopy(bgra, 0, slot.Writing, 0, bytes);

            bool sameVer;
            lock (_lock) { sameVer = Scene(screenKey).Version == renderedSceneVersion; }
            PublishPreviewSlotWriting(slot, pw, ph, now, sourceSeq, clearDirty: sameVer);
        }

        private void TryShareStreamedBitmapWithPreview(string screenKey, Bitmap bmp, int canvasW, int canvasH, long now, IBackgroundSource src, long renderedSceneVersion)
        {
            if (bmp == null) return;
            int pw, ph;
            ComputePreviewTargetSize(canvasW, canvasH, out pw, out ph);
            if (pw != canvasW || ph != canvasH) return;

            PreviewSlot slot = GetOrCreatePreviewSlotLocked(screenKey);
            BgraFromBitmap(bmp, ref slot.Writing);

            bool sameVer;
            lock (_lock) { sameVer = Scene(screenKey).Version == renderedSceneVersion; }
            PublishPreviewSlotWriting(slot, pw, ph, now, src != null ? src.FrameSequence : 0, clearDirty: sameVer);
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
                if (!GetTarget(key)) continue;

                LcdScene scene;
                BackgroundKind bg;
                IBackgroundSource src;
                bool hasOverlayTick;
                int interval;
                lock (_lock)
                {
                    scene = GetSlotOrFallbackLocked(key).Scene;
                    bg = scene.Background;
                    src = scene.Source;
                    hasOverlayTick = scene.HasTimeOrSensorOverlay();
                    if (bg == BackgroundKind.Gif || bg == BackgroundKind.Wallpaper)
                    {
                        interval = baseDynamicInterval;
                        if (bg == BackgroundKind.Wallpaper && fpsCap > 0)
                            interval = Math.Max(interval, 1000 / fpsCap);
                        anyFast = true;
                    }
                    else if (bg == BackgroundKind.Dashboard)
                    {
                        if (DashboardRenderer.IsAnimated(scene.DashboardId))
                        {
                            interval = Math.Max(baseDynamicInterval, 66);
                            anyFast = true;
                        }
                        else
                        {
                            interval = 1000;
                        }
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
                ulong lastSrcSeq;
                lock (_previewLock)
                {
                    isDirty = slot.Dirty;
                    lastRender = slot.LastRenderMs;
                    lastSrcSeq = slot.LastSourceSeq;
                }

                bool hasNewFrame = HasNewSourceFrame(src, lastSrcSeq, hasOverlayTick, now, lastRender);
                if (isDirty || (ShouldRefresh(now, lastRender, interval) && hasNewFrame))
                {
                    try
                    {
                        int canvasW, canvasH;
                        CanvasSize(key, out canvasW, out canvasH);
                        double sc = Math.Min(1.0, Math.Min(maxEdge / Math.Max(1, canvasW), maxEdge / Math.Max(1, canvasH)));
                        int w = Math.Max(1, (int)Math.Round(canvasW * sc));
                        int h = Math.Max(1, (int)Math.Round(canvasH * sc));

                        ulong directSeq = lastSrcSeq;
                        long capturedVer;
                        if (w == canvasW && h == canvasH && TryAcquireDirectWallpaperBgra(scene, w, h, ref slot.Writing, ref directSeq, out capturedVer))
                        {
                            bool sameVer;
                            lock (_lock) { sameVer = scene.Version == capturedVer; }
                            PublishPreviewSlotWriting(slot, w, h, now, directSeq, clearDirty: sameVer);
                            lastRender = now;
                        }
                        else
                        {
                            using (Bitmap bmp = RenderSceneObject(scene, w, h, out capturedVer))
                            {
                                BgraFromBitmap(bmp, ref slot.Writing);
                                bool sameVer;
                                lock (_lock) { sameVer = scene.Version == capturedVer; }
                                PublishPreviewSlotWriting(slot, w, h, now, src != null ? src.FrameSequence : 0, clearDirty: sameVer);
                            }
                            lastRender = now;
                        }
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

        private void RenderSinglePreview(string screenKey)
        {
            try
            {
                LcdScene scene = Scene(screenKey);
                int canvasW, canvasH;
                CanvasSize(screenKey, out canvasW, out canvasH);
                double sc = Math.Min(1.0, Math.Min(768.0 / Math.Max(1, canvasW), 768.0 / Math.Max(1, canvasH)));
                int w = Math.Max(1, (int)Math.Round(canvasW * sc));
                int h = Math.Max(1, (int)Math.Round(canvasH * sc));

                ulong directSeq = 0;
                long ver;
                if (w == canvasW && h == canvasH && TryAcquireDirectWallpaperBgra(scene, w, h, ref _previewWriting, ref directSeq, out ver))
                {
                    PublishSinglePreviewWriting(w, h, screenKey);
                    return;
                }

                using (Bitmap bmp = RenderSceneObject(scene, w, h, out ver))
                {
                    BgraFromBitmap(bmp, ref _previewWriting);
                    PublishSinglePreviewWriting(w, h, screenKey);
                }
            }
            catch { }
        }

        private void PublishSinglePreviewWriting(int w, int h, string screenKey)
        {
            lock (_previewLock)
            {
                byte[] swap = _previewReady;
                _previewReady = _previewWriting;
                _previewWriting = swap;
                _previewReadyWidth = w;
                _previewReadyHeight = h;
                _previewReadySeq++;
            }
            NotifyPreviewFrameReady(screenKey);
        }
    }
}
