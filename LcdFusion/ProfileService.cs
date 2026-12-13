using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using LcdFusion.Drivers;

namespace LcdFusion
{
    // Serializable scene snapshot. Public (XmlSerializer requires public types).
    public sealed class OverlayData
    {
        public int Kind;
        public string Text = "";
        public double X, Y, Size, Rotation;
        public int ColorArgb;
        public bool ShowLabel = true;
    }

    public sealed class WallpaperPropEntry
    {
        public string Key = "";
        public string Value = "";
    }

    public sealed class SceneData
    {
        public int Background;
        public string MediaPath = "";
        public string MediaBlobRef = ""; // content-addressed filename under %APPDATA%\LcdFusion\media\ (avoids multi-MB Base64 XML bloat)
        public byte[] MediaData;         // legacy inline bytes (still read for backward compatibility with older profile XMLs)
        public string WallpaperType = "";
        public List<WallpaperPropEntry> WallpaperProps = new List<WallpaperPropEntry>();
        public int BgColorArgb;
        public double Rotation;
        public bool FlipH;
        public double Scale = 1.0;
        public double ScaleX = 1.0;
        public double ScaleY = 1.0;
        public double PanX, PanY;
        public int Fit;
        public string DashboardId = "glacier-ring";
        public int AccentColorArgb;
        public bool RoundMask;
        public List<OverlayData> Overlays = new List<OverlayData>();
    }

    public sealed class ScreenProfileEntry
    {
        public string ScreenKey = "";
        public bool Target = true;
        public SceneData Scene = new SceneData();
    }

    public sealed class ScreenSettingEntry
    {
        public string ScreenKey = "";
        public int Rotation;
        public int Brightness = 100;
        public string PanelKey = "";
        public string ManualModelId = "";
        public bool RoundMask;
    }

    public sealed class ProfileData
    {
        public SceneData Valk = new SceneData();
        public SceneData BoWei;         // null in older profile files
        public SceneData Thermal = new SceneData();
        public bool TargetValk = true;
        public bool TargetBoWei;
        public bool TargetThermal;
        public bool ActiveValk = true;  // kept for backward compatibility with older profile files
        public int ActiveScreen = -1;   // -1 => derive from ActiveValk
        public string ActiveScreenKey = "";
        public bool Streaming = true;   // streaming is on by default / when not present in old files
        public List<ScreenProfileEntry> DynamicScreens = new List<ScreenProfileEntry>();

        public SceneData GetScene(string screenKey)
        {
            if (string.Equals(screenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase)) return Valk;
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) return BoWei;
            if (string.Equals(screenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase)) return Thermal;
            if (DynamicScreens != null)
            {
                for (int i = 0; i < DynamicScreens.Count; i++)
                    if (DynamicScreens[i] != null && string.Equals(DynamicScreens[i].ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                        return DynamicScreens[i].Scene;
            }
            return null;
        }

        public void SetScene(string screenKey, SceneData scene, bool target)
        {
            if (string.Equals(screenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase))
            {
                Valk = scene ?? new SceneData();
                TargetValk = target;
                return;
            }
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase))
            {
                BoWei = scene ?? new SceneData();
                TargetBoWei = target;
                return;
            }
            if (string.Equals(screenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase))
            {
                Thermal = scene ?? new SceneData();
                TargetThermal = target;
                return;
            }

