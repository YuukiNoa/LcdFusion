using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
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
        private const string ValkyrieId = "VID_345F&PID_9132";
        private const string BoWeiId = "VID_374A&PID_A005";
        private const string ThermalrightId = "VID_0416&PID_5408";

        private static readonly Regex VidPidRegex = new Regex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ComPortRegex = new Regex(@"\((COM\d+)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static DeviceSnapshot Read()
        {
            DeviceRegistry.EnsureInitialized();

            var snapshot = new DeviceSnapshot();
            snapshot.CheckedAt = DateTime.Now;
            snapshot.Valkyrie = Empty(ScreenId.Valkyrie, ScreenKeys.Valkyrie, "valkyrie-hid-uyvy", "Valkyrie", "345F:9132");
            snapshot.BoWei = Empty(ScreenId.BoWei, ScreenKeys.BoWei, "bowei-winusb-rgb565", "BoWei", "374A:A005");
            snapshot.Thermalright = Empty(ScreenId.Thermalright, ScreenKeys.Thermalright, "thermalright-winusb-jpeg", "Thermalright", "0416:5408");

            var deviceList = new List<DeviceInfo> { snapshot.Valkyrie, snapshot.BoWei, snapshot.Thermalright };
            var candidates = new List<DetectedHardwareCandidate>();

            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject item in results)
                    {
                        using (item)
                        {
                            var id = Convert.ToString(item["PNPDeviceID"]) ?? "";
                            var name = Convert.ToString(item["Name"]) ?? "";
                            var code = ToUInt(item["ConfigManagerErrorCode"]);

                            if (Contains(id, ValkyrieId))
                                Update(snapshot.Valkyrie, id, name, code);
                            if (Contains(id, BoWeiId))
                                Update(snapshot.BoWei, id, name, code);
                            if (Contains(id, ThermalrightId))
                                Update(snapshot.Thermalright, id, name, code);

                            if (Contains(id, "VID_0000&PID_0002") ||
                                Contains(name, "descrittore dispositivo non riuscita") ||
                                Contains(name, "Device Descriptor Request Failed") ||
                                Contains(name, "设备描述符请求失败"))
                                snapshot.DescriptorFailure = true;

                            DetectedHardwareCandidate cand = TryParseCandidate(id, name, code);
                            if (cand != null)
                                candidates.Add(cand);
                        }
                    }
                }
            }
            catch
            {
                // The UI reports unavailable devices if WMI is temporarily busy.
            }

            // Match all registered dynamic driver factories against discovered hardware candidates.
            List<DriverRegistration> dynamicRegs = DeviceRegistry.MatchAll(candidates);
            for (int i = 0; i < dynamicRegs.Count; i++)
            {
                DriverRegistration reg = dynamicRegs[i];
                if (string.Equals(reg.ScreenKey, ScreenKeys.Valkyrie, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(reg.ScreenKey, ScreenKeys.BoWei, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(reg.ScreenKey, ScreenKeys.Thermalright, StringComparison.OrdinalIgnoreCase))
                    continue;

                deviceList.Add(new DeviceInfo
                {
                    Screen = ScreenId.Valkyrie,
                    ScreenKey = reg.ScreenKey,
                    ProtocolId = reg.ProtocolId ?? "",
                    Label = reg.Label ?? reg.ScreenKey,
                    HardwareId = reg.HardwareId ?? "",
                    InstanceId = reg.InstanceId ?? "",
                    WindowsName = reg.WindowsName ?? reg.Label ?? "",
                    PortName = reg.PortName ?? "",
                    UsbSerial = reg.UsbSerial ?? "",
                    Present = true,
                    IsDynamic = true,
                    NeedsWinUsbBind = reg.NeedsWinUsbBind,
                    IsExperimental = reg.IsExperimental,
                    ErrorCode = reg.ErrorCode,
                    Registration = reg
                });
            }

            snapshot.Devices = deviceList.ToArray();
            return snapshot;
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
                InstanceId = "Non rilevato",
                WindowsName = "Dispositivo non disponibile",
                Present = false,
                IsDynamic = false,
                ErrorCode = 0
            };
        }

        private static void Update(DeviceInfo target, string id, string name, uint code)
        {
            target.Present = true;
            target.ErrorCode = Math.Max(target.ErrorCode, code);
            target.InstanceId = id;

            // Prefer the actual display interface over the composite/HID children.
            if (string.IsNullOrEmpty(target.WindowsName) ||
                target.WindowsName == "Dispositivo non disponibile" ||
                Contains(name, "Display") || Contains(name, "USBDISPLAY") ||
                Contains(name, "Vk-Copl") || Contains(name, "WinUsb"))
                target.WindowsName = name;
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
    }
}
