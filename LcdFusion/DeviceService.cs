using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using LcdFusion.Drivers;

namespace LcdFusion
{
    internal sealed class DeviceInfo
    {
        public ScreenId Screen;
        public string ScreenKey = "";
        public string ProtocolId = "";
        public string Label = "";
        public string HardwareId = "";
        public string InstanceId = "";
        public string WindowsName = "";
        public string PortName = "";
        public string UsbSerial = "";
        public bool Present;
        public bool IsDynamic;
        public bool NeedsWinUsbBind;
        public bool IsExperimental;
        public uint ErrorCode;
        public DriverRegistration Registration;

        public bool IsHealthy
        {
            get { return Present && ErrorCode == 0; }
        }
    }

    internal sealed class DeviceSnapshot
    {
        public DeviceInfo Valkyrie;
        public DeviceInfo BoWei;
        public DeviceInfo Thermalright;
        public DeviceInfo[] Devices;
        public bool DescriptorFailure;
        public DateTime CheckedAt;

        public DeviceInfo Get(ScreenId screen)
        {
            return Get(ScreenKeys.FromLegacy(screen));
        }

        public DeviceInfo Get(string screenKey)
        {
            if (Devices != null && !string.IsNullOrEmpty(screenKey))
            {
                for (int i = 0; i < Devices.Length; i++)
                    if (string.Equals(Devices[i].ScreenKey, screenKey, StringComparison.OrdinalIgnoreCase))
                        return Devices[i];
            }
            ScreenId legacy;
            if (ScreenKeys.TryToLegacy(screenKey, out legacy))
            {
                switch (legacy)
                {
                    case ScreenId.BoWei: return BoWei;
                    case ScreenId.Thermalright: return Thermalright;
                    default: return Valkyrie;
                }
            }
            return null;
        }

        public List<DeviceInfo> GetDetected()
        {
            var list = new List<DeviceInfo>();
            if (Devices != null)
            {
                for (int i = 0; i < Devices.Length; i++)
                    if (Devices[i].Present) list.Add(Devices[i]);
            }
            return list;
        }

        public int HealthyCount
        {
            get
            {
                int count = 0;
                if (Devices != null)
                {
                    for (int i = 0; i < Devices.Length; i++)
                        if (Devices[i].IsHealthy) count++;
                }
                return count;
            }
        }
    }

