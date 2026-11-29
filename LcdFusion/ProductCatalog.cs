using System;
using System.Collections.Generic;
using LcdFusion.Drivers;

namespace LcdFusion
{
    internal enum ScreenId
    {
        Valkyrie = 0,
        BoWei = 1,
        Thermalright = 2
    }

    // Supported panel timings reported by the MacroSilicon / MSDisplay (345F:9132) firmware.
    internal sealed class ValkyriePanelSpec
    {
        public readonly string Key;
        public readonly int Width;
        public readonly int Height;
        public readonly byte Vic;
        public readonly bool IsBgr888;
        public readonly bool Clamp0xFF;
        public readonly bool Ds339Quirks;
        public readonly string Label;

        public ValkyriePanelSpec(int width, int height, byte vic, bool isBgr888 = false, bool clamp0xFF = false, bool ds339Quirks = false, string label = null)
        {
            Width = width;
            Height = height;
            Vic = vic;
            IsBgr888 = isBgr888;
            Clamp0xFF = clamp0xFF;
            Ds339Quirks = ds339Quirks;
            Label = label;
            Key = isBgr888 ? (width + "x" + height + "-bgr") : (width + "x" + height);
        }

        public string DisplayName
        {
            get
            {
                string baseName = Width + " × " + Height + " (VIC 0x" + Vic.ToString("X2") + ")";
                return string.IsNullOrEmpty(Label) ? baseName : (Label + " — " + baseName);
            }
        }
    }

    internal sealed class LcdProduct
    {
        public string ModelId = "";
        public string Brand = "";
        public string Model = "";
        public ushort Vid;
        public ushort Pid;
        public int Width;
        public int Height;
        public string Protocol = "";
        public DriverTransportKind Transport = DriverTransportKind.WinUsb;
        public string SerialMatch = "";         // Optional exact or prefix match on USB serial number
        public string ProductStringMatch = "";  // Optional substring match on USB product string
        public bool ManualOnly;                 // Never auto-detected (e.g. MS9132 DS339/VMAX)
        public bool IsExperimental;
        public bool Implemented;
    }

    internal static class ProductCatalog
    {
        public static readonly ValkyriePanelSpec[] ValkyriePanels =
        {
            new ValkyriePanelSpec(360, 960, 0xA0),
            new ValkyriePanelSpec(320, 240, 0x94),
            new ValkyriePanelSpec(376, 960, 0xAB, isBgr888: true, clamp0xFF: true, ds339Quirks: true, label: "JONSBO DS339"),
            new ValkyriePanelSpec(320, 960, 0xB2, isBgr888: true, clamp0xFF: false, ds339Quirks: false, label: "VMAX 4.6\""),
        };

