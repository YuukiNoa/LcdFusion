using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LcdFusion
{
    internal sealed class WallpaperPropertyOption
    {
        public string Label = "";
        public string Value = "";
    }

    internal sealed class WallpaperPropertyDef
    {
        public string Key = "";
        public string Label = "";
        public string Type = ""; // slider | bool | color | combo | textinput
        public string DefaultValue = "";
        public double Min;
        public double Max = 1.0;
        public double Step = 1.0;
        public bool Fraction;
        public int Precision;
        public int Order;
        public readonly List<WallpaperPropertyOption> Options = new List<WallpaperPropertyOption>();

        public double SnapValue(double val)
        {
            double clamped = Math.Max(Min, Math.Min(Max, val));
            if (Step > 0)
            {
                double steps = Math.Round((clamped - Min) / Step, MidpointRounding.AwayFromZero);
                clamped = Math.Max(Min, Math.Min(Max, Min + steps * Step));
            }
            return Math.Round(clamped, Math.Max(0, Math.Min(4, Precision)), MidpointRounding.AwayFromZero);
        }

        public string FormatValue(double val)
        {
            double v = SnapValue(val);
            if (!Fraction || Precision <= 0)
                return ((int)Math.Round(v, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
            string fmt = Precision == 1 ? "0.#" : (Precision == 2 ? "0.##" : (Precision == 3 ? "0.###" : "0.####"));
            return v.ToString(fmt, CultureInfo.InvariantCulture);
        }
    }

    internal sealed class WallpaperEntry
    {
        public string Directory = "";
        public string Id = "";
        public string Title = "";
        public string Type = "scene";
        public string File = "";
        public string PreviewPath = "";
        public readonly List<WallpaperPropertyDef> Properties = new List<WallpaperPropertyDef>();

        public string DisplayTitle
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Title)) return Title;
                if (!string.IsNullOrWhiteSpace(Id)) return Id;
                return Path.GetFileName(Directory) ?? Directory;
            }
        }
    }

    // Discovers Steam libraries, Wallpaper Engine shared assets, workshop items, and the external renderer binary.
    internal static class WallpaperCatalog
    {
        public const string WorkshopAppId = "431960";

        private static readonly Regex VdfPathRegex =
            new Regex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex HtmlTagRegex =
            new Regex("<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex MultiSpaceRegex =
            new Regex(@"\s{2,}", RegexOptions.Compiled);

        private static readonly object DiscoveryCacheLock = new object();
        private static string _cachedSteamPath;
        private static List<string> _cachedSteamRoots;
        private static string _cachedAutoAssetsDir;
        private static string _cachedAutoRendererExe;

        private sealed class CachedWallpaperEntry
        {
            public long ProjectJsonTicks;
            public WallpaperEntry Entry;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CachedWallpaperEntry> EntryCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, CachedWallpaperEntry>(StringComparer.OrdinalIgnoreCase);

        private static readonly JsonDocumentOptions ProjectJsonOptions = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static void InvalidateDiscoveryCache()
        {
            lock (DiscoveryCacheLock)
            {
                _cachedSteamPath = null;
                _cachedSteamRoots = null;
                _cachedAutoAssetsDir = null;
                _cachedAutoRendererExe = null;
            }
            EntryCache.Clear();
        }

        public static string DetectSteamPath()
        {
            lock (DiscoveryCacheLock)
            {
                if (_cachedSteamPath != null) return _cachedSteamPath;
            }

            string found = "";
            string[] candidates =
            {
                ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamExe"),
                ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath")
            };

            foreach (string raw in candidates)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string normalized = raw.Replace('/', '\\').Trim();
                if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    normalized = Path.GetDirectoryName(normalized);
                if (!string.IsNullOrEmpty(normalized) && Directory.Exists(normalized))
                {
                    found = normalized;
                    break;
                }
            }

            lock (DiscoveryCacheLock) { _cachedSteamPath = found; }
            return found;
        }

        public static List<string> DetectSteamLibraryRoots()
        {
            lock (DiscoveryCacheLock)
            {
                if (_cachedSteamRoots != null) return new List<string>(_cachedSteamRoots);
            }

            var roots = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string steamPath = DetectSteamPath();
            if (!string.IsNullOrEmpty(steamPath))
            {
                AddUniqueDir(roots, seen, steamPath);

                string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdfPath))
                {
                    try
                    {
                        string text = File.ReadAllText(vdfPath);
                        foreach (Match m in VdfPathRegex.Matches(text))
                        {
                            string lib = m.Groups[1].Value.Replace(@"\\", @"\").Replace('/', '\\').Trim();
                            AddUniqueDir(roots, seen, lib);
                        }
                    }
                    catch { }
                }
            }

            lock (DiscoveryCacheLock) { _cachedSteamRoots = new List<string>(roots); }
            return roots;
        }

        public static string DetectWallpaperEngineAssetsDir(string configuredDir = null)
        {
            if (!string.IsNullOrWhiteSpace(configuredDir) && Directory.Exists(configuredDir))
                return configuredDir.Trim();

            lock (DiscoveryCacheLock)
            {
                if (_cachedAutoAssetsDir != null && (_cachedAutoAssetsDir.Length == 0 || Directory.Exists(_cachedAutoAssetsDir)))
                    return _cachedAutoAssetsDir;
            }

            string found = "";
            foreach (string root in DetectSteamLibraryRoots())
            {
                string assets = Path.Combine(root, "steamapps", "common", "wallpaper_engine", "assets");
                if (Directory.Exists(assets)) { found = assets; break; }
            }

            lock (DiscoveryCacheLock) { _cachedAutoAssetsDir = found; }
            return found;
        }

        public static string ResolveRendererExecutable(string configuredPath = null)
        {
            if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
                return configuredPath.Trim();

            lock (DiscoveryCacheLock)
            {
                if (!string.IsNullOrEmpty(_cachedAutoRendererExe) && File.Exists(_cachedAutoRendererExe))
                    return _cachedAutoRendererExe;
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory ?? "";
            string[] candidates =
            {
                Path.Combine(baseDir, "renderer", "wpe-renderer.exe"),
                Path.Combine(baseDir, "wpe-renderer.exe"),
                // Dev-tree fallback to the built mock renderer
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "tools", "wpe-renderer-mock", "bin", "Debug", "wpe-renderer.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "tools", "wpe-renderer-mock", "bin", "Release", "wpe-renderer.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "tools", "wpe-renderer-mock", "bin", "Debug", "wpe-renderer.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "tools", "wpe-renderer-mock", "bin", "Release", "wpe-renderer.exe")),
            };

            string found = "";
            foreach (string path in candidates)
            {
                try
                {
                    if (!string.IsNullOrEmpty(path) && File.Exists(path)) { found = path; break; }
                }
                catch { }
            }

            lock (DiscoveryCacheLock) { _cachedAutoRendererExe = found; }
            return found;
        }

        public static List<WallpaperEntry> DiscoverWorkshopWallpapers()
        {
            var results = new List<WallpaperEntry>();
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string root in DetectSteamLibraryRoots())
            {
                string[] scanRoots =
                {
                    Path.Combine(root, "steamapps", "workshop", "content", WorkshopAppId),
                    Path.Combine(root, "steamapps", "common", "wallpaper_engine", "projects", "myprojects")
                };

                foreach (string scanRoot in scanRoots)
                {
                    if (!Directory.Exists(scanRoot)) continue;

                    string[] dirs;
                    try { dirs = Directory.GetDirectories(scanRoot); }
                    catch { continue; }

                    foreach (string dir in dirs)
                    {
                        if (!seenDirs.Add(dir)) continue;
                        WallpaperEntry entry = TryLoadWallpaperDir(dir);
                        if (entry != null) results.Add(entry);
                    }
                }
            }

            results.Sort((a, b) => string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase));
            return results;
        }

        public static WallpaperEntry TryLoadWallpaperDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;

            string projectJson = Path.Combine(dir, "project.json");
            bool hasProjectJson = File.Exists(projectJson);
            long mtimeTicks = 0;
            if (hasProjectJson)
            {
                try { mtimeTicks = File.GetLastWriteTimeUtc(projectJson).Ticks; } catch { }
            }

            CachedWallpaperEntry cached;
            if (EntryCache.TryGetValue(dir, out cached) && cached.ProjectJsonTicks == mtimeTicks)
                return cached.Entry;

            var entry = new WallpaperEntry
            {
                Directory = dir,
                Id = Path.GetFileName(dir.TrimEnd('\\', '/')) ?? "",
                Title = Path.GetFileName(dir.TrimEnd('\\', '/')) ?? "",
                Type = "scene"
            };

            if (hasProjectJson)
            {
                try
                {
                    string json = File.ReadAllText(projectJson);
                    using (JsonDocument doc = JsonDocument.Parse(json, ProjectJsonOptions))
                    {
                        JsonElement root = doc.RootElement;
                        if (root.ValueKind == JsonValueKind.Object)
                        {
                            string title = ReadJsonString(root, "title");
                            string type = ReadJsonString(root, "type");
                            string file = ReadJsonString(root, "file");
                            string preview = ReadJsonString(root, "preview");

                            if (!string.IsNullOrWhiteSpace(title)) entry.Title = title.Trim();
                            if (!string.IsNullOrWhiteSpace(type)) entry.Type = type.Trim().ToLowerInvariant();
                            if (!string.IsNullOrWhiteSpace(file)) entry.File = file.Trim();
                            if (!string.IsNullOrWhiteSpace(preview))
                            {
                                try
                                {
                                    string baseFull = Path.GetFullPath(dir).TrimEnd('\\', '/') + "\\";
                                    string candidate = Path.GetFullPath(Path.Combine(dir, preview.Replace('/', '\\')));
                                    if (candidate.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                                        entry.PreviewPath = candidate;
                                }
                                catch { }
                            }
                            ParseGeneralProperties(root, entry.Properties);
                        }
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(entry.PreviewPath))
            {
                string[] previewFallbacks = { "preview.jpg", "preview.png", "preview.gif", "preview.jpeg" };
                foreach (string name in previewFallbacks)
                {
                    string candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate))
                    {
                        entry.PreviewPath = candidate;
                        break;
                    }
                }
            }

            if (EntryCache.Count >= 512) EntryCache.Clear();
            EntryCache[dir] = new CachedWallpaperEntry { ProjectJsonTicks = mtimeTicks, Entry = entry };
            return entry;
        }

        private static void ParseGeneralProperties(JsonElement root, List<WallpaperPropertyDef> dest)
        {
            if (root.ValueKind != JsonValueKind.Object || dest == null) return;
            JsonElement gen;
            if (!TryGetPropertyIgnoreCase(root, "general", out gen) || gen.ValueKind != JsonValueKind.Object) return;

            JsonElement props;
            if (!TryGetPropertyIgnoreCase(gen, "properties", out props) || props.ValueKind != JsonValueKind.Object) return;

            int fallbackOrder = 1000;
            foreach (JsonProperty kv in props.EnumerateObject())
            {
                JsonElement p = kv.Value;
                if (p.ValueKind != JsonValueKind.Object) continue;

                string type = ReadJsonString(p, "type").Trim().ToLowerInvariant();
                if (type != "slider" && type != "bool" && type != "color" && type != "combo" && type != "textinput")
                    continue;

                string rawText = ReadJsonString(p, "text");
                string cleanLabel = StripHtml(rawText);
                if (string.IsNullOrWhiteSpace(cleanLabel)) cleanLabel = kv.Name;

                var def = new WallpaperPropertyDef
                {
                    Key = kv.Name,
                    Label = cleanLabel,
                    Type = type,
                    DefaultValue = ReadJsonScalar(p, "value"),
                    Order = (int)Math.Round(ReadJsonDouble(p, "order", fallbackOrder++))
                };

                if (type == "slider")
                {
                    def.Min = ReadJsonDouble(p, "min", 0.0);
                    def.Max = ReadJsonDouble(p, "max", 1.0);
                    if (def.Max <= def.Min) def.Max = def.Min + 1.0;

                    bool fracVal;
                    bool hasFraction = TryReadJsonBool(p, "fraction", out fracVal);
                    double rawPrecision = ReadJsonDouble(p, "precision", double.NaN);
                    double rawStep = ReadJsonDouble(p, "step", 0.0);

                    // Match Wallpaper Engine project.json slider schema:
                    // integer by default unless "fraction": true (or fractional step/bounds/default).
                    bool isFraction = hasFraction && fracVal;
                    if (!hasFraction)
                    {
                        if ((rawStep > 0 && rawStep < 1.0) ||
                            Math.Abs(def.Min - Math.Round(def.Min)) > 1e-6 ||
                            Math.Abs(def.Max - Math.Round(def.Max)) > 1e-6)
                        {
                            isFraction = true;
                        }
                        else
                        {
                            double defNum;
                            if (double.TryParse(def.DefaultValue, NumberStyles.Float, CultureInfo.InvariantCulture, out defNum) &&
                                Math.Abs(defNum - Math.Round(defNum)) > 1e-6)
                            {
                                isFraction = true;
                            }
                        }
                    }

                    def.Fraction = isFraction;
                    if (!isFraction)
                    {
                        def.Precision = 0;
                        def.Step = rawStep >= 1.0 ? Math.Round(rawStep) : 1.0;
                    }
                    else
                    {
                        int prec = !double.IsNaN(rawPrecision) ? (int)Math.Round(rawPrecision) : 2;
                        if (prec < 1) prec = 1;
                        if (prec > 3) prec = 3;
                        def.Precision = prec;
                        def.Step = rawStep > 0 ? rawStep : Math.Pow(10.0, -prec);
                    }
                }
                else if (type == "combo")
                {
                    JsonElement optsEl;
                    if (TryGetPropertyIgnoreCase(p, "options", out optsEl) && optsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item in optsEl.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            string ol = StripHtml(ReadJsonString(item, "label"));
                            string ov = ReadJsonScalar(item, "value");
                            if (string.IsNullOrWhiteSpace(ol)) ol = ov;
                            def.Options.Add(new WallpaperPropertyOption { Label = ol, Value = ov });
                        }
                    }
                }

                dest.Add(def);
            }

            dest.Sort((a, b) =>
            {
                int c = a.Order.CompareTo(b.Order);
                return c != 0 ? c : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
            });
        }

        public static Dictionary<string, object> ConvertPropsToTypedMap(
            Dictionary<string, string> stringProps,
            List<WallpaperPropertyDef> defs)
        {
            var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (stringProps == null || stringProps.Count == 0) return result;

            var defMap = new Dictionary<string, WallpaperPropertyDef>(StringComparer.OrdinalIgnoreCase);
            if (defs != null)
            {
                foreach (WallpaperPropertyDef d in defs)
                    if (!string.IsNullOrEmpty(d.Key)) defMap[d.Key] = d;
            }

            foreach (KeyValuePair<string, string> kv in stringProps)
            {
                if (string.IsNullOrEmpty(kv.Key)) continue;
                WallpaperPropertyDef def;
                if (defMap.TryGetValue(kv.Key, out def))
                {
                    if (def.Type == "bool")
                    {
                        bool b;
                        if (bool.TryParse(kv.Value, out b)) { result[kv.Key] = b; continue; }
                        if (kv.Value == "1") { result[kv.Key] = true; continue; }
                        if (kv.Value == "0") { result[kv.Key] = false; continue; }
                    }
                    else if (def.Type == "slider")
                    {
                        double d;
                        if (double.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                        {
                            double snapped = def.SnapValue(d);
                            result[kv.Key] = (!def.Fraction || def.Precision <= 0)
                                ? (object)(int)Math.Round(snapped, MidpointRounding.AwayFromZero)
                                : snapped;
                            continue;
                        }
                    }
                }
                result[kv.Key] = kv.Value ?? "";
            }
            return result;
        }

        private static string StripHtml(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = HtmlTagRegex.Replace(raw, " ").Trim();
            return MultiSpaceRegex.Replace(s, " ");
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement obj, string key, out JsonElement val)
        {
            if (obj.ValueKind != JsonValueKind.Object)
            {
                val = default;
                return false;
            }
            if (obj.TryGetProperty(key, out val))
                return true;
            foreach (JsonProperty prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    val = prop.Value;
                    return true;
                }
            }
            val = default;
            return false;
        }

        private static string ReadJsonScalar(JsonElement obj, string key)
        {
            JsonElement val;
            if (!TryGetPropertyIgnoreCase(obj, key, out val)) return "";
            switch (val.ValueKind)
            {
                case JsonValueKind.String: return val.GetString() ?? "";
                case JsonValueKind.True: return "true";
                case JsonValueKind.False: return "false";
                case JsonValueKind.Number: return val.GetRawText();
                default: return "";
            }
        }

        private static bool TryReadJsonBool(JsonElement obj, string key, out bool result)
        {
            JsonElement val;
            if (TryGetPropertyIgnoreCase(obj, key, out val))
            {
                if (val.ValueKind == JsonValueKind.True) { result = true; return true; }
                if (val.ValueKind == JsonValueKind.False) { result = false; return true; }
                if (val.ValueKind == JsonValueKind.Number)
                {
                    int iv;
                    if (val.TryGetInt32(out iv))
                    {
                        if (iv == 1) { result = true; return true; }
                        if (iv == 0) { result = false; return true; }
                    }
                }
                else if (val.ValueKind == JsonValueKind.String)
                {
                    string s = val.GetString();
                    if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1") { result = true; return true; }
                    if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) || s == "0") { result = false; return true; }
                }
            }
            result = false;
            return false;
        }

        private static double ReadJsonDouble(JsonElement obj, string key, double fallback)
        {
            JsonElement val;
            if (!TryGetPropertyIgnoreCase(obj, key, out val)) return fallback;
            if (val.ValueKind == JsonValueKind.Number)
            {
                double d;
                if (val.TryGetDouble(out d)) return d;
            }
            else if (val.ValueKind == JsonValueKind.String)
            {
                double d;
                if (double.TryParse(val.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    return d;
            }
            return fallback;
        }

        private static string ReadJsonString(JsonElement obj, string key)
        {
            JsonElement val;
            if (!TryGetPropertyIgnoreCase(obj, key, out val)) return "";
            switch (val.ValueKind)
            {
                case JsonValueKind.String: return val.GetString() ?? "";
                case JsonValueKind.True: return "true";
                case JsonValueKind.False: return "false";
                case JsonValueKind.Number: return val.GetRawText();
                default: return "";
            }
        }

        private static string ReadRegistryString(RegistryKey hive, string subKey, string valueName)
        {
            try
            {
                using (RegistryKey key = hive.OpenSubKey(subKey))
                    return key == null ? "" : Convert.ToString(key.GetValue(valueName) ?? "");
            }
            catch { return ""; }
        }

        private static void AddUniqueDir(List<string> list, HashSet<string> seen, string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                string full = Path.GetFullPath(dir);
                if (Directory.Exists(full) && seen.Add(full)) list.Add(full);
            }
            catch { }
        }
    }
}