    internal static class DeviceService
    {
        private static readonly Regex VidPidRegex = new Regex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ComPortRegex = new Regex(@"\((COM\d+)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly HashSet<ushort> KnownVids = BuildKnownVids();

        private static HashSet<ushort> BuildKnownVids()
        {
            var set = new HashSet<ushort>
            {
                // Turing rev.C awake USB gadget VIDs not listed as primary VID in ProductCatalog
                0x0525,
                0x1D6B
            };
            if (ProductCatalog.Products != null)
            {
                for (int i = 0; i < ProductCatalog.Products.Length; i++)
                {
                    if (ProductCatalog.Products[i].Vid != 0)
                        set.Add(ProductCatalog.Products[i].Vid);
                }
            }
            return set;
        }

        public static DeviceSnapshot Read()
        {
            DeviceRegistry.EnsureInitialized();

            var snapshot = new DeviceSnapshot();
            snapshot.CheckedAt = DateTime.Now;
            var rawCandidates = new List<DetectedHardwareCandidate>();

            if (!TryScanViaCfgMgr(snapshot, rawCandidates))
            {
                ScanViaWmiFallback(snapshot, rawCandidates);
            }

            List<DetectedHardwareCandidate> candidates = DeduplicateCompositeCandidates(rawCandidates);

            // Unified matching across all 19 registered ILcdDriverFactory implementations.
            List<DriverRegistration> regs = DeviceRegistry.MatchAll(candidates);
            var deviceList = new List<DeviceInfo>(regs.Count);
            for (int i = 0; i < regs.Count; i++)
            {
                DriverRegistration reg = regs[i];
                ScreenId builtInScreen;
                bool isBuiltInKey = ScreenKeys.TryToLegacy(reg.ScreenKey, out builtInScreen);

                var info = new DeviceInfo
                {
                    Screen = isBuiltInKey ? builtInScreen : ScreenId.Valkyrie,
                    ScreenKey = reg.ScreenKey,
                    ProtocolId = reg.ProtocolId ?? "",
                    Label = reg.Label ?? reg.ScreenKey,
                    HardwareId = reg.HardwareId ?? "",
                    InstanceId = reg.InstanceId ?? "",
                    WindowsName = reg.WindowsName ?? reg.Label ?? "",
                    PortName = reg.PortName ?? "",
                    UsbSerial = reg.UsbSerial ?? "",
                    Present = true,
                    IsDynamic = !isBuiltInKey,
                    NeedsWinUsbBind = reg.NeedsWinUsbBind,
                    IsExperimental = reg.IsExperimental,
                    ErrorCode = reg.ErrorCode,
                    Registration = reg
                };
                deviceList.Add(info);

                if (isBuiltInKey)
                {
                    switch (builtInScreen)
                    {
                        case ScreenId.Valkyrie: snapshot.Valkyrie = info; break;
                        case ScreenId.BoWei: snapshot.BoWei = info; break;
                        case ScreenId.Thermalright: snapshot.Thermalright = info; break;
                    }
                }
            }

            if (snapshot.Valkyrie == null)
                snapshot.Valkyrie = Empty(ScreenId.Valkyrie, ScreenKeys.Valkyrie, "valkyrie-hid-uyvy", "Valkyrie", "345F:9132");
            if (snapshot.BoWei == null)
                snapshot.BoWei = Empty(ScreenId.BoWei, ScreenKeys.BoWei, "bowei-winusb-rgb565", "BoWei", "374A:A005");
            if (snapshot.Thermalright == null)
                snapshot.Thermalright = Empty(ScreenId.Thermalright, ScreenKeys.Thermalright, "thermalright-trofeo-jpeg", "Thermalright", "0416:5408");

            snapshot.Devices = deviceList.ToArray();
            return snapshot;
        }

        private static bool TryScanViaCfgMgr(DeviceSnapshot snapshot, List<DetectedHardwareCandidate> rawCandidates)
        {
            try
            {
                string[] enumerators = { "USB", "HID" };
                for (int e = 0; e < enumerators.Length; e++)
                {
                    uint listLen;
                    uint cr = CM_Get_Device_ID_List_SizeW(out listLen, enumerators[e], CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT);
                    if (cr != 0)
                        return false;
                    if (listLen <= 1)
                        continue;

                    char[] buf = new char[listLen];
                    cr = CM_Get_Device_ID_ListW(enumerators[e], buf, listLen, CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT);
                    if (cr != 0)
                        return false;

                    int start = 0;
                    while (start < buf.Length && buf[start] != '\0')
                    {
                        int end = start;
                        while (end < buf.Length && buf[end] != '\0') end++;
                        string id = new string(buf, start, end - start);
                        start = end + 1;

                        if (string.IsNullOrEmpty(id)) continue;

                        if (Contains(id, "VID_0000&PID_0002"))
                        {
                            snapshot.DescriptorFailure = true;
                            continue;
                        }

                        Match m = VidPidRegex.Match(id);
                        if (!m.Success) continue;

                        ushort vid, pid;
                        if (!ushort.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vid) ||
                            !ushort.TryParse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid))
                            continue;

                        uint devInst;
                        if (CM_Locate_DevNodeW(out devInst, id, 0) != 0)
                            continue;

                        uint status, problem;
                        uint code = (CM_Get_DevNode_Status(out status, out problem, devInst, 0) == 0) ? problem : 0;
                        if (code == 43)
                            snapshot.DescriptorFailure = true;

                        // Pre-filter by known LCD vendor IDs before querying device properties / walking parent devnodes.
                        if (!KnownVids.Contains(vid))
                            continue;

                        string name = QueryFriendlyOrDescName(devInst);
                        if (Contains(name, "descrittore dispositivo non riuscita") ||
                            Contains(name, "Device Descriptor Request Failed") ||
                            Contains(name, "设备描述符请求失败"))
                            snapshot.DescriptorFailure = true;

                        DetectedHardwareCandidate cand = TryParseCandidate(id, name, code);
                        if (cand != null)
                        {
                            EnrichCandidateFromCfgMgr(cand);
                            rawCandidates.Add(cand);
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("DeviceService", "CfgMgr32 PnP scan failed, falling back to WMI: " + ex.Message);
                rawCandidates.Clear();
                return false;
            }
        }

        private static void ScanViaWmiFallback(DeviceSnapshot snapshot, List<DetectedHardwareCandidate> rawCandidates)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\\\%' OR PNPDeviceID LIKE 'HID\\\\%'"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject item in results)
                    {
                        using (item)
                        {
                            var id = Convert.ToString(item["PNPDeviceID"]) ?? "";
                            var name = Convert.ToString(item["Name"]) ?? "";
                            var code = ToUInt(item["ConfigManagerErrorCode"]);

                            if (Contains(id, "VID_0000&PID_0002") ||
                                code == 43 ||
                                Contains(name, "descrittore dispositivo non riuscita") ||
                                Contains(name, "Device Descriptor Request Failed") ||
                                Contains(name, "设备描述符请求失败"))
                                snapshot.DescriptorFailure = true;

                            DetectedHardwareCandidate cand = TryParseCandidate(id, name, code);
                            if (cand != null && KnownVids.Contains(cand.Vid))
                            {
                                EnrichCandidateFromCfgMgr(cand);
                                rawCandidates.Add(cand);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("DeviceService", "WMI PnP scan failed: " + ex.Message);
            }
        }

        private static string QueryFriendlyOrDescName(uint devInst)
        {
            string friendly = QueryDevNodeStringProperty(devInst, DEVPKEY_Device_FriendlyName);
            if (!string.IsNullOrWhiteSpace(friendly)) return friendly;
            return QueryDevNodeStringProperty(devInst, DEVPKEY_Device_DeviceDesc);
        }

        private static string QueryDevNodeStringProperty(uint devInst, DEVPROPKEY key)
        {
            uint propType;
            uint size = 0;
            uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out propType, null, ref size, 0);
            if (cr != CR_BUFFER_SMALL || size < 2 || size > 4096) return "";
            byte[] buf = new byte[size];
            cr = CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buf, ref size, 0);
            if (cr != 0 || propType != DEVPROP_TYPE_STRING) return "";
            return System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0').Trim();
        }

        private static DetectedHardwareCandidate TryParseCandidate(string pnpId, string name, uint code)
        {
            if (string.IsNullOrEmpty(pnpId)) return null;
            Match m = VidPidRegex.Match(pnpId);
            if (!m.Success) return null;

            ushort vid, pid;
            if (!ushort.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vid)) return null;
            if (!ushort.TryParse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid)) return null;