            if (DynamicScreens == null) DynamicScreens = new List<ScreenProfileEntry>();
            for (int i = 0; i < DynamicScreens.Count; i++)
            {
                if (DynamicScreens[i] != null && string.Equals(DynamicScreens[i].ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                {
                    DynamicScreens[i].Scene = scene ?? new SceneData();
                    DynamicScreens[i].Target = target;
                    return;
                }
            }
            DynamicScreens.Add(new ScreenProfileEntry
            {
                ScreenKey = screenKey,
                Target = target,
                Scene = scene ?? new SceneData()
            });
        }

        public bool GetTarget(string screenKey, bool defaultValue = true)
        {
            if (string.Equals(screenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase)) return TargetValk;
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) return TargetBoWei;
            if (string.Equals(screenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase)) return TargetThermal;
            if (DynamicScreens != null)
            {
                for (int i = 0; i < DynamicScreens.Count; i++)
                    if (DynamicScreens[i] != null && string.Equals(DynamicScreens[i].ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                        return DynamicScreens[i].Target;
            }
            return defaultValue;
        }
    }

    public sealed class AppSettings
    {
        public string Lang = "";
        public string LastProfile = "";
        public string LastSeenVersion = "";
        public string ValkyriePanel = "auto";
        public string LastDetectedValkyriePanel = "";
        public int ValkyrieRotation = -1; // -1 = auto (90° for 360x960 landscape mount, 0° otherwise)
        public int BoWeiRotation;
        public int ThermalrightRotation;
        public int BoWeiBrightness = 100;
        public string WallpaperAssetsDir = "";
        public string WallpaperRendererPath = "";
        public string WallpaperGpu = "auto";      // "auto" or "pci:VVVV:DDDD:ORDINAL"
        public string ScreenOffBehavior = "run";  // "run" | "pause" | "stop"
        public int WallpaperMaxFps = 0;           // 0 = per-screen default; otherwise 10/15/20/24/30
        public int WallpaperRenderScale = 100;    // 100 / 75 / 60 / 50 (%)
        public bool PawnIoPromptDismissed;        // true once user declines the startup PawnIO install prompt
        public List<int> RecentColors = new List<int>();
        public List<string> RecentLocalFiles = new List<string>();
        public List<ScreenSettingEntry> ScreenSettings = new List<ScreenSettingEntry>();

        public void AddRecentLocalFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (RecentLocalFiles == null) RecentLocalFiles = new List<string>();
            RecentLocalFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            RecentLocalFiles.Insert(0, path);
            if (RecentLocalFiles.Count > 8)
                RecentLocalFiles.RemoveRange(8, RecentLocalFiles.Count - 8);
        }

        private ScreenSettingEntry FindScreenSetting(string screenKey)
        {
            if (ScreenSettings == null || string.IsNullOrEmpty(screenKey)) return null;
            for (int i = 0; i < ScreenSettings.Count; i++)
            {
                ScreenSettingEntry e = ScreenSettings[i];
                if (e != null && string.Equals(e.ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                    return e;
            }
            return null;
        }

        public bool GetRoundMask(string screenKey)
        {
            ScreenSettingEntry e = FindScreenSetting(screenKey);
            return e != null && e.RoundMask;
        }

        public void SetRoundMask(string screenKey, bool roundMask)
        {
            GetOrCreateScreenSetting(screenKey).RoundMask = roundMask;
        }

        public ScreenSettingEntry GetOrCreateScreenSetting(string screenKey)
        {
            if (ScreenSettings == null) ScreenSettings = new List<ScreenSettingEntry>();
            ScreenSettingEntry existing = FindScreenSetting(screenKey);
            if (existing != null) return existing;
            var entry = new ScreenSettingEntry { ScreenKey = screenKey };
            ScreenSettings.Add(entry);
            return entry;
        }

        public int GetRotation(string screenKey)
        {
            if (string.Equals(screenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase)) return ValkyrieRotation;
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) return BoWeiRotation;
            if (string.Equals(screenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase)) return ThermalrightRotation;
            ScreenSettingEntry e = FindScreenSetting(screenKey);
            return e != null ? e.Rotation : 0;
        }

        public void SetRotation(string screenKey, int degrees)
        {
            if (string.Equals(screenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase)) { ValkyrieRotation = degrees; return; }
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) { BoWeiRotation = degrees; return; }
            if (string.Equals(screenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase)) { ThermalrightRotation = degrees; return; }
            GetOrCreateScreenSetting(screenKey).Rotation = degrees;
        }

        public int GetBrightness(string screenKey)
        {
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) return BoWeiBrightness;
            ScreenSettingEntry e = FindScreenSetting(screenKey);
            return e != null ? e.Brightness : 100;
        }

        public void SetBrightness(string screenKey, int percent)
        {
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) { BoWeiBrightness = percent; return; }
            GetOrCreateScreenSetting(screenKey).Brightness = percent;
        }