        public static readonly LcdProduct[] Products =
        {
            // --- Existing 3 screens (keep indices 0, 1, 2 for legacy properties) ---
            new LcdProduct
            {
                ModelId = "valkyrie-ms9132", Brand = "Valkyrie / Myth.Cool", Model = "Valkyrie / MSDisplay LCD (345F:9132)",
                Vid = 0x345F, Pid = 0x9132, Width = 320, Height = 240,
                Protocol = "valkyrie-hid-uyvy", Transport = DriverTransportKind.HybridBulkHid, Implemented = true
            },
            new LcdProduct
            {
                ModelId = "valkyrie-b360gt-vk", Brand = "Valkyrie / BoWei", Model = "Vk-Copl-08 Waterblock LCD (374A:A005)",
                Vid = 0x374A, Pid = 0xA005, Width = 480, Height = 480,
                Protocol = "bowei-winusb-rgb565", Transport = DriverTransportKind.WinUsb, Implemented = true
            },
            new LcdProduct
            {
                ModelId = "thermalright-trofeo-9.16", Brand = "Thermalright / TRCC", Model = "Thermalright Trofeo 9.16\" LCD (0416:5408)",
                Vid = 0x0416, Pid = 0x5408, Width = 1920, Height = 462,
                Protocol = "thermalright-winusb-jpeg", Transport = DriverTransportKind.WinUsb, Implemented = true
            },

            // --- Overlapping extensions ---
            new LcdProduct
            {
                ModelId = "thermalright-trofeo-11.3", Brand = "Thermalright / TRCC", Model = "Thermalright Trofeo 11.3\" LCD (0416:5408)",
                Vid = 0x0416, Pid = 0x5408, Width = 440, Height = 1920,
                Protocol = "thermalright-winusb-jpeg", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true
            },
            new LcdProduct
            {
                ModelId = "thermalright-trofeo-6.86", Brand = "Thermalright / TRCC", Model = "Thermalright Trofeo 6.86\" HID LCD (0416:5302)",
                Vid = 0x0416, Pid = 0x5302, Width = 480, Height = 1280,
                Protocol = "thermalright-hid-jpeg", Transport = DriverTransportKind.Hid, IsExperimental = true, Implemented = true
            },
            new LcdProduct
            {
                ModelId = "jonsbo-ds339", Brand = "JONSBO", Model = "JONSBO DS339 3.39\" (345F:9132)",
                Vid = 0x345F, Pid = 0x9132, Width = 376, Height = 960,
                Protocol = "valkyrie-hid-uyvy", Transport = DriverTransportKind.HybridBulkHid, ManualOnly = true, Implemented = true
            },
            new LcdProduct
            {
                ModelId = "vmax-4.6", Brand = "VMAX", Model = "VMAX 4.6\" (345F:9132)",
                Vid = 0x345F, Pid = 0x9132, Width = 320, Height = 960,
                Protocol = "valkyrie-hid-uyvy", Transport = DriverTransportKind.HybridBulkHid, ManualOnly = true, IsExperimental = true, Implemented = true
            },

            // --- USB Serial (CDC/VCP) ---
            new LcdProduct { ModelId = "turing-3.5", Brand = "Turing", Model = "Turing Smart Screen 3.5\"", Vid = 0x1A86, Pid = 0x5722, Width = 320, Height = 480, Protocol = "serial-a", Transport = DriverTransportKind.Serial, SerialMatch = "USB35INCHIPS", Implemented = true },
            new LcdProduct { ModelId = "usbpcmonitor-3.5", Brand = "UsbPCMonitor", Model = "UsbPCMonitor 3.5\"", Vid = 0x1A86, Pid = 0x5722, Width = 320, Height = 480, Protocol = "serial-a", Transport = DriverTransportKind.Serial, Implemented = true },
            new LcdProduct { ModelId = "usbpcmonitor-5", Brand = "UsbPCMonitor", Model = "UsbPCMonitor 5\"", Vid = 0x1A86, Pid = 0x5722, Width = 480, Height = 800, Protocol = "serial-a", Transport = DriverTransportKind.Serial, Implemented = true },
            new LcdProduct { ModelId = "usbpcmonitor-7", Brand = "UsbPCMonitor", Model = "UsbPCMonitor 7\"", Vid = 0x1A86, Pid = 0x5722, Width = 600, Height = 1024, Protocol = "serial-a", Transport = DriverTransportKind.Serial, Implemented = true },
            new LcdProduct { ModelId = "xuanfang-3.5", Brand = "XuanFang", Model = "XuanFang 3.5\" rev.B", Vid = 0x1A86, Pid = 0x5722, Width = 320, Height = 480, Protocol = "serial-b", Transport = DriverTransportKind.Serial, SerialMatch = "2017-2-25", IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "turing-2.1", Brand = "Turing", Model = "Turing 2.1\" Round rev.C", Vid = 0x1A86, Pid = 0xCA21, Width = 480, Height = 480, Protocol = "serial-c", Transport = DriverTransportKind.Serial, SerialMatch = "CT21INCH", Implemented = true },
            new LcdProduct { ModelId = "turing-5", Brand = "Turing", Model = "Turing 5\" rev.C", Vid = 0x1A86, Pid = 0xCA21, Width = 480, Height = 800, Protocol = "serial-c", Transport = DriverTransportKind.Serial, SerialMatch = "USB7INCH", Implemented = true },
            new LcdProduct { ModelId = "turing-8.8", Brand = "Turing", Model = "Turing 8.8\" rev.C", Vid = 0x1A86, Pid = 0xCA21, Width = 480, Height = 1920, Protocol = "serial-c", Transport = DriverTransportKind.Serial, SerialMatch = "CT88INCH", Implemented = true },
            new LcdProduct { ModelId = "kipye-3.5", Brand = "Kipye", Model = "Kipye Qiye 3.5\" rev.D", Vid = 0x454D, Pid = 0x4E41, Width = 320, Height = 480, Protocol = "serial-d", Transport = DriverTransportKind.Serial, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "weact-0.96", Brand = "WeAct Studio", Model = "WeAct Display FS 0.96\"", Vid = 0x1A86, Pid = 0xFE0C, Width = 80, Height = 160, Protocol = "serial-weact", Transport = DriverTransportKind.Serial, SerialMatch = "AD", Implemented = true },
            new LcdProduct { ModelId = "weact-3.5", Brand = "WeAct Studio", Model = "WeAct Display FS 3.5\"", Vid = 0x1A86, Pid = 0xFE0C, Width = 320, Height = 480, Protocol = "serial-weact", Transport = DriverTransportKind.Serial, SerialMatch = "AB", IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "jonsbo-ds916", Brand = "JONSBO", Model = "JONSBO DS916 9.16\"", Vid = 0x33C3, Pid = 0xF101, Width = 462, Height = 1920, Protocol = "serial-jonsbo", Transport = DriverTransportKind.Serial, Implemented = true },
            new LcdProduct { ModelId = "hongtai-480x960", Brand = "Hongtai / Jungle Leopard", Model = "Hongtai 5\" (480x960)", Vid = 0x33C3, Pid = 0x7788, Width = 480, Height = 960, Protocol = "serial-hongtai", Transport = DriverTransportKind.Serial, Implemented = true },
            new LcdProduct { ModelId = "hongtai-1920x462", Brand = "Hongtai", Model = "Hongtai 9.16\" (462x1920)", Vid = 0x33C3, Pid = 0x7788, Width = 462, Height = 1920, Protocol = "serial-hongtai", Transport = DriverTransportKind.Serial, Implemented = true },
            new LcdProduct { ModelId = "majesty-9.16", Brand = "MAJESTY / TZMRIT", Model = "MAJESTY 9.16\" (462x1920)", Vid = 0x33C3, Pid = 0x7792, Width = 462, Height = 1920, Protocol = "serial-hongtai", Transport = DriverTransportKind.Serial, Implemented = true },

            // --- USB Bulk: Turing / TURZX V1.x (1CBE:*) ---
            new LcdProduct { ModelId = "turing-1.6-usb", Brand = "Turing / TURZX", Model = "TURZX 1.6\" USB", Vid = 0x1CBE, Pid = 0x0016, Width = 400, Height = 400, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "turing-2.1-usb", Brand = "Turing / TURZX", Model = "TURZX 2.1\" Round USB", Vid = 0x1CBE, Pid = 0x0021, Width = 480, Height = 480, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "turing-2.8-usb", Brand = "Turing / TURZX", Model = "TURZX 2.8\" Round USB", Vid = 0x1CBE, Pid = 0x0028, Width = 480, Height = 480, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "jonsbo-tf3-pump", Brand = "JONSBO", Model = "JONSBO TF3-360SC Pump 3.5\"", Vid = 0x1CBE, Pid = 0x0035, Width = 480, Height = 640, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "turing-4.6-usb", Brand = "Turing / TURZX", Model = "TURZX 4.6\" USB", Vid = 0x1CBE, Pid = 0x0046, Width = 320, Height = 960, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "turing-5.2-usb", Brand = "Turing / TURZX", Model = "TURZX 5.2\" USB", Vid = 0x1CBE, Pid = 0x0050, Width = 720, Height = 1280, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "turing-8-usb", Brand = "Turing / TURZX", Model = "TURZX 8\" USB", Vid = 0x1CBE, Pid = 0x0080, Width = 800, Height = 1280, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "turing-8.8-usb", Brand = "Turing / TURZX", Model = "TURZX 8.8\" USB", Vid = 0x1CBE, Pid = 0x0088, Width = 480, Height = 1920, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "turing-9.2-usb", Brand = "Turing / TURZX", Model = "TURZX 9.2\" USB", Vid = 0x1CBE, Pid = 0x0092, Width = 480, Height = 1920, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "turing-12.3-usb", Brand = "Turing / TURZX", Model = "TURZX 12.3\" USB", Vid = 0x1CBE, Pid = 0x0123, Width = 720, Height = 1920, Protocol = "usb-turing", Transport = DriverTransportKind.WinUsb, Implemented = true },

            // --- USB Bulk: Lian Li ---
            new LcdProduct { ModelId = "lianli-universal-8.8", Brand = "Lian Li", Model = "Lian Li Universal Screen 8.8\"", Vid = 0x1CBE, Pid = 0xA088, Width = 480, Height = 1920, Protocol = "usb-lianli", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "lianli-universal-9.2", Brand = "Lian Li", Model = "Lian Li Universal Screen 9.2\"", Vid = 0x1CBE, Pid = 0xA092, Width = 464, Height = 1920, Protocol = "usb-lianli", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "lianli-hydroshift2-lcd", Brand = "Lian Li", Model = "Lian Li HydroShift II LCD", Vid = 0x1CBE, Pid = 0xA034, Width = 480, Height = 480, Protocol = "usb-lianli", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "lianli-hydroshift2-oled", Brand = "Lian Li", Model = "Lian Li HydroShift II OLED 6.67\"", Vid = 0x1CBE, Pid = 0xA068, Width = 2288, Height = 1080, Protocol = "usb-lianli", Transport = DriverTransportKind.WinUsb, Implemented = true },

            // --- USB Bulk: JONSBO ZC-360 ---
            new LcdProduct { ModelId = "jonsbo-zc360-screen", Brand = "JONSBO", Model = "JONSBO ZC-360 / TF3-360 Fan Screen 3.38\"", Vid = 0x43A8, Pid = 0x0E61, Width = 640, Height = 180, Protocol = "usb-jonsbo", Transport = DriverTransportKind.WinUsb, Implemented = true },

            // --- USB Bulk: BeadaPanel (12 models sharing 4E58:1001) ---
            new LcdProduct { ModelId = "beadapanel-2", Brand = "BeadaPanel", Model = "BeadaPanel 2 (2.1\" Round)", Vid = 0x4E58, Pid = 0x1001, Width = 480, Height = 480, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-2w", Brand = "BeadaPanel", Model = "BeadaPanel 2W (2.8\" Round)", Vid = 0x4E58, Pid = 0x1001, Width = 480, Height = 480, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-3", Brand = "BeadaPanel", Model = "BeadaPanel 3 (3.5\")", Vid = 0x4E58, Pid = 0x1001, Width = 320, Height = 480, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-4", Brand = "BeadaPanel", Model = "BeadaPanel 4 (4.3\")", Vid = 0x4E58, Pid = 0x1001, Width = 480, Height = 800, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-5", Brand = "BeadaPanel", Model = "BeadaPanel 5 (5\")", Vid = 0x4E58, Pid = 0x1001, Width = 480, Height = 800, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-5s", Brand = "BeadaPanel", Model = "BeadaPanel 5S (5\")", Vid = 0x4E58, Pid = 0x1001, Width = 480, Height = 854, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-6", Brand = "BeadaPanel", Model = "BeadaPanel 6 (6.8\")", Vid = 0x4E58, Pid = 0x1001, Width = 480, Height = 1280, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-7", Brand = "BeadaPanel", Model = "BeadaPanel 7 (7\")", Vid = 0x4E58, Pid = 0x1001, Width = 480, Height = 800, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-7s", Brand = "BeadaPanel", Model = "BeadaPanel 7S (7.8\")", Vid = 0x4E58, Pid = 0x1001, Width = 400, Height = 1280, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-8", Brand = "BeadaPanel", Model = "BeadaPanel 8 (8.8\")", Vid = 0x4E58, Pid = 0x1001, Width = 480, Height = 1920, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-9", Brand = "BeadaPanel", Model = "BeadaPanel 9 (9.16\")", Vid = 0x4E58, Pid = 0x1001, Width = 462, Height = 1920, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "beadapanel-11", Brand = "BeadaPanel", Model = "BeadaPanel 11 (10.2\")", Vid = 0x4E58, Pid = 0x1001, Width = 440, Height = 1920, Protocol = "usb-beada", Transport = DriverTransportKind.WinUsb, IsExperimental = true, Implemented = true },

            // --- USB Bulk: Waveshare udisp ---
            new LcdProduct { ModelId = "waveshare-2.8-udisp", Brand = "Waveshare", Model = "Waveshare 2.8\" udisp", Vid = 0x303A, Pid = 0x2986, Width = 480, Height = 480, Protocol = "usb-udisp", Transport = DriverTransportKind.WinUsb, Implemented = true },
            new LcdProduct { ModelId = "waveshare-udisp-alt", Brand = "Waveshare / ESP32", Model = "udisp USB Display (303A:2987)", Vid = 0x303A, Pid = 0x2987, Width = 480, Height = 480, Protocol = "usb-udisp", Transport = DriverTransportKind.WinUsb, Implemented = true },

            // --- USB HID & Hybrid ---
            new LcdProduct { ModelId = "nzxt-kraken-z", Brand = "NZXT", Model = "NZXT Kraken Z (Z53/Z63/Z73)", Vid = 0x1E71, Pid = 0x3008, Width = 320, Height = 320, Protocol = "usb-nzxt", Transport = DriverTransportKind.HybridBulkHid, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "nzxt-kraken-2023", Brand = "NZXT", Model = "NZXT Kraken 2023", Vid = 0x1E71, Pid = 0x300E, Width = 240, Height = 240, Protocol = "usb-nzxt", Transport = DriverTransportKind.HybridBulkHid, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "nzxt-kraken-elite-2024", Brand = "NZXT", Model = "NZXT Kraken Elite 2024", Vid = 0x1E71, Pid = 0x3012, Width = 640, Height = 640, Protocol = "usb-nzxt", Transport = DriverTransportKind.HybridBulkHid, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "nzxt-kraken-plus-2024", Brand = "NZXT", Model = "NZXT Kraken Plus 2024", Vid = 0x1E71, Pid = 0x3014, Width = 240, Height = 240, Protocol = "usb-nzxt", Transport = DriverTransportKind.HybridBulkHid, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "thermaltake-lcd-6", Brand = "Thermaltake", Model = "Thermaltake 6\" LCD", Vid = 0x264A, Pid = 0x2347, Width = 720, Height = 1480, Protocol = "usb-thermaltake", Transport = DriverTransportKind.Hid, IsExperimental = true, Implemented = true },
            new LcdProduct { ModelId = "aigo-xingcanchen", Brand = "AIGO", Model = "AIGO Xingcanchen 9.16\"", Vid = 0x1D6B, Pid = 0x0103, Width = 462, Height = 1920, Protocol = "usb-aigo", Transport = DriverTransportKind.Hid, ProductStringMatch = "AIGO", IsExperimental = true, Implemented = true },
        };

        public static LcdProduct Find(ushort vid, ushort pid)
        {
            foreach (LcdProduct p in Products)
                if (p.Vid == vid && p.Pid == pid) return p;
            return null;
        }

        public static LcdProduct FindByModelId(string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return null;
            foreach (LcdProduct p in Products)
                if (string.Equals(p.ModelId, modelId, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        public static List<LcdProduct> FindAll(ushort vid, ushort pid)
        {
            var list = new List<LcdProduct>();
            foreach (LcdProduct p in Products)
                if (p.Vid == vid && p.Pid == pid) list.Add(p);
            return list;
        }

        public static ValkyriePanelSpec FindValkyriePanel(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            foreach (ValkyriePanelSpec spec in ValkyriePanels)
                if (string.Equals(spec.Key, key, StringComparison.OrdinalIgnoreCase)) return spec;
            return null;
        }

        public static ValkyriePanelSpec FindValkyriePanel(int width, int height)
        {
            foreach (ValkyriePanelSpec spec in ValkyriePanels)
                if (spec.Width == width && spec.Height == height) return spec;
            return null;
        }

        public static ValkyriePanelSpec DefaultValkyriePanel { get { return ValkyriePanels[1]; } } // 320x240

        public static LcdProduct Valkyrie { get { return Products[0]; } }
        public static LcdProduct BoWei { get { return Products[1]; } }
        public static LcdProduct Thermalright { get { return Products[2]; } }
    }
}
