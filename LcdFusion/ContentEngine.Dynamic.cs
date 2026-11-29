using System;
using System.Collections.Generic;
using System.Drawing;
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
            public byte[] BgraBuf;
            public string LastError;
        }

        private readonly Dictionary<string, DynamicScreenSlot> _dynamicSlots =
            new Dictionary<string, DynamicScreenSlot>(StringComparer.OrdinalIgnoreCase);
        private string _previewScreenKey = ScreenKeys.Valkyrie;

        private static bool IsLegacyKey(string key)
        {
            ScreenId id;
            return ScreenKeys.TryToLegacy(key, out id);
        }

        public void SyncDynamicScreens(DeviceSnapshot snapshot, AppSettings settings)
        {
            if (snapshot == null || snapshot.Devices == null) return;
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

                        if (settings != null)
                        {
                            int br = settings.GetBrightness(dev.ScreenKey);
                            if (br > 0 && br <= 100)
                            {
                                try { driver.SetBrightness(br); } catch { }
                            }
                        }

                        PopulateDefaultOverlays(slot.Scene, driver.NativeWidth, driver.NativeHeight);
                        _dynamicSlots[dev.ScreenKey] = slot;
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
        }

        private static void PopulateDefaultOverlays(LcdScene scene, int w, int h)
        {
            if (scene.Overlays.Count > 0) return;
            if (w > h * 2)
            {
                scene.Overlays.Add(new Overlay { Kind = OverlayKind.CpuTemp, X = 0.22, Y = 0.50, Size = 0.36 });
                scene.Overlays.Add(new Overlay { Kind = OverlayKind.GpuTemp, X = 0.52, Y = 0.50, Size = 0.36 });
                scene.Overlays.Add(new Overlay { Kind = OverlayKind.Clock, X = 0.82, Y = 0.50, Size = 0.30, ShowLabel = false });
            }
            else if (h > w * 2)
            {
                scene.Overlays.Add(new Overlay { Kind = OverlayKind.CpuTemp, X = 0.50, Y = 0.25, Size = 0.08 });
                scene.Overlays.Add(new Overlay { Kind = OverlayKind.GpuTemp, X = 0.50, Y = 0.50, Size = 0.08 });
                scene.Overlays.Add(new Overlay { Kind = OverlayKind.Clock, X = 0.50, Y = 0.75, Size = 0.07, ShowLabel = false });
            }
            else
            {
                scene.Overlays.Add(new Overlay { Kind = OverlayKind.CpuTemp, X = 0.50, Y = 0.32, Size = 0.20 });
                scene.Overlays.Add(new Overlay { Kind = OverlayKind.GpuTemp, X = 0.50, Y = 0.68, Size = 0.20 });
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
                    if (legacy == ScreenId.Valkyrie) _targetValk = enabled;
                    else if (legacy == ScreenId.BoWei) _targetBoWei = enabled;
                    else _targetThermal = enabled;
                }
                if (!enabled)
                {
                    if (legacy == ScreenId.Valkyrie) ValkyrieDirectService.Stop();
                    else if (legacy == ScreenId.BoWei) BoWeiDirectService.Stop();
                    else ThermalrightDirectService.Stop();
                }
                else InvalidateScreen(legacy);
                return;
            }

            ILcdDriver stopDriver = null;
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (_dynamicSlots.TryGetValue(screenKey ?? "", out slot))
                {
                    slot.Target = enabled;
                    if (enabled) slot.Dirty = true;
                    else stopDriver = slot.Driver;
                }
            }
            if (stopDriver != null) { try { stopDriver.Stop(); } catch { } }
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
                lock (_lock) { _previewScreenKey = screenKey; }
                SetPreviewTarget(legacy);
                return;
            }
            lock (_lock)
            {
                _previewScreenKey = screenKey ?? ScreenKeys.Valkyrie;
                _dirtyPreview = true;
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
                return;
            }
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (_dynamicSlots.TryGetValue(screenKey ?? "", out slot))
                {
                    mutation(slot.Scene);
                    slot.Dirty = true;
                    if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                        _dirtyPreview = true;
                }
            }
            _sensorWake.Set();
        }

        private static StaticImageSource CreateStaticImageSource(byte[] bytes)
        {
            using (MemoryStream ms = new MemoryStream(bytes))
            using (Image tmp = Image.FromStream(ms))
                return new StaticImageSource(new Bitmap(tmp));
        }

        public void LoadImage(string screenKey, string path)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy)) { LoadImage(legacy, path); return; }
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                StaticImageSource source = CreateStaticImageSource(bytes);
                lock (_lock)
                {
                    DynamicScreenSlot slot;
                    if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot)) { source.Dispose(); return; }
                    ReplaceSourceLocked(slot.Scene, source);
                    slot.Scene.Background = BackgroundKind.Image;
                    slot.Scene.MediaName = Path.GetFileName(path);
                    slot.Scene.MediaPath = path;
                    slot.Scene.MediaBytes = bytes;
                    slot.Scene.Rotation = 0; slot.Scene.FlipH = false;
                    slot.Scene.Scale = 1.0; slot.Scene.ScaleX = 1.0; slot.Scene.ScaleY = 1.0;
                    slot.Scene.PanX = 0; slot.Scene.PanY = 0;
                    slot.Dirty = true;
                    if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase)) _dirtyPreview = true;
                }
            }
            catch (Exception ex) { Report(false, "Image error: " + ex.Message); }
        }

        public void LoadGif(string screenKey, string path)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy)) { LoadGif(legacy, path); return; }
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                GifState gif = GifState.LoadBytes(bytes);
                lock (_lock)
                {
                    DynamicScreenSlot slot;
                    if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot)) { gif.Dispose(); return; }
                    ReplaceSourceLocked(slot.Scene, gif);
                    slot.Scene.Background = BackgroundKind.Gif;
                    slot.Scene.MediaName = Path.GetFileName(path);
                    slot.Scene.MediaPath = path;
                    slot.Scene.MediaBytes = bytes;
                    slot.Scene.Rotation = 0; slot.Scene.FlipH = false;
                    slot.Scene.Scale = 1.0; slot.Scene.ScaleX = 1.0; slot.Scene.ScaleY = 1.0;
                    slot.Scene.PanX = 0; slot.Scene.PanY = 0;
                    slot.Dirty = true;
                    if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase)) _dirtyPreview = true;
                }
            }
            catch (Exception ex) { Report(false, "GIF error: " + ex.Message); }
        }

        public void SetBackgroundKind(string screenKey, BackgroundKind kind)
        {
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy)) { SetBackgroundKind(legacy, kind); return; }
            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot)) return;
                if (kind == BackgroundKind.None || kind == BackgroundKind.Color)
                    ReplaceSourceLocked(slot.Scene, null);
                slot.Scene.Background = kind;
                slot.Dirty = true;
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
            IBackgroundSource newSource = null;
            byte[] mediaBytes = d.MediaData;
            if (mediaBytes == null && !string.IsNullOrEmpty(d.MediaPath) && File.Exists(d.MediaPath))
            {
                try { mediaBytes = File.ReadAllBytes(d.MediaPath); } catch { }
            }
            try
            {
                if ((BackgroundKind)d.Background == BackgroundKind.Image && mediaBytes != null)
                    newSource = CreateStaticImageSource(mediaBytes);
                else if ((BackgroundKind)d.Background == BackgroundKind.Gif && mediaBytes != null)
                    newSource = GifState.LoadBytes(mediaBytes);
            }
            catch { newSource = null; }

            lock (_lock)
            {
                DynamicScreenSlot slot;
                if (!_dynamicSlots.TryGetValue(screenKey ?? "", out slot))
                {
                    if (newSource != null) newSource.Dispose();
                    return;
                }
                ReplaceSourceLocked(slot.Scene, newSource);
                slot.Scene.Background = (BackgroundKind)d.Background;
                slot.Scene.MediaPath = d.MediaPath ?? "";
                slot.Scene.MediaName = string.IsNullOrEmpty(d.MediaPath) ? "" : Path.GetFileName(d.MediaPath);
                slot.Scene.MediaBytes = mediaBytes;
                slot.Scene.BgColor = Color.FromArgb(d.BgColorArgb == 0 ? Color.FromArgb(11, 16, 32).ToArgb() : d.BgColorArgb);
                slot.Scene.Rotation = d.Rotation;
                slot.Scene.FlipH = d.FlipH;
                slot.Scene.Scale = d.Scale > 0 ? d.Scale : 1.0;
                slot.Scene.ScaleX = d.ScaleX > 0 ? d.ScaleX : 1.0;
                slot.Scene.ScaleY = d.ScaleY > 0 ? d.ScaleY : 1.0;
                slot.Scene.PanX = d.PanX;
                slot.Scene.PanY = d.PanY;
                slot.Scene.Fit = (FitMode)d.Fit;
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
                slot.Dirty = true;
                if (string.Equals(_previewScreenKey, screenKey, StringComparison.OrdinalIgnoreCase)) _dirtyPreview = true;
            }
        }

        private void CaptureDynamicLocked(ProfileData p)
        {
            if (p.DynamicScreens == null) p.DynamicScreens = new List<ScreenProfileEntry>();
            p.DynamicScreens.Clear();
            foreach (KeyValuePair<string, DynamicScreenSlot> kv in _dynamicSlots)
            {
                p.DynamicScreens.Add(new ScreenProfileEntry
                {
                    ScreenKey = kv.Key,
                    Target = kv.Value.Target,
                    Scene = ToData(kv.Value.Scene)
                });
            }
        }

        private void ApplyDynamic(ProfileData p)
        {
            if (p == null || p.DynamicScreens == null) return;
            for (int i = 0; i < p.DynamicScreens.Count; i++)
            {
                ScreenProfileEntry entry = p.DynamicScreens[i];
                if (entry == null || string.IsNullOrEmpty(entry.ScreenKey)) continue;
                lock (_lock)
                {
                    DynamicScreenSlot slot;
                    if (_dynamicSlots.TryGetValue(entry.ScreenKey, out slot))
                        slot.Target = entry.Target;
                }
                ApplyDynamicScene(entry.ScreenKey, entry.Scene);
            }
        }

        private void TickDynamicScreens(long now, int delta, bool streaming)
        {
            List<DynamicScreenSlot> snapshot = null;
            lock (_lock)
            {
                if (_dynamicSlots.Count == 0) return;
                snapshot = new List<DynamicScreenSlot>(_dynamicSlots.Values);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    if (snapshot[i].Scene.Source != null)
                        snapshot[i].Scene.Source.Advance(delta);
                }
            }

            if (!streaming) return;

            for (int i = 0; i < snapshot.Count; i++)
            {
                DynamicScreenSlot slot = snapshot[i];
                if (!slot.Target || slot.Driver == null) continue;

                int intervalMs = slot.Driver.Capabilities != null ? Math.Max(16, slot.Driver.Capabilities.StreamIntervalMs) : 40;
                if (slot.Scene.Background != BackgroundKind.Gif && slot.Scene.Background != BackgroundKind.Wallpaper)
                    intervalMs = slot.Scene.NeedsSensorData() ? 1000 : int.MaxValue;

                if (slot.Dirty || ShouldRefresh(now, slot.LastPushMs, intervalMs))
                {
                    PushDynamicSlot(slot);
                    slot.LastPushMs = now;
                    slot.Dirty = false;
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
    }
}
