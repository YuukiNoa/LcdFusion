using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Xml.Serialization;
using LcdFusion;
using LcdFusion.Drivers;
using LcdFusion.Drivers.Common;
using LcdFusion.Drivers.Hid;
using LcdFusion.Drivers.Serial;
using LcdFusion.Drivers.Usb;

namespace LcdFusion.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Run("ProductCatalog_Has56PlusModels", TestProductCatalog);
            Run("DeviceRegistry_MatchesAllFactories", TestDeviceRegistryMatching);
            Run("PixelEncoders_Rgb565_Bgr565_Bgr888_Clamp0xFF", TestPixelEncoders);
            Run("DirtyRegionTracker_MinimalBoundingBox", TestDirtyRegionTracker);
            Run("DesCrypto_CbcAndEcb", TestDesCrypto);
            Run("WinUsbBinder_InfGeneration", TestWinUsbBinderInf);
            Run("Valkyrie_Ms9132_Bgr888_Ds339Clamp", TestValkyrieMs9132Bgr888);
            Run("ThermalrightHid_ProbeAndFramePackets", TestThermalrightHid);
            Run("SerialTuringRevA_BitPackedCommand", TestSerialTuringRevA);
            Run("SerialXuanFangRevB_FramedCommand", TestSerialXuanFangRevB);
            Run("SerialTuringRevC_250ByteBlockPacking", TestSerialTuringRevC);
            Run("SerialKipyeRevD_WindowAnd64BPacketize", TestSerialKipyeRevD);
            Run("SerialWeAct_CommandTermination", TestSerialWeAct);
            Run("SerialJonsboDs916_HandshakeAndSend", TestSerialDs916);
            Run("SerialHongtai_ChecksumAndPictureFrame", TestSerialHongtai);
            Run("UsbTurzx_512ByteDesCbcPacketAndTrailer", TestUsbTurzxPacket);
            Run("UsbJonsboZc360_DesEcbAndRecordHeader", TestUsbJonsboZc360);
            Run("UsbBeadaPanel_ChecksumAndStatusLink", TestUsbBeadaPanel);
            Run("UsbUdisp_ProductStringAnd512AlignmentTerminator", TestUsbUdisp);
            Run("UsbNzxtKraken_BulkHeaderAndHidFilter", TestUsbNzxtKraken);
            Run("UsbThermaltake_HttpControlAndJpegChunks", TestUsbThermaltake);
            Run("UsbAigo_ByteStuffingAndJpegChunks", TestUsbAigo);
            Run("ProfileService_LegacyXmlBackwardCompat", TestProfileBackwardCompat);
            Run("MfH264Encoder_WindowsMediaFoundationSmokeTest", TestMfH264Smoke);
            Run("ContentEngine_SetWallpaperGpuNoSpuriousReloadBeforeLoad", TestStartupGpuChangeNoSpuriousReload);
            Run("WallpaperFrameSource_TransientErrorsRetryable", TestWallpaperErrorRecoveryClassification);
            Run("WallpaperFrameSource_BlackFrameSampling", TestBgraBlackFrameSampling);

            Console.WriteLine();
            Console.WriteLine("TOTAL: {0} passed, {1} failed", _passed, _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception("Assertion failed: " + msg);
        }

        private static void TestProductCatalog()
        {
            Assert(ProductCatalog.Products.Length >= 56, "Expected >= 56 catalog models, got " + ProductCatalog.Products.Length);
            Assert(ProductCatalog.ValkyriePanels.Length == 4, "Expected 4 MS9132 panels (incl. DS339 & VMAX)");
            Assert(ProductCatalog.Find(0x1CBE, 0x0088) != null, "TURZX 8.8\" missing");
            Assert(ProductCatalog.Find(0x1CBE, 0xA088) != null, "Lian Li 8.8\" missing");
            Assert(ProductCatalog.Find(0x0416, 0x5302) != null, "Thermalright 6.86\" HID missing");
            Assert(ProductCatalog.Find(0x1D6B, 0x0103) != null, "AIGO Xingcanchen missing");
        }

        private static void TestDeviceRegistryMatching()
        {
            var candidates = new List<DetectedHardwareCandidate>
            {
                new DetectedHardwareCandidate { Vid = 0x1A86, Pid = 0x5722, PortName = "COM3", IsSerialPort = true, UsbSerial = "USB35INCHIPS" },
                new DetectedHardwareCandidate { Vid = 0x1A86, Pid = 0x5722, PortName = "COM4", IsSerialPort = true, UsbSerial = "2017-2-25" },
                new DetectedHardwareCandidate { Vid = 0x1A86, Pid = 0xCA21, PortName = "COM5", IsSerialPort = true, UsbSerial = "CT88INCH" },
                new DetectedHardwareCandidate { Vid = 0x454D, Pid = 0x4E41, PortName = "COM6", IsSerialPort = true },
                new DetectedHardwareCandidate { Vid = 0x1A86, Pid = 0xFE0C, PortName = "COM7", IsSerialPort = true, UsbSerial = "AD1234" },
                new DetectedHardwareCandidate { Vid = 0x33C3, Pid = 0xF101, PortName = "COM8", IsSerialPort = true },
                new DetectedHardwareCandidate { Vid = 0x33C3, Pid = 0x7792, PortName = "COM9", IsSerialPort = true },
                new DetectedHardwareCandidate { Vid = 0x1CBE, Pid = 0x0092, UsbSerial = "TZ92" },
                new DetectedHardwareCandidate { Vid = 0x1CBE, Pid = 0xA088, UsbSerial = "LL88" },
                new DetectedHardwareCandidate { Vid = 0x43A8, Pid = 0x0E61, UsbSerial = "FAN1" },
                new DetectedHardwareCandidate { Vid = 0x4E58, Pid = 0x1001, UsbSerial = "BD1" },
                new DetectedHardwareCandidate { Vid = 0x303A, Pid = 0x2986, ProductString = "t113udisp1_R480x480_Ejpg5", ConfigManagerErrorCode = 28 },
                new DetectedHardwareCandidate { Vid = 0x0416, Pid = 0x5302, UsbSerial = "TR686" },
                new DetectedHardwareCandidate { Vid = 0x1E71, Pid = 0x3008, UsbSerial = "KZ1" },
                new DetectedHardwareCandidate { Vid = 0x264A, Pid = 0x2347, UsbSerial = "TT6" },
                new DetectedHardwareCandidate { Vid = 0x1D6B, Pid = 0x0103, ProductString = "AIGO Screen", UsbSerial = "AG1" },
            };

            List<DriverRegistration> regs = DeviceRegistry.MatchAll(candidates);
            Assert(regs.Count == 16, "Expected 16 matched registrations, got " + regs.Count);

            DriverRegistration udisp = regs.Find(r => r.ProtocolId == "usb-udisp");
            Assert(udisp != null && udisp.NeedsWinUsbBind, "udisp with error code 28 should flag NeedsWinUsbBind");
        }

        private static void TestPixelEncoders()
        {
            // Single pure red pixel in BGRA: B=0, G=0, R=255, A=255
            byte[] bgra = { 0x00, 0x00, 0xFF, 0xFF };
            byte[] rgb565Le = PixelEncoders.ToRgb565(bgra, 1, 1, bigEndian: false);
            Assert(rgb565Le[0] == 0x00 && rgb565Le[1] == 0xF8, "RGB565 LE red mismatch");

            byte[] rgb565Be = PixelEncoders.ToRgb565(bgra, 1, 1, bigEndian: true);
            Assert(rgb565Be[0] == 0xF8 && rgb565Be[1] == 0x00, "RGB565 BE red mismatch");

            byte[] bgr565Le = PixelEncoders.ToBgr565Le(bgra, 1, 1);
            Assert(bgr565Le[0] == 0x1F && bgr565Le[1] == 0x00, "BGR565 LE red mismatch");

            byte[] white = { 0xFF, 0xFF, 0xFF, 0xFF };
            byte[] clamped = PixelEncoders.ToBgr888(white, 1, 1, clamp0xFF: true);
            Assert(clamped[0] == 0xFE && clamped[1] == 0xFE && clamped[2] == 0xFE, "DS339 0xFF clamp failed");
        }

        private static void TestDirtyRegionTracker()
        {
            var tracker = new DirtyRegionTracker();
            byte[] frame1 = new byte[4 * 4 * 4];
            Rectangle? r1 = tracker.ComputeDirtyRect(frame1, 4, 4);
            Assert(r1.HasValue && r1.Value == new Rectangle(0, 0, 4, 4), "First frame should be full rect");

            Rectangle? r2 = tracker.ComputeDirtyRect(frame1, 4, 4);
            Assert(!r2.HasValue, "Identical frame should return null");

            byte[] frame2 = (byte[])frame1.Clone();
            frame2[(2 * 4 + 1) * 4 + 2] = 0xAA; // (1,2)
            frame2[(3 * 4 + 2) * 4 + 0] = 0x55; // (2,3)
            Rectangle? r3 = tracker.ComputeDirtyRect(frame2, 4, 4);
            Assert(r3.HasValue && r3.Value == new Rectangle(1, 2, 2, 2), "Minimal dirty rect mismatch: " + r3);
        }

        private static void TestDesCrypto()
        {
            byte[] key = Encoding.ASCII.GetBytes("slv3tuzx");
            byte[] plain = new byte[16];
            byte[] cbc = DesCrypto.EncryptCbcNoPadding(plain, key, key);
            Assert(cbc.Length == 16 && (cbc[0] != 0 || cbc[1] != 0), "DES-CBC output invalid");

            byte[] ecb = DesCrypto.EncryptEcbNoPadding(new byte[8], new byte[] { 65, 95, 217, 250, 19, 66, 88, 183 });
            Assert(ecb.Length == 8 && (ecb[0] != 0 || ecb[1] != 0), "DES-ECB output invalid");
        }

        private static void TestWinUsbBinderInf()
        {
            string inf = WinUsbBinder.BuildWinUsbInf("303A", "2986");
            Assert(inf.Contains("USB\\VID_303A&PID_2986") && inf.Contains("Include=winusb.inf"), "Generated WinUSB INF invalid");
        }

        private static void TestValkyrieMs9132Bgr888()
        {
            byte[] bgra = new byte[376 * 4 * 4];
            bgra[0] = 0xFF; bgra[1] = 0x80; bgra[2] = 0xFF; bgra[3] = 0xFF;
            byte[] frame = ValkyrieDirectService.BuildBgr888Frame(bgra, 376, 4, clamp0xFF: true, frame: null);
            Assert(frame.Length == 8 + 376 * 4 * 3 + 8, "MS9132 BGR888 frame length mismatch");
            Assert(frame[0] == 0xFF && (frame[6] & 0x80) == 0x80, "MS9132 BGR888 header flag missing");
            Assert(frame[8] == 0xFE && frame[9] == 0x80 && frame[10] == 0xFE, "DS339 pixel clamp failed");
            Assert(frame[frame.Length - 8] == 0xFF && frame[frame.Length - 7] == 0xC0, "MS9132 footer mismatch");
        }

        private static void TestThermalrightHid()
        {
            byte[] probe = ThermalrightHidDriver.BuildProbePacket();
            Assert(probe.Length == 512 && probe[0] == 0xDA && probe[3] == 0xDD && probe[12] == 0x01, "Probe packet invalid");

            byte[] fakeJpeg = new byte[1200];
            List<byte[]> pkts = ThermalrightHidDriver.BuildFramePackets(fakeJpeg, 480, 1280);
            Assert(pkts.Count == 3, "Expected 3 HID reports for 1200B JPEG (492 + 512 + 196), got " + pkts.Count);
            Assert(pkts[0][0] == 0xDA && pkts[0][4] == 0x02 && pkts[0][12] == 0x02, "First HID packet header invalid");
        }

        private static void TestSerialTuringRevA()
        {
            byte[] cmd = SerialTuringRevADriver.BuildCommand(197, 10, 20, 100, 200);
            Assert(cmd.Length == 6 && cmd[5] == 197, "Turing rev.A command framing invalid");
        }

        private static void TestSerialXuanFangRevB()
        {
            byte[] hdr = SerialXuanFangRevBDriver.BuildBitmapHeader(0, 0, 319, 479);
            Assert(hdr.Length == 10 && hdr[0] == 0xC1 && hdr[1] == 0xC5, "XuanFang rev.B header invalid");
        }

        private static void TestSerialTuringRevC()
        {
            byte[] hello = SerialTuringRevCDriver.BuildHelloPacket();
            Assert(hello.Length == 250 && hello[0] == 0x01 && hello[1] == 0xEF && hello[2] == 0x69 && hello[249] == 0x00, "Turing rev.C HELLO invalid");

            byte[] big = new byte[500];
            byte[] packed = SerialTuringRevCDriver.Pack250Blocks(big);
            Assert(packed.Length == 750 && packed[249] == 0x00 && packed[499] == 0x00 && packed[749] == 0x00, "250B block packing invalid");
        }

        private static void TestSerialKipyeRevD()
        {
            byte[] win = SerialKipyeRevDDriver.BuildWindowCommand(0, 0, 319, 479);
            Assert(win.Length == 10 && win[0] == 0x57, "Kipye window header invalid");
            List<byte[]> pkts = SerialKipyeRevDDriver.PacketizePixels(new byte[130]);
            Assert(pkts.Count == 3 && pkts[0].Length == 64 && pkts[0][0] == 0x50 && pkts[2].Length == 5, "Kipye 64B packetize invalid");
        }

        private static void TestSerialWeAct()
        {
            byte[] bmp = SerialWeActDriver.BuildBitmapCommand(0, 0, 79, 159);
            Assert(bmp.Length == 10 && bmp[0] == 0x05 && bmp[9] == 0x0A, "WeAct bitmap command invalid");
        }

        private static void TestSerialDs916()
        {
            byte[] hs = SerialJonsboDs916Driver.BuildHandshake();
            Assert(hs.Length == 4 && hs[0] == 0xF0 && hs[1] == 0xA5 && hs[2] == 0x5A && hs[3] == 0x0F, "DS916 handshake invalid");
        }

        private static void TestSerialHongtai()
        {
            byte[] probe = SerialHongtaiDriver.BuildCommandFrame(0x06, null);
            Assert(probe.Length == 7 && probe[0] == 0x55 && probe[1] == 0xAA && probe[4] == 0x06, "Hongtai probe invalid");

            byte[] pic = SerialHongtaiDriver.BuildPictureFrame(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            Assert(pic[0] == 0x55 && pic[4] == 0x11 && pic[pic.Length - 4] == 0xFF && pic[pic.Length - 3] == 0xD9, "Hongtai picture frame invalid");
        }

        private static void TestUsbTurzxPacket()
        {
            byte[] pkt = TurzxPacketTransport.BuildCommandPacket(121, TurzxPacketTransport.PutU32Le(1024), msOverride: 123456u);
            Assert(pkt.Length == 512 && pkt[510] == 0xA1 && pkt[511] == 0x1A, "TURZX 512B DES-CBC packet invalid");
        }

        private static void TestUsbJonsboZc360()
        {
            byte[] cmd = UsbJonsboZc360Driver.BuildCommand(56);
            Assert(cmd.Length == 32 && cmd[0] == 0xAA && cmd[1] == 0x55 && cmd[10] == 0x01 && cmd[31] == 0xBB, "ZC-360 command invalid");
            byte[] rec = UsbJonsboZc360Driver.BuildRecordHeader(513);
            Assert(rec.Length == 32 && rec[10] == 0x02 && rec[11] == 0x02 && rec[12] == 0x01 && rec[31] == 0xBB, "ZC-360 record header invalid");
        }

        private static void TestUsbBeadaPanel()
        {
            byte[] pkt = UsbBeadaPanelDriver.BuildStatusLinkPacket(1);
            Assert(pkt.Length == 20 && Encoding.ASCII.GetString(pkt, 0, 11) == "STATUS-LINK", "Beada Status-Link invalid");
            byte[] tag = UsbBeadaPanelDriver.BuildPanelLinkTag(5, 480, 800);
            Assert(tag.Length == 270 && Encoding.ASCII.GetString(tag, 0, 10) == "PANEL-LINK" && tag[10] == 5, "Beada Panel-Link tag invalid");
        }

        private static void TestUsbUdisp()
        {
            UdispDescriptor d = UsbUdispDriver.ParseProductString("t113udisp1_R480x480_Ejpg5_Ergb16_Fps30_Bl120");
            Assert(d.Width == 480 && d.Height == 480 && d.Format == UdispPixelFormat.Jpeg && d.Rotate180 && d.MaxFps == 30 && d.MaxJpegKb == 120, "udisp descriptor parse failed");

            // 16 + 496 = 512 bytes -> must append 16-byte 0xFF terminator
            byte[] aligned = UsbUdispDriver.BuildFramePacket(UdispPixelFormat.Jpeg, 480, 480, new byte[496], 1);
            Assert(aligned.Length == 528 && aligned[512 + 2] == 0xFF, "udisp 512B terminator missing");
        }

        private static void TestUsbNzxtKraken()
        {
            byte[] hdr = UsbNzxtKrakenDriver.BuildBulkHeader(409600, 0x02);
            Assert(hdr.Length == 20 && hdr[0] == 0x12 && hdr[1] == 0xFA && hdr[12] == 0x02, "NZXT bulk header invalid");
        }

        private static void TestUsbThermaltake()
        {
            byte[] ctrl = UsbThermaltakeDriver.BuildControlReport("POST conn 1", "", 1);
            Assert(ctrl.Length == 1024 && ctrl[0] == 0x5A && ctrl[1] == 0x00, "Thermaltake control report invalid");
            List<byte[]> chunks = UsbThermaltakeDriver.BuildJpegReports(new byte[2500]);
            Assert(chunks.Count == 3 && chunks[0][0] == 0x5C && chunks[0][5] == 3 && chunks[2][7] == 2, "Thermaltake JPEG chunks invalid");
        }

        private static void TestUsbAigo()
        {
            byte[] stuffed = UsbAigoDriver.ByteStuff(new byte[] { 0x01, 0x5A, 0x5B, 0x02 });
            Assert(stuffed.Length == 6 && stuffed[1] == 0x5B && stuffed[2] == 0x01 && stuffed[3] == 0x5B && stuffed[4] == 0x02, "AIGO 5A/5B stuffing invalid");
            List<byte[]> chunks = UsbAigoDriver.BuildJpegReports(new byte[1500]);
            Assert(chunks.Count == 2 && chunks[0][0] == 0x5C && chunks[0][3] == 0x34, "AIGO JPEG chunks invalid");
        }

        private static void TestProfileBackwardCompat()
        {
            var p = new ProfileData { TargetValk = true, TargetBoWei = true, ActiveScreen = 1 };
            p.SetScene("usb-turing:0088:SN1", new SceneData { Background = 1 }, true);

            var ser = new XmlSerializer(typeof(ProfileData));
            string xml;
            using (var sw = new StringWriter())
            {
                ser.Serialize(sw, p);
                xml = sw.ToString();
            }

            using (var sr = new StringReader(xml))
            {
                var roundTrip = (ProfileData)ser.Deserialize(sr);
                Assert(roundTrip.TargetValk && roundTrip.TargetBoWei, "Legacy targets lost");
                Assert(roundTrip.GetScene("usb-turing:0088:SN1") != null && roundTrip.GetTarget("usb-turing:0088:SN1"), "Dynamic screen lost in XML round-trip");
            }
        }

        private static void TestMfH264Smoke()
        {
            using (var enc = new MfH264Encoder(320, 240, fps: 30, bitrateBps: 2000000, fullRange: false))
            {
                byte[] bgra = new byte[320 * 240 * 4];
                for (int i = 0; i < bgra.Length; i += 4) { bgra[i] = 40; bgra[i + 1] = 120; bgra[i + 2] = 220; bgra[i + 3] = 255; }

                byte[] annexB = null;
                for (int f = 0; f < 16 && annexB == null; f++)
                    annexB = enc.EncodeBgraFrame(bgra, forceKeyFrame: f == 0);
                if (annexB == null) annexB = enc.Drain();

                Assert(annexB != null && annexB.Length > 16,
                    string.Format("MF H.264 encoder produced no Annex B bytes (hr=0x{0:X8}, flags=0x{1:X8})", enc.LastProcessOutputHr, enc.OutputStreamFlags));
                bool hasStartCode = (annexB[0] == 0 && annexB[1] == 0 && ((annexB[2] == 0 && annexB[3] == 1) || annexB[2] == 1));
                Assert(hasStartCode, "MF H.264 output missing Annex B start code");
            }
        }

        private static void TestStartupGpuChangeNoSpuriousReload()
        {
            var engine = new ContentEngine();
            var fakeGpus = new List<GpuAdapterInfo>
            {
                new GpuAdapterInfo { Key = "pci:10DE:2704:0", Name = "RTX 4080", VendorId = 0x10DE, DeviceId = 0x2704, Ordinal = 0, HasLuid = true, LuidHigh = 0, LuidLow = 12345 }
            };
            engine.SetWallpaperGpu("pci:10DE:2704:0", fakeGpus);
            FieldInfo f = typeof(ContentEngine).GetField("_reloadWallpapersRequested", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert(f != null, "_reloadWallpapersRequested field missing");
            bool reloadRequested = (bool)f.GetValue(engine);
            Assert(!reloadRequested, "SetWallpaperGpu must NOT request wallpaper reload when no wallpaper is loaded yet");
        }

        private static void TestWallpaperErrorRecoveryClassification()
        {
            MethodInfo m = typeof(WallpaperFrameSource).GetMethod("IsNonRecoverableErrorCode", BindingFlags.Static | BindingFlags.NonPublic);
            Assert(m != null, "IsNonRecoverableErrorCode method missing");

            Func<string, bool> isFatal = code => (bool)m.Invoke(null, new object[] { code });
            Assert(isFatal("UNSUPPORTED_TYPE"), "UNSUPPORTED_TYPE should be non-recoverable");
            Assert(isFatal("WEBVIEW2_NOT_FOUND"), "WEBVIEW2_NOT_FOUND should be non-recoverable");
            Assert(!isFatal("WEBVIEW2_INIT_FAILED"), "WEBVIEW2_INIT_FAILED should be retryable");
            Assert(!isFatal("VULKAN_INIT_FAILED"), "VULKAN_INIT_FAILED should be retryable");
            Assert(!isFatal("LOAD_FAILED"), "LOAD_FAILED should be retryable");
            Assert(!isFatal("VIDEO_OPEN_FAILED"), "VIDEO_OPEN_FAILED should be retryable");
            Assert(!isFatal("SHM_OPEN_FAILED"), "SHM_OPEN_FAILED should be retryable");
        }

        private static void TestBgraBlackFrameSampling()
        {
            MethodInfo m = typeof(WallpaperFrameSource).GetMethod("SampleBgraBlackCheck", BindingFlags.Static | BindingFlags.NonPublic);
            Assert(m != null, "SampleBgraBlackCheck method missing");

            byte[] black = new byte[64 * 64 * 4];
            for (int i = 3; i < black.Length; i += 4) black[i] = 255;
            object[] args1 = { black, 64, 64, 64 * 4, 0, 0 };
            bool isBlack1 = (bool)m.Invoke(null, args1);
            Assert(isBlack1 && (int)args1[4] == 0 && (int)args1[5] == 0, "Pure black buffer should be detected as black");

            byte[] bright = new byte[64 * 64 * 4];
            for (int i = 0; i < bright.Length; i += 4) { bright[i] = 200; bright[i + 1] = 150; bright[i + 2] = 100; bright[i + 3] = 255; }
            object[] args2 = { bright, 64, 64, 64 * 4, 0, 0 };
            bool isBlack2 = (bool)m.Invoke(null, args2);
            Assert(!isBlack2 && (int)args2[4] == 200 && (int)args2[5] > 100, "Bright buffer should be detected as non-black");
        }
    }
}