            string portName = "";
            Match com = ComPortRegex.Match(name);
            if (com.Success) portName = com.Groups[1].Value.ToUpperInvariant();

            string serial = ExtractSerialFromPnpId(pnpId);

            return new DetectedHardwareCandidate
            {
                PnpDeviceId = pnpId,
                WindowsName = name,
                PortName = portName,
                UsbSerial = serial,
                ProductString = name,
                Vid = vid,
                Pid = pid,
                ConfigManagerErrorCode = code,
                IsSerialPort = !string.IsNullOrEmpty(portName),
                IsHid = pnpId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase)
            };
        }

        /// <summary>
        /// Deduplicates composite USB/HID PnP entries so a single physical device (parent USB\ + child MI_xx / HID\)
        /// never registers as two separate screens (e.g., ":SERIAL" and ":0").
        /// Preserves distinct serial-port entries (each COM port stays separate) and merges BusReportedDeviceDesc / ErrorCode.
        /// </summary>
        internal static List<DetectedHardwareCandidate> DeduplicateCompositeCandidates(List<DetectedHardwareCandidate> raw)
        {
            if (raw == null || raw.Count <= 1) return raw ?? new List<DetectedHardwareCandidate>();

            // Collect known real serial numbers per (Vid, Pid) from parent USB nodes so child nodes without serials
            // don't produce a spurious ":0" duplicate.
            var serialsByVidPid = new Dictionary<uint, HashSet<string>>();
            for (int i = 0; i < raw.Count; i++)
            {
                DetectedHardwareCandidate c = raw[i];
                if (c.IsSerialPort || string.IsNullOrEmpty(c.UsbSerial)) continue;
                uint vp = ((uint)c.Vid << 16) | c.Pid;
                HashSet<string> set;
                if (!serialsByVidPid.TryGetValue(vp, out set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    serialsByVidPid[vp] = set;
                }
                set.Add(c.UsbSerial);
            }

            var merged = new List<DetectedHardwareCandidate>(raw.Count);
            var nonSerialByKey = new Dictionary<string, DetectedHardwareCandidate>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < raw.Count; i++)
            {
                DetectedHardwareCandidate c = raw[i];
                if (c.IsSerialPort)
                {
                    merged.Add(c);
                    continue;
                }

                uint vp = ((uint)c.Vid << 16) | c.Pid;
                string serial = c.UsbSerial ?? "";

                // If this entry is a composite child (empty serial, e.g., MI_00 or HID\ child) and there is a single
                // parent USB device with the same VID:PID that carries a serial number, fold into that parent entry.
                if (string.IsNullOrEmpty(serial))
                {
                    HashSet<string> knownSerials;
                    if (serialsByVidPid.TryGetValue(vp, out knownSerials) && knownSerials.Count == 1)
                    {
                        foreach (string onlySerial in knownSerials) serial = onlySerial;
                        c.UsbSerial = serial;
                    }
                }

                string dedupKey = string.Format(CultureInfo.InvariantCulture, "{0:X4}:{1:X4}:{2}", c.Vid, c.Pid, serial);
                DetectedHardwareCandidate existing;
                if (!nonSerialByKey.TryGetValue(dedupKey, out existing))
                {
                    nonSerialByKey[dedupKey] = c;
                    merged.Add(c);
                }
                else
                {
                    // Merge useful properties from child/parent sibling:
                    // 1) Keep ErrorCode 28 (CM_PROB_FAILED_INSTALL) so WinUSB bind prompt still shows for composite udisp.
                    if (c.ConfigManagerErrorCode == 28 || (existing.ConfigManagerErrorCode == 0 && c.ConfigManagerErrorCode != 0))
                        existing.ConfigManagerErrorCode = c.ConfigManagerErrorCode;
                    // 2) Prefer richer USB BusReportedDeviceDesc over generic Windows HID/WinUSB names.
                    if (IsBetterProductString(c.ProductString, existing.ProductString))
                        existing.ProductString = c.ProductString;
                    // 3) Prefer non-HID parent PnpDeviceId/WindowsName if existing was generic HID.
                    if (existing.IsHid && !c.IsHid)
                    {
                        existing.PnpDeviceId = c.PnpDeviceId;
                        if (!string.IsNullOrEmpty(c.WindowsName)) existing.WindowsName = c.WindowsName;
                    }
                    if (c.IsHid) existing.IsHid = true;
                }
            }

            return merged;
        }

        private static bool IsBetterProductString(string candidate, string current)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            if (string.IsNullOrWhiteSpace(current)) return true;
            bool curGeneric = current.IndexOf("HID-compliant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              current.IndexOf("USB Input Device", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              current.IndexOf("USB Composite Device", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              current.IndexOf("LcdFusion USB Display", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              current.IndexOf("符合 HID 标准", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              current.IndexOf("USB 输入设备", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              current.IndexOf("USB 复合设备", StringComparison.OrdinalIgnoreCase) >= 0;
            bool candGeneric = candidate.IndexOf("HID-compliant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               candidate.IndexOf("USB Input Device", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               candidate.IndexOf("USB Composite Device", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               candidate.IndexOf("LcdFusion USB Display", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               candidate.IndexOf("符合 HID 标准", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               candidate.IndexOf("USB 输入设备", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               candidate.IndexOf("USB 复合设备", StringComparison.OrdinalIgnoreCase) >= 0;
            if (curGeneric && !candGeneric) return true;
            if (!curGeneric && candGeneric) return false;
            return candidate.Length > current.Length;
        }

        // Queries Windows Configuration Manager for true USB iProduct (DEVPKEY_Device_BusReportedDeviceDesc)
        // and inherits parent USB device serial numbers for composite child interfaces (MI_xx / HID\).
        private static void EnrichCandidateFromCfgMgr(DetectedHardwareCandidate cand)
        {
            if (cand == null || string.IsNullOrEmpty(cand.PnpDeviceId)) return;
            try
            {
                uint devInst;
                if (CM_Locate_DevNodeW(out devInst, cand.PnpDeviceId, 0) != 0)
                    return;

                string busDesc = QueryBusReportedDesc(devInst);
                if (!string.IsNullOrWhiteSpace(busDesc))
                    cand.ProductString = busDesc;

                // Walk up at most 2 parent devnodes (HID\ -> USB\MI_xx -> USB\VID_x&PID_y\SERIAL)
                // to recover parent USB serial and BusReportedDeviceDesc when child lacks them.
                uint cur = devInst;
                for (int hop = 0; hop < 2; hop++)
                {
                    uint parent;
                    if (CM_Get_Parent(out parent, cur, 0) != 0 || parent == 0) break;
                    cur = parent;

                    string parentId = QueryDeviceId(cur);
                    if (string.IsNullOrEmpty(parentId)) continue;

                    Match pm = VidPidRegex.Match(parentId);
                    if (!pm.Success) break;
                    ushort pVid, pPid;
                    if (!ushort.TryParse(pm.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pVid) ||
                        !ushort.TryParse(pm.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pPid) ||
                        pVid != cand.Vid || pPid != cand.Pid)
                    {
                        break;
                    }

                    if (string.IsNullOrEmpty(cand.UsbSerial))
                    {
                        string parentSerial = ExtractSerialFromPnpId(parentId);
                        if (!string.IsNullOrEmpty(parentSerial))
                            cand.UsbSerial = parentSerial;
                    }

                    string parentDesc = QueryBusReportedDesc(cur);
                    if (IsBetterProductString(parentDesc, cand.ProductString))
                        cand.ProductString = parentDesc;
                }
            }
            catch { }
        }

        private static string QueryDeviceId(uint devInst)
        {
            char[] buf = new char[512];
            if (CM_Get_Device_IDW(devInst, buf, buf.Length, 0) != 0) return "";
            int nul = Array.IndexOf(buf, '\0');
            return nul >= 0 ? new string(buf, 0, nul) : new string(buf);
        }

        private static string QueryBusReportedDesc(uint devInst)
        {
            DEVPROPKEY key = DEVPKEY_Device_BusReportedDeviceDesc;
            uint propType;
            uint size = 0;
            uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out propType, null, ref size, 0);
            if (cr != CR_BUFFER_SMALL || size < 2 || size > 4096) return "";
            byte[] buf = new byte[size];
            cr = CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buf, ref size, 0);
            if (cr != 0 || propType != DEVPROP_TYPE_STRING) return "";
            return System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0').Trim();
        }

        internal static string ExtractSerialFromPnpId(string pnpId)
        {
            if (string.IsNullOrEmpty(pnpId)) return "";
            string[] parts = pnpId.Split('\\');
            if (parts.Length < 3) return "";
            string tail = parts[parts.Length - 1];
            // Windows generates instance IDs containing '&' when a device has no USB serial or is a composite child.
            if (tail.IndexOf('&') >= 0) return "";
            return tail.Trim();
        }

        private static DeviceInfo Empty(ScreenId screen, string screenKey, string protocolId, string label, string hardwareId)
        {
            return new DeviceInfo
            {
                Screen = screen,
                ScreenKey = screenKey,
                ProtocolId = protocolId,
                Label = label,
                HardwareId = hardwareId,
                InstanceId = "Not detected",
                WindowsName = "Device unavailable",
                Present = false,
                IsDynamic = false,
                ErrorCode = 0
            };
        }

        private static bool Contains(string value, string part)
        {
            return !string.IsNullOrEmpty(value) &&
                   value.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static uint ToUInt(object value)
        {
            try { return Convert.ToUInt32(value); }
            catch { return 0; }
        }

        private const uint CR_BUFFER_SMALL = 0x1A;
        private const uint DEVPROP_TYPE_STRING = 0x12;
        private const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x00000001;
        private const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = new DEVPROPKEY
        {
            fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            pid = 2
        };

        private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new DEVPROPKEY
        {
            fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            pid = 14
        };

        private static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new DEVPROPKEY
        {
            fmtid = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"),
            pid = 4
        };

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string pszFilter, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_ID_ListW(string pszFilter, [Out] char[] Buffer, uint BufferLen, uint ulFlags);

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_IDW(uint dnDevInst, [Out] char[] Buffer, int BufferLen, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_DevNode_PropertyW(
            uint dnDevInst,
            ref DEVPROPKEY PropertyKey,
            out uint PropertyType,
            [Out] byte[] PropertyBuffer,
            ref uint PropertyBufferSize,
            uint ulFlags);
    }
}
