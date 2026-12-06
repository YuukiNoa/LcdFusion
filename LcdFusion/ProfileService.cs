using System;
using System.Collections.Generic;
using System.IO;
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
        public byte[] MediaData;   // embedded image/GIF bytes so profiles are self-contained (null for Wallpaper)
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
                    if (string.Equals(DynamicScreens[i].ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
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
                if (string.Equals(DynamicScreens[i].ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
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
                    if (string.Equals(DynamicScreens[i].ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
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

        public bool GetRoundMask(string screenKey)
        {
            return GetOrCreateScreenSetting(screenKey).RoundMask;
        }

        public void SetRoundMask(string screenKey, bool roundMask)
        {
            GetOrCreateScreenSetting(screenKey).RoundMask = roundMask;
        }

        public ScreenSettingEntry GetOrCreateScreenSetting(string screenKey)
        {
            if (ScreenSettings == null) ScreenSettings = new List<ScreenSettingEntry>();
            for (int i = 0; i < ScreenSettings.Count; i++)
                if (string.Equals(ScreenSettings[i].ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                    return ScreenSettings[i];
            var entry = new ScreenSettingEntry { ScreenKey = screenKey };
            ScreenSettings.Add(entry);
            return entry;
        }

        public int GetRotation(string screenKey)
        {
            if (string.Equals(screenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase)) return ValkyrieRotation;
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) return BoWeiRotation;
            if (string.Equals(screenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase)) return ThermalrightRotation;
            return GetOrCreateScreenSetting(screenKey).Rotation;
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
            return GetOrCreateScreenSetting(screenKey).Brightness;
        }

        public void SetBrightness(string screenKey, int percent)
        {
            if (string.Equals(screenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase)) { BoWeiBrightness = percent; return; }
            GetOrCreateScreenSetting(screenKey).Brightness = percent;
        }
    }

    internal static class ProfileService
    {
        private static readonly string Root =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LcdFusion");
        private static readonly string ProfilesDir = Path.Combine(Root, "profiles");
        private static readonly string LastPath = Path.Combine(Root, "last-session.xml");
        private static readonly string SettingsPath = Path.Combine(Root, "settings.xml");

        private static void EnsureDirs()
        {
            try { Directory.CreateDirectory(ProfilesDir); } catch { }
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
            catch { return new string[0]; }
        }

        public static void Save(string name, ProfileData data)
        {
            EnsureDirs();
            WriteXml(Path.Combine(ProfilesDir, Safe(name) + ".xml"), data);
        }

        public static ProfileData Load(string name)
        {
            return ReadXml<ProfileData>(Path.Combine(ProfilesDir, Safe(name) + ".xml"));
        }

        public static void Delete(string name)
        {
            try { File.Delete(Path.Combine(ProfilesDir, Safe(name) + ".xml")); } catch { }
        }

        public static void SaveLast(ProfileData data) { EnsureDirs(); WriteXml(LastPath, data); }
        public static ProfileData LoadLast() { return ReadXml<ProfileData>(LastPath); }

        public static void SaveSettings(AppSettings s) { EnsureDirs(); WriteXml(SettingsPath, s); }
        public static AppSettings LoadSettings() { return ReadXml<AppSettings>(SettingsPath) ?? new AppSettings(); }

        private static string Safe(string name)
        {
            if (string.IsNullOrEmpty(name)) return "profilo";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Trim();
        }

        private static void WriteXml<T>(string path, T obj)
        {
            try
            {
                XmlSerializer ser = new XmlSerializer(typeof(T));
                using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
                    ser.Serialize(fs, obj);
            }
            catch { }
        }

        private static T ReadXml<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                XmlSerializer ser = new XmlSerializer(typeof(T));
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read))
                    return (T)ser.Deserialize(fs);
            }
            catch { return null; }
        }
    }
}