        public AppSettings DeepCloneForSave()
        {
            var copy = new AppSettings
            {
                Lang = Lang ?? "",
                LastProfile = LastProfile ?? "",
                LastSeenVersion = LastSeenVersion ?? "",
                ValkyriePanel = ValkyriePanel ?? "auto",
                LastDetectedValkyriePanel = LastDetectedValkyriePanel ?? "",
                ValkyrieRotation = ValkyrieRotation,
                BoWeiRotation = BoWeiRotation,
                ThermalrightRotation = ThermalrightRotation,
                BoWeiBrightness = BoWeiBrightness,
                WallpaperAssetsDir = WallpaperAssetsDir ?? "",
                WallpaperRendererPath = WallpaperRendererPath ?? "",
                WallpaperGpu = WallpaperGpu ?? "auto",
                ScreenOffBehavior = ScreenOffBehavior ?? "run",
                WallpaperMaxFps = WallpaperMaxFps,
                WallpaperRenderScale = WallpaperRenderScale,
                PawnIoPromptDismissed = PawnIoPromptDismissed,
                RecentColors = RecentColors != null ? new List<int>(RecentColors) : new List<int>(),
                RecentLocalFiles = RecentLocalFiles != null ? new List<string>(RecentLocalFiles) : new List<string>(),
                ScreenSettings = new List<ScreenSettingEntry>()
            };
            if (ScreenSettings != null)
            {
                for (int i = 0; i < ScreenSettings.Count; i++)
                {
                    ScreenSettingEntry s = ScreenSettings[i];
                    if (s == null) continue;
                    copy.ScreenSettings.Add(new ScreenSettingEntry
                    {
                        ScreenKey = s.ScreenKey ?? "",
                        Rotation = s.Rotation,
                        Brightness = s.Brightness,
                        PanelKey = s.PanelKey ?? "",
                        ManualModelId = s.ManualModelId ?? "",
                        RoundMask = s.RoundMask
                    });
                }
            }
            return copy;
        }
    }

    internal static class ProfileService
    {
        private static readonly string Root =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LcdFusion");
        private static readonly string ProfilesDir = Path.Combine(Root, "profiles");
        private static readonly string MediaDir = Path.Combine(Root, "media");
        private static readonly string LastPath = Path.Combine(Root, "last-session.xml");
        private static readonly string SettingsPath = Path.Combine(Root, "settings.xml");

        private static readonly char[] InvalidFileChars = Path.GetInvalidFileNameChars();
        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private static readonly object IoLock = new object();
        private static readonly Lazy<XmlSerializer> ProfileSerializer = new Lazy<XmlSerializer>(() => new XmlSerializer(typeof(ProfileData)));
        private static readonly Lazy<XmlSerializer> SettingsSerializer = new Lazy<XmlSerializer>(() => new XmlSerializer(typeof(AppSettings)));
        private static volatile bool _dirsEnsured;

        private static void EnsureDirs()
        {
            if (_dirsEnsured) return;
            try
            {
                Directory.CreateDirectory(ProfilesDir);
                Directory.CreateDirectory(MediaDir);
                _dirsEnsured = true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("ProfileService", "EnsureDirs failed: " + ex.Message);
            }
        }

        private static XmlSerializer GetSerializer<T>()
        {
            if (typeof(T) == typeof(ProfileData)) return ProfileSerializer.Value;
            if (typeof(T) == typeof(AppSettings)) return SettingsSerializer.Value;
            return new XmlSerializer(typeof(T));
        }

        /// <summary>
        /// Stores an image/GIF binary in content-addressed storage under %APPDATA%\LcdFusion\media\&lt;sha256&gt;.&lt;ext&gt;
        /// so auto-save XML stays tiny (&lt; 10 KB instead of multi-MB Base64 blobs).
        /// </summary>
        public static string SaveMediaBlob(byte[] bytes, string fileNameOrExt)
        {
            EnsureDirs();
            return SaveMediaBlobInto(MediaDir, bytes, fileNameOrExt);
        }

        internal static string SaveMediaBlobInto(string dir, byte[] bytes, string fileNameOrExt)
        {
            if (string.IsNullOrWhiteSpace(dir) || bytes == null || bytes.Length == 0) return "";
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string ext = ".bin";
                if (!string.IsNullOrWhiteSpace(fileNameOrExt))
                {
                    string candidate = Path.GetExtension(fileNameOrExt);
                    if (!string.IsNullOrEmpty(candidate) && candidate.Length <= 8)
                    {
                        bool valid = true;
                        for (int i = 1; i < candidate.Length; i++)
                        {
                            if (!char.IsLetterOrDigit(candidate[i])) { valid = false; break; }
                        }
                        if (valid) ext = candidate.ToLowerInvariant();
                    }
                }

                string hashHex;
                using (var sha = SHA256.Create())
                {
                    byte[] digest = sha.ComputeHash(bytes);
                    var sb = new StringBuilder(digest.Length * 2);
                    for (int i = 0; i < digest.Length; i++)
                        sb.Append(digest[i].ToString("x2"));
                    hashHex = sb.ToString();
                }

                string blobName = hashHex + ext;
                string fullPath = Path.Combine(dir, blobName);
                if (!File.Exists(fullPath))
                {
                    string tmp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush(true);
                    }
                    try
                    {
                        File.Move(tmp, fullPath);
                    }
                    catch
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                        if (!File.Exists(fullPath)) return "";
                    }
                }
                return blobName;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("ProfileService", "SaveMediaBlob failed: " + ex.Message);
                return "";
            }
        }

        public static byte[] LoadMediaBlob(string blobRef)
        {
            return LoadMediaBlobFrom(MediaDir, blobRef);
        }

        internal static byte[] LoadMediaBlobFrom(string dir, string blobRef)
        {
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(blobRef)) return null;
            try
            {
                // Guard against path traversal: blobRef must be a flat filename inside dir.
                string name = Path.GetFileName(blobRef);
                if (!string.Equals(name, blobRef, StringComparison.Ordinal)) return null;
                string fullPath = Path.Combine(dir, name);
                if (!File.Exists(fullPath)) return null;
                return File.ReadAllBytes(fullPath);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("ProfileService", "LoadMediaBlob failed for " + blobRef + ": " + ex.Message);
                return null;
            }
        }

        public static int CleanupOrphanedMediaBlobs()
        {
            return CleanupOrphanedMediaBlobsIn(LastPath, ProfilesDir, MediaDir, TimeSpan.FromHours(1));
        }

        internal static int CleanupOrphanedMediaBlobsIn(string lastSessionPath, string profilesDir, string mediaDir, TimeSpan minAge)
        {
            if (string.IsNullOrWhiteSpace(mediaDir) || !Directory.Exists(mediaDir)) return 0;
            try
            {
                string[] mediaFiles = Directory.GetFiles(mediaDir);
                if (mediaFiles.Length == 0) return 0;

                var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // Collect referenced blobs from last-session and all saved profiles (+ .bak backups).
                // If any existing XML fails to parse, abort cleanup conservatively so no live blob is deleted.
                var xmlCandidates = new List<string>();
                if (!string.IsNullOrWhiteSpace(lastSessionPath))
                {
                    if (File.Exists(lastSessionPath)) xmlCandidates.Add(lastSessionPath);
                    if (File.Exists(lastSessionPath + ".bak")) xmlCandidates.Add(lastSessionPath + ".bak");
                }
                if (!string.IsNullOrWhiteSpace(profilesDir) && Directory.Exists(profilesDir))
                {
                    foreach (string f in Directory.GetFiles(profilesDir, "*.xml"))
                    {
                        xmlCandidates.Add(f);
                        if (File.Exists(f + ".bak")) xmlCandidates.Add(f + ".bak");
                    }
                }

                lock (IoLock)
                {
                    for (int i = 0; i < xmlCandidates.Count; i++)
                    {
                        ProfileData data = TryReadXmlSingle<ProfileData>(xmlCandidates[i]);
                        if (data == null)
                            return 0;
                        CollectBlobRefs(data, referenced);
                    }
                }

                DateTime cutoffUtc = DateTime.UtcNow - minAge;
                int deleted = 0;
                for (int i = 0; i < mediaFiles.Length; i++)
                {
                    string file = mediaFiles[i];
                    string name = Path.GetFileName(file);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (referenced.Contains(name)) continue;
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) <= cutoffUtc)
                        {
                            File.Delete(file);
                            deleted++;
                        }
                    }
                    catch { }
                }

                if (deleted > 0)
                    AppLogger.Info("ProfileService", "Cleaned up " + deleted + " orphaned media blob(s).");
                return deleted;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("ProfileService", "CleanupOrphanedMediaBlobs failed: " + ex.Message);
                return 0;
            }
        }

        private static void CollectBlobRefs(ProfileData data, HashSet<string> refs)
        {
            if (data == null) return;
            AddSceneBlobRef(data.Valk, refs);
            AddSceneBlobRef(data.BoWei, refs);
            AddSceneBlobRef(data.Thermal, refs);
            if (data.DynamicScreens != null)
            {
                for (int i = 0; i < data.DynamicScreens.Count; i++)
                {
                    ScreenProfileEntry e = data.DynamicScreens[i];
                    if (e != null) AddSceneBlobRef(e.Scene, refs);
                }
            }
        }

        private static void AddSceneBlobRef(SceneData scene, HashSet<string> refs)
        {
            if (scene == null || string.IsNullOrWhiteSpace(scene.MediaBlobRef)) return;
            string name = Path.GetFileName(scene.MediaBlobRef);
            if (!string.IsNullOrEmpty(name)) refs.Add(name);
        }

        public static string[] List()
        {
            try
            {
                EnsureDirs();
                List<string> names = new List<string>();
                foreach (string f in Directory.GetFiles(ProfilesDir, "*.xml"))
                    names.Add(Path.GetFileNameWithoutExtension(f));
                names.Sort(StringComparer.OrdinalIgnoreCase);
                return names.ToArray();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("ProfileService", "List profiles failed: " + ex.Message);
                return new string[0];
            }
        }

        public static bool Save(string name, ProfileData data)
        {
            EnsureDirs();
            return WriteXmlAtomic(Path.Combine(ProfilesDir, Safe(name) + ".xml"), data);
        }

        public static ProfileData Load(string name)
        {
            return ReadXmlWithFallback<ProfileData>(Path.Combine(ProfilesDir, Safe(name) + ".xml"));
        }

        public static bool Delete(string name)
        {
            lock (IoLock)
            {
                try
                {
                    string path = Path.Combine(ProfilesDir, Safe(name) + ".xml");
                    if (File.Exists(path)) File.Delete(path);
                    string bak = path + ".bak";
                    if (File.Exists(bak)) File.Delete(bak);
                    return true;
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("ProfileService", "Delete profile failed: " + ex.Message);
                    return false;
                }
            }
        }

        public static bool SaveLast(ProfileData data) { EnsureDirs(); return WriteXmlAtomic(LastPath, data); }
        public static ProfileData LoadLast() { return ReadXmlWithFallback<ProfileData>(LastPath); }

        public static bool SaveSettings(AppSettings s) { EnsureDirs(); return WriteXmlAtomic(SettingsPath, s); }
        public static AppSettings LoadSettings() { return ReadXmlWithFallback<AppSettings>(SettingsPath) ?? new AppSettings(); }

        internal static string Safe(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "profile";
            string s = name;
            for (int i = 0; i < InvalidFileChars.Length; i++)
                s = s.Replace(InvalidFileChars[i], '_');
            s = s.Trim().TrimEnd('.');
            if (string.IsNullOrEmpty(s)) return "profile";
            if (ReservedDeviceNames.Contains(s)) s = "_" + s;
            return s;
        }

        internal static bool WriteXmlAtomic<T>(string path, T obj)
        {
            if (string.IsNullOrEmpty(path) || obj == null) return false;
            lock (IoLock)
            {
                string dir = Path.GetDirectoryName(path);
                string tmpPath = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                string bakPath = path + ".bak";
                try
                {
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    XmlSerializer ser = GetSerializer<T>();
                    using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        ser.Serialize(fs, obj);
                        fs.Flush(true);
                    }

                    if (File.Exists(path))
                    {
                        try
                        {
                            File.Replace(tmpPath, path, bakPath, ignoreMetadataErrors: true);
                        }
                        catch
                        {
                            // Fallback on filesystems/volumes where File.Replace fails across locks.
                            try { File.Copy(path, bakPath, overwrite: true); } catch { }
                            File.Copy(tmpPath, path, overwrite: true);
                            try { File.Delete(tmpPath); } catch { }
                        }
                    }
                    else
                    {
                        File.Move(tmpPath, path);
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    AppLogger.Error("ProfileService", "Atomic XML write failed for " + path, ex);
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                    return false;
                }
            }
        }

        internal static T ReadXmlWithFallback<T>(string path) where T : class
        {
            if (string.IsNullOrEmpty(path)) return null;
            lock (IoLock)
            {
                T primary = TryReadXmlSingle<T>(path);
                if (primary != null) return primary;

                string bakPath = path + ".bak";
                if (File.Exists(bakPath))
                {
                    T backup = TryReadXmlSingle<T>(bakPath);
                    if (backup != null)
                    {
                        AppLogger.Warn("ProfileService", "Recovered " + Path.GetFileName(path) + " from .bak backup.");
                        return backup;
                    }
                }
                return null;
            }
        }

        private static T TryReadXmlSingle<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                XmlSerializer ser = GetSerializer<T>();
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var xr = XmlReader.Create(fs, settings))
                {
                    return (T)ser.Deserialize(xr);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("ProfileService", "Failed to read XML " + path + ": " + ex.Message);
                return null;
            }
        }
    }
}
