using System;
using System.Collections.Generic;

namespace LcdFusion.Drivers
{
    internal static class DeviceRegistry
    {
        private static readonly object Sync = new object();
        private static readonly List<ILcdDriverFactory> Factories = new List<ILcdDriverFactory>();
        private static readonly Dictionary<string, ILcdDriver> ActiveDrivers = new Dictionary<string, ILcdDriver>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> ClaimedEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _initialized;

        public static void EnsureInitialized()
        {
            lock (Sync)
            {
                if (_initialized) return;
                _initialized = true;

                // Register all 19 unified ILcdDriverFactory implementations (3 core direct-USB + 16 multi-vendor).
                Factories.Add(new Usb.UsbValkyrieMs9132Factory());
                Factories.Add(new Usb.UsbBoWeiWinUsbFactory());
                Factories.Add(new Usb.UsbThermalrightTrofeoFactory());
                Factories.Add(new ThermalrightHidDriverFactory());
                Factories.Add(new Serial.SerialTuringRevAFactory());
                Factories.Add(new Serial.SerialXuanFangRevBFactory());
                Factories.Add(new Serial.SerialTuringRevCFactory());
                Factories.Add(new Serial.SerialKipyeRevDFactory());
                Factories.Add(new Serial.SerialWeActFactory());
                Factories.Add(new Serial.SerialJonsboDs916Factory());
                Factories.Add(new Serial.SerialHongtaiFactory());
                Factories.Add(new Usb.UsbTurzxFactory());
                Factories.Add(new Usb.UsbLianLiFactory());
                Factories.Add(new Usb.UsbJonsboZc360Factory());
                Factories.Add(new Usb.UsbBeadaPanelFactory());
                Factories.Add(new Usb.UsbUdispFactory());
                Factories.Add(new Hid.UsbNzxtKrakenFactory());
                Factories.Add(new Hid.UsbThermaltakeFactory());
                Factories.Add(new Hid.UsbAigoFactory());
            }
        }

        public static void RegisterFactory(ILcdDriverFactory factory)
        {
            if (factory == null) return;
            lock (Sync)
            {
                for (int i = 0; i < Factories.Count; i++)
                    if (string.Equals(Factories[i].ProtocolId, factory.ProtocolId, StringComparison.OrdinalIgnoreCase))
                        return;
                Factories.Add(factory);
            }
        }

        public static List<DriverRegistration> MatchAll(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            EnsureInitialized();
            var result = new List<DriverRegistration>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ILcdDriverFactory[] snapshot;
            lock (Sync)
            {
                snapshot = Factories.ToArray();
            }

            foreach (ILcdDriverFactory factory in snapshot)
            {
                try
                {
                    IEnumerable<DriverRegistration> matches = factory.Match(candidates);
                    if (matches == null) continue;
                    foreach (DriverRegistration reg in matches)
                    {
                        if (reg == null || string.IsNullOrEmpty(reg.ScreenKey)) continue;
                        if (seenKeys.Add(reg.ScreenKey))
                            result.Add(reg);
                    }
                }
                catch
                {
                    // Individual factory failure should not break detection of other screens.
                }
            }

            return result;
        }

        public static ILcdDriver GetOrCreateDriver(DriverRegistration reg)
        {
            EnsureInitialized();
            if (reg == null || string.IsNullOrEmpty(reg.ScreenKey)) return null;
            lock (Sync)
            {
                ILcdDriver existing;
                if (ActiveDrivers.TryGetValue(reg.ScreenKey, out existing) && existing != null)
                    return existing;
                if (reg.CreateDriver == null) return null;
                ILcdDriver created = reg.CreateDriver();
                if (created != null)
                {
                    // Wrap all drivers in AsyncDriverHost so slow/blocking/unplugged USB/HID/Serial I/O
                    // never stalls ContentEngine's render loop or other connected displays.
                    if (!(created is Common.AsyncDriverHost))
                        created = new Common.AsyncDriverHost(created);
                    ActiveDrivers[reg.ScreenKey] = created;
                }
                return created;
            }
        }

        public static void RemoveAndDisposeDriver(string screenKey)
        {
            if (string.IsNullOrEmpty(screenKey)) return;
            ILcdDriver driver = null;
            lock (Sync)
            {
                if (ActiveDrivers.TryGetValue(screenKey, out driver))
                    ActiveDrivers.Remove(screenKey);
            }
            if (driver != null)
            {
                try { driver.Stop(); } catch { }
                try { driver.Dispose(); } catch { }
            }
        }

        public static ILcdDriver GetDriver(string screenKey)
        {
            EnsureInitialized();
            if (string.IsNullOrEmpty(screenKey)) return null;
            lock (Sync)
            {
                ILcdDriver d;
                return ActiveDrivers.TryGetValue(screenKey, out d) ? d : null;
            }
        }

        public static bool TryClaimEndpoint(string endpointId)
        {
            if (string.IsNullOrEmpty(endpointId)) return true;
            lock (Sync)
            {
                return ClaimedEndpoints.Add(endpointId);
            }
        }

        public static void ReleaseEndpoint(string endpointId)
        {
            if (string.IsNullOrEmpty(endpointId)) return;
            lock (Sync)
            {
                ClaimedEndpoints.Remove(endpointId);
            }
        }

        public static void StopAll()
        {
            List<ILcdDriver> toDispose;
            lock (Sync)
            {
                toDispose = new List<ILcdDriver>(ActiveDrivers.Values);
                ActiveDrivers.Clear();
                ClaimedEndpoints.Clear();
            }
            for (int i = 0; i < toDispose.Count; i++)
            {
                try { toDispose[i].Stop(); } catch { }
                try { toDispose[i].Dispose(); } catch { }
            }
        }

        public static void StopAllDynamic()
        {
            StopAll();
        }
    }
}
