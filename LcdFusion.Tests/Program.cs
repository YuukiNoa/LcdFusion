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
            Run("DashboardRenderer_AllPresetsAndAspectRatios", TestDashboardRendererAllPresets);
            Run("ContentEngine_MultiScreenPreviewAndRoundMask", TestMultiScreenPreviewAndRoundMask);
            Run("ProfileService_V2FieldsRoundTrip", TestProfileV2FieldsRoundTrip);
            Run("ThemeAndIcons_XamlAndPathsValid", TestThemeAndIconsValid);
            Run("ContentEngine_LoopSleepAndPoweredOffFocusPreview", TestLoopSleepAndPoweredOffFocusPreview);
            Run("ContentEngine_LoadMediaAutoRejectsCorruptFile", TestLoadMediaAutoRejectsCorruptFile);
            Run("OverviewStage_RepairButtonTracksUpdatedModelAndLayoutFits", TestOverviewRepairClosureAndLayout);
            Run("Theme_ComboBoxClipsLongLabelWithEllipsis", TestComboBoxClipsLongLabelWithEllipsis);
            Run("EditDrawer_FlushPendingWpePropsAndBoundedThumbQueue", TestEditDrawerFlushAndBoundedThumbQueue);
            Run("OverviewStage_UpdateAllCardBezelsLightweight", TestOverviewStageUpdateAllCardBezels);
            Run("OverviewStage_CollapsedToVisiblePreservesCardHeight", TestOverviewCollapsedToVisiblePreservesCardHeight);
            Run("SensorService_SmootherRejectsCpuTempSpikesAndConverges", TestSensorSmoother);
            Run("WallpaperCatalog_SliderPrecisionMatchesWpeSchema", TestWallpaperSliderPrecision);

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

        private static void TestDashboardRendererAllPresets()
        {
            var sensors = new SensorReading
            {
                Available = true,
                HasCpuTemp = true, CpuTempC = 48.5,
                HasCpuLoad = true, CpuLoad = 36.0,
                HasCpuPower = true, CpuPowerW = 65.0,
                HasGpuTemp = true, GpuTempC = 57.0,
                HasGpuLoad = true, GpuLoad = 62.0,
                HasGpuPower = true, GpuPowerW = 190.0,
                HasRamLoad = true, RamLoad = 52.0,
                CpuCoreLoads = new double[] { 20, 45, 70, 88, 34, 52, 60, 29 }
            };

            int[][] sizes =
            {
                new[] { 480, 480, 0 },
                new[] { 480, 480, 1 }, // roundMask = true
                new[] { 360, 960, 0 },
                new[] { 1920, 462, 0 }
            };

            Color accent = Color.FromArgb(94, 139, 255);
            foreach (DashboardPresetInfo preset in DashboardRenderer.Presets)
            {
                for (int s = 0; s < sizes.Length; s++)
                {
                    int w = sizes[s][0], h = sizes[s][1];
                    bool round = sizes[s][2] == 1;
                    using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(bmp))
                            DashboardRenderer.Render(g, preset.Id, sensors, accent, w, h, round);

                        bool hasBrightPixel = false;
                        for (int y = h / 6; y < h * 5 / 6 && !hasBrightPixel; y += Math.Max(1, h / 24))
                        {
                            for (int x = w / 6; x < w * 5 / 6; x += Math.Max(1, w / 24))
                            {
                                Color c = bmp.GetPixel(x, y);
                                if (c.R > 45 || c.G > 45 || c.B > 45)
                                {
                                    hasBrightPixel = true;
                                    break;
                                }
                            }
                        }
                        Assert(hasBrightPixel, string.Format("Preset {0} at {1}x{2} (round={3}) rendered all-dark frame", preset.Id, w, h, round));
                    }
                }

                // Also verify null SensorReading does not throw
                using (var bmp = new Bitmap(240, 240, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (Graphics g = Graphics.FromImage(bmp))
                    DashboardRenderer.Render(g, preset.Id, null, accent, 240, 240, false);

                var thumb = DashboardRenderer.RenderThumbnail(preset.Id, accent, 160, 96);
                Assert(thumb != null && thumb.PixelWidth == 160 && thumb.PixelHeight == 96 && thumb.IsFrozen,
                    "Thumbnail failed for preset " + preset.Id);
            }
        }

        private static void TestMultiScreenPreviewAndRoundMask()
        {
            var engine = new ContentEngine();
            engine.SetTargets(true, true, false);
            engine.LoadDashboard(ScreenKeys.Valkyrie, DashboardRenderer.MinimalTypoId);
            engine.LoadSolidColor(ScreenKeys.BoWei, Color.White);
            engine.Edit(ScreenKeys.BoWei, s => s.RoundMask = true);

            engine.SetVisiblePreviewKeys(new[] { ScreenKeys.Valkyrie, ScreenKeys.BoWei }, isFocusedMode: false);
            engine.RenderVisiblePreviewsNowForTest();

            long seqValk = 0, seqBowei = 0;
            int vw = 0, vh = 0, bw = 0, bh = 0;
            Assert(engine.TryConsumePreview(ScreenKeys.Valkyrie, ref seqValk, (buf, w, h, st) => { vw = w; vh = h; }),
                "Valkyrie preview slot did not produce a frame");
            Assert(engine.TryConsumePreview(ScreenKeys.BoWei, ref seqBowei, (buf, w, h, st) => { bw = w; bh = h; }),
                "BoWei preview slot did not produce a frame");
            Assert(seqValk == 1 && seqBowei == 1 && vw > 0 && vh > 0 && bw > 0 && bh > 0,
                "Preview sequence numbers or dimensions invalid");
            Assert(Math.Max(vw, vh) <= 540 && Math.Max(bw, bh) <= 540,
                "1-2 screen overview preview max edge should be <= 540px");

            // 3+ screens in overview drops preview cap back to 360px
            engine.SetTargets(true, true, true);
            engine.SetVisiblePreviewKeys(new[] { ScreenKeys.Valkyrie, ScreenKeys.BoWei, ScreenKeys.Thermalright }, isFocusedMode: false);
            engine.InvalidateScreen(ScreenKeys.BoWei);
            engine.RenderVisiblePreviewsNowForTest();
            Assert(engine.TryConsumePreview(ScreenKeys.BoWei, ref seqBowei, (buf, w, h, st) => { bw = w; bh = h; }),
                "3-screen overview BoWei preview did not render");
            Assert(Math.Max(bw, bh) <= 360,
                "3+ screen overview preview max edge should be <= 360px, got " + Math.Max(bw, bh));

            // Consuming again without invalidation must return false
            Assert(!engine.TryConsumePreview(ScreenKeys.BoWei, ref seqBowei, (buf, w, h, st) => { }),
                "Repeated consume without new render should return false");

            // Invalidating and switching to focused mode boosts max edge and increments seq
            engine.SetVisiblePreviewKeys(new[] { ScreenKeys.BoWei }, isFocusedMode: true);
            engine.RenderVisiblePreviewsNowForTest();
            Assert(engine.TryConsumePreview(ScreenKeys.BoWei, ref seqBowei, (buf, w, h, st) => { bw = w; bh = h; }) && seqBowei == 3,
                "Focused preview did not increment sequence");

            // Verify RoundMask crops all 4 corners to pure black while keeping center white
            using (Bitmap masked = engine.RenderSceneForTest(ScreenKeys.BoWei, 120, 120))
            {
                Color c0 = masked.GetPixel(0, 0);
                Color c1 = masked.GetPixel(119, 0);
                Color c2 = masked.GetPixel(0, 119);
                Color c3 = masked.GetPixel(119, 119);
                Color mid = masked.GetPixel(60, 60);

                Assert(c0.R == 0 && c0.G == 0 && c0.B == 0, "Top-left corner not pure black under RoundMask");
                Assert(c1.R == 0 && c1.G == 0 && c1.B == 0, "Top-right corner not pure black under RoundMask");
                Assert(c2.R == 0 && c2.G == 0 && c2.B == 0, "Bottom-left corner not pure black under RoundMask");
                Assert(c3.R == 0 && c3.G == 0 && c3.B == 0, "Bottom-right corner not pure black under RoundMask");
                Assert(mid.R == 255 && mid.G == 255 && mid.B == 255, "Center pixel should remain white under RoundMask");
            }
        }

        private static void TestProfileV2FieldsRoundTrip()
        {
            int accentArgb = Color.FromArgb(255, 56, 189, 248).ToArgb();
            var profile = new ProfileData
            {
                TargetValk = true,
                TargetBoWei = true,
                BoWei = new SceneData
                {
                    Background = (int)BackgroundKind.Dashboard,
                    DashboardId = DashboardRenderer.CyberHudId,
                    AccentColorArgb = accentArgb,
                    RoundMask = true
                }
            };

            var pSer = new XmlSerializer(typeof(ProfileData));
            string pXml;
            using (var sw = new StringWriter()) { pSer.Serialize(sw, profile); pXml = sw.ToString(); }
            using (var sr = new StringReader(pXml))
            {
                var rt = (ProfileData)pSer.Deserialize(sr);
                Assert(rt.BoWei != null, "BoWei scene lost");
                Assert(rt.BoWei.DashboardId == DashboardRenderer.CyberHudId, "DashboardId lost");
                Assert(rt.BoWei.AccentColorArgb == accentArgb, "AccentColorArgb lost");
                Assert(rt.BoWei.RoundMask, "SceneData.RoundMask lost");
            }

            var settings = new AppSettings();
            settings.SetRoundMask(ScreenKeys.BoWei, true);
            for (int i = 0; i < 10; i++)
                settings.AddRecentLocalFile(@"C:\temp\img_" + i + ".png");
            // Adding duplicate moves to front without duplicating
            settings.AddRecentLocalFile(@"C:\temp\img_5.png");
            Assert(settings.RecentLocalFiles.Count == 8, "RecentLocalFiles should cap at 8 items, got " + settings.RecentLocalFiles.Count);
            Assert(settings.RecentLocalFiles[0] == @"C:\temp\img_5.png", "Duplicate recent file should move to front");

            var sSer = new XmlSerializer(typeof(AppSettings));
            string sXml;
            using (var sw = new StringWriter()) { sSer.Serialize(sw, settings); sXml = sw.ToString(); }
            using (var sr = new StringReader(sXml))
            {
                var rt = (AppSettings)sSer.Deserialize(sr);
                Assert(rt.GetRoundMask(ScreenKeys.BoWei), "ScreenSettingEntry.RoundMask lost");
                Assert(rt.RecentLocalFiles != null && rt.RecentLocalFiles.Count == 8, "RecentLocalFiles lost in round-trip");
                Assert(rt.RecentLocalFiles[0] == @"C:\temp\img_5.png", "RecentLocalFiles order lost");
            }
        }

        private static void TestThemeAndIconsValid()
        {
            Exception caught = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    System.Windows.ResourceDictionary dict = Theme.Build();
                    Assert(dict != null && dict.Contains("Bg") && dict.Contains("GhostIconBtn") && dict.Contains("LedDotBtn") && dict.Contains("SegTabBtnActive"),
                        "Theme ResourceDictionary missing expected v2 keys");

                    string[] paths =
                    {
                        LcdFusion.UI.UiIcons.SettingsGear,
                        LcdFusion.UI.UiIcons.RotateCw,
                        LcdFusion.UI.UiIcons.EditPen,
                        LcdFusion.UI.UiIcons.ArrowLeft,
                        LcdFusion.UI.UiIcons.CircleMask,
                        LcdFusion.UI.UiIcons.ResetCcw,
                        LcdFusion.UI.UiIcons.Sun,
                        LcdFusion.UI.UiIcons.Plus,
                        LcdFusion.UI.UiIcons.CloseX,
                        LcdFusion.UI.UiIcons.MonitorEmpty
                    };
                    for (int i = 0; i < paths.Length; i++)
                    {
                        var geom = System.Windows.Media.Geometry.Parse(paths[i]);
                        Assert(geom != null, "Failed to parse icon geometry index " + i);
                    }

                    Assert(LcdFusion.UI.UiIcons.CreateAppLogo() != null, "CreateAppLogo failed");
                    var led = new LcdFusion.UI.UiIcons.LedDotButton(true);
                    led.SetPoweredOn(false);
                    Assert(!led.IsPoweredOn, "LedDotButton state update failed");

                    // Instantiate and bind all redesigned views with real Theme resources
                    var engine = new ContentEngine();
                    var vms = new List<LcdFusion.UI.ScreenViewModel>
                    {
                        new LcdFusion.UI.ScreenViewModel { ScreenKey = ScreenKeys.BoWei, ShortName = "BoWei", CanvasWidth = 480, CanvasHeight = 480, IsPoweredOn = true, SupportsBrightness = true, Brightness = 85 },
                        new LcdFusion.UI.ScreenViewModel { ScreenKey = ScreenKeys.Valkyrie, ShortName = "Valkyrie", CanvasWidth = 960, CanvasHeight = 360, IsPoweredOn = false, SupportsBrightness = false, Brightness = 100 }
                    };

                    var overview = new LcdFusion.UI.OverviewStageView();
                    overview.Resources.MergedDictionaries.Add(dict);
                    overview.SetScreens(vms, hasInitialScan: true, vendorBusy: false);

                    var focus = new LcdFusion.UI.FocusStageView();
                    focus.Resources.MergedDictionaries.Add(dict);
                    focus.Bind(vms[0], engine);

                    var editDrawer = new LcdFusion.UI.EditDrawerView();
                    editDrawer.Resources.MergedDictionaries.Add(dict);
                    editDrawer.Bind(vms[0], engine, new List<string>(), autoSelectTab: true);

                    var settingsDrawer = new LcdFusion.UI.SettingsDrawerView();
                    settingsDrawer.Resources.MergedDictionaries.Add(dict);
                    settingsDrawer.Bind(new LcdFusion.UI.SettingsStateSnapshot { AutoStart = false, HasValkyrie = true });

                    var trayItems = new List<TrayScreenItem>
                    {
                        new TrayScreenItem { ScreenKey = ScreenKeys.BoWei, ShortName = "BoWei", IsPoweredOn = true }
                    };
                    var tray = new TrayMenuWindow(trayItems, k => false, () => { }, () => { });
                    Assert(tray.Content != null, "TrayMenuWindow content missing");
                }
                catch (Exception ex) { caught = ex; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join(5000);
            if (caught != null) throw caught;
        }

        private static void TestLoopSleepAndPoweredOffFocusPreview()
        {
            // 1. Multi-preview idle dashboard (next preview due in 900ms) must sleep 50ms, NOT spin at 5ms
            int idleSleep = ContentEngine.ComputeLoopSleepMs(
                now: 5000,
                legacyPreviewActive: false, lastPreview: 0, previewInterval: 1000,
                multiPreviewActive: true, multiPreviewWaitMs: 900, anyFastMultiPreview: false,
                valkActive: false, lastValk: 0, valkInterval: int.MaxValue,
                boweiActive: false, lastBoWei: 0, boweiInterval: int.MaxValue,
                thermalActive: false, lastThermal: 0, thermalInterval: int.MaxValue,
                dynamicWaitMs: long.MaxValue, anyFastDynamic: false);
            Assert(idleSleep == 50, "Idle dashboard multi-preview should sleep 50ms, got " + idleSleep);

            // 2. Dynamic screen streaming 30fps while minimized (no legacy targets, no preview) must sleep <= 12ms
            int dynFastSleep = ContentEngine.ComputeLoopSleepMs(
                now: 5000,
                legacyPreviewActive: false, lastPreview: 0, previewInterval: int.MaxValue,
                multiPreviewActive: false, multiPreviewWaitMs: long.MaxValue, anyFastMultiPreview: false,
                valkActive: false, lastValk: 0, valkInterval: int.MaxValue,
                boweiActive: false, lastBoWei: 0, boweiInterval: int.MaxValue,
                thermalActive: false, lastThermal: 0, thermalInterval: int.MaxValue,
                dynamicWaitMs: 10, anyFastDynamic: true);
            Assert(dynFastSleep <= 12 && dynFastSleep >= 4, "Fast dynamic stream should sleep 4..12ms, got " + dynFastSleep);

            // 3. Focused mode on a powered-off screen must NOT render unseen preview frames
            var engine = new ContentEngine();
            engine.SetTargets(false, false, false);
            engine.SetVisiblePreviewKeys(new[] { ScreenKeys.BoWei }, isFocusedMode: true);
            engine.RenderVisiblePreviewsNowForTest();
            long seq = 0;
            bool gotOffFrame = engine.TryConsumePreview(ScreenKeys.BoWei, ref seq, (bgra, w, h, s) => { });
            Assert(!gotOffFrame, "Powered-off screen should not render preview frames even in focused mode");

            // Turning target ON allows focused preview rendering immediately
            engine.SetTargets(false, true, false);
            engine.SetVisiblePreviewKeys(new[] { ScreenKeys.BoWei }, isFocusedMode: true);
            engine.RenderVisiblePreviewsNowForTest();
            bool gotOnFrame = engine.TryConsumePreview(ScreenKeys.BoWei, ref seq, (bgra, w, h, s) => { });
            Assert(gotOnFrame && seq > 0, "Powered-on screen in focused mode should render preview frame");
        }

        private static void TestLoadMediaAutoRejectsCorruptFile()
        {
            var engine = new ContentEngine();
            string tmpDir = Path.Combine(Path.GetTempPath(), "LcdFusionTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                string badPath = Path.Combine(tmpDir, "corrupt.png");
                File.WriteAllText(badPath, "not a valid png");
                bool okBad = engine.LoadMediaAuto(ScreenKeys.BoWei, badPath);
                Assert(!okBad, "LoadMediaAuto must return false for corrupt image file");
                Assert(engine.Scene(ScreenKeys.BoWei).Background == BackgroundKind.Dashboard,
                    "Failed LoadMediaAuto must leave existing scene intact");

                string goodPath = Path.Combine(tmpDir, "valid.png");
                using (var bmp = new Bitmap(16, 16))
                    bmp.Save(goodPath, System.Drawing.Imaging.ImageFormat.Png);
                bool okGood = engine.LoadMediaAuto(ScreenKeys.BoWei, goodPath);
                Assert(okGood, "LoadMediaAuto should succeed for valid PNG");
                Assert(engine.Scene(ScreenKeys.BoWei).Background == BackgroundKind.Image,
                    "Valid PNG should switch scene to BackgroundKind.Image");
            }
            finally
            {
                engine.Shutdown();
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        private static void TestOverviewRepairClosureAndLayout()
        {
            Exception caught = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    System.Windows.ResourceDictionary dict = Theme.Build();
                    var overview = new LcdFusion.UI.OverviewStageView();
                    overview.Resources.MergedDictionaries.Add(dict);

                    bool releaseFired = false;
                    overview.ReleaseVendorClicked += () => { releaseFired = true; };

                    // Initial healthy screen
                    var vm1 = new LcdFusion.UI.ScreenViewModel
                    {
                        ScreenKey = ScreenKeys.Valkyrie,
                        ShortName = "Valkyrie",
                        CanvasWidth = 960,
                        CanvasHeight = 360,
                        IsPoweredOn = true,
                        VendorConflictText = ""
                    };
                    overview.SetScreens(new List<LcdFusion.UI.ScreenViewModel> { vm1 }, true, false);

                    // Update with NEW ScreenViewModel instance (same ScreenKey) now having a vendor conflict
                    var vm2 = new LcdFusion.UI.ScreenViewModel
                    {
                        ScreenKey = ScreenKeys.Valkyrie,
                        ShortName = "Valkyrie",
                        CanvasWidth = 960,
                        CanvasHeight = 360,
                        IsPoweredOn = true,
                        VendorConflictText = "Myth.Cool"
                    };
                    overview.SetScreens(new List<LcdFusion.UI.ScreenViewModel> { vm2 }, true, true);

                    // Find the visible repair button and click it
                    var repairBtn = FindFirstVisibleButtonWithContent(overview, Loc.T("card.releaseBusy"));
                    Assert(repairBtn != null, "Expected visible repair button after VendorConflictText updated");
                    repairBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert(releaseFired, "Clicking repair button after in-place model update must invoke ReleaseVendorClicked");
                }
                catch (Exception ex) { caught = ex; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join(5000);
            if (caught != null) throw caught;
        }

        private static System.Windows.Controls.Button FindFirstVisibleButtonWithContent(System.Windows.DependencyObject root, string text)
        {
            if (root == null) return null;
            var btn = root as System.Windows.Controls.Button;
            if (btn != null && btn.Visibility == System.Windows.Visibility.Visible &&
                string.Equals(btn.Content as string, text, StringComparison.Ordinal))
                return btn;

            foreach (object child in System.Windows.LogicalTreeHelper.GetChildren(root))
            {
                var dep = child as System.Windows.DependencyObject;
                if (dep == null) continue;
                var found = FindFirstVisibleButtonWithContent(dep, text);
                if (found != null) return found;
            }
            return null;
        }

        private static T FindVisualChild<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
        {
            if (root == null) return null;
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                var typed = child as T;
                if (typed != null) return typed;
                var nested = FindVisualChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private static void TestComboBoxClipsLongLabelWithEllipsis()
        {
            Exception caught = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    System.Windows.ResourceDictionary dict = Theme.Build();
                    var combo = new System.Windows.Controls.ComboBox { Width = 152 };
                    combo.Resources.MergedDictionaries.Add(dict);
                    combo.Items.Add("Auto");
                    combo.Items.Add("NVIDIA GeForce RTX 4090 Laptop GPU (Discrete PCIe x16 High-Performance)");
                    combo.SelectedIndex = 0;

                    combo.ApplyTemplate();
                    combo.Measure(new System.Windows.Size(152, 28));
                    combo.Arrange(new System.Windows.Rect(0, 0, 152, 28));
                    combo.UpdateLayout();

                    // Switch from short item to long GPU name and verify clipping + ellipsis
                    combo.SelectedIndex = 1;
                    combo.Measure(new System.Windows.Size(152, 28));
                    combo.Arrange(new System.Windows.Rect(0, 0, 152, 28));
                    combo.UpdateLayout();

                    var presenter = FindVisualChild<System.Windows.Controls.ContentPresenter>(combo);
                    Assert(presenter != null, "ComboBox template missing ContentPresenter");

                    var clipBorder = System.Windows.Media.VisualTreeHelper.GetParent(presenter) as System.Windows.Controls.Border;
                    Assert(clipBorder != null && clipBorder.ClipToBounds, "ComboBox ContentPresenter must be inside a ClipToBounds=True Border");
                    Assert(clipBorder.ActualWidth <= 119.5 && clipBorder.ActualWidth > 0,
                        "ComboBox clip border width out of bounds: " + clipBorder.ActualWidth);

                    var tb = FindVisualChild<System.Windows.Controls.TextBlock>(presenter);
                    Assert(tb != null, "ComboBox ContentPresenter did not render a TextBlock for string item");
                    Assert(tb.TextTrimming == System.Windows.TextTrimming.CharacterEllipsis,
                        "ComboBox TextBlock must use CharacterEllipsis, got " + tb.TextTrimming);
                    Assert(tb.TextWrapping == System.Windows.TextWrapping.NoWrap,
                        "ComboBox TextBlock must use NoWrap");
                    Assert(tb.ActualWidth <= 119.5,
                        "ComboBox TextBlock overflowed closed width: " + tb.ActualWidth);

                    // Verify Foreground template binding propagates to closed TextBlock
                    var customFg = System.Windows.Media.Brushes.Cyan;
                    combo.Foreground = customFg;
                    combo.UpdateLayout();
                    Assert(object.ReferenceEquals(System.Windows.Documents.TextElement.GetForeground(presenter), customFg),
                        "ComboBox ContentPresenter must respect TemplateBinding Foreground");

                    // Verify unconstrained ComboBox inside a 280px ScrollViewer (EditDrawerView WPE combo pattern)
                    var scroll = new System.Windows.Controls.ScrollViewer
                    {
                        Width = 280,
                        Height = 120,
                        HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled,
                        VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
                    };
                    scroll.Resources.MergedDictionaries.Add(dict);
                    var stack = new System.Windows.Controls.StackPanel();
                    var stretchCombo = new System.Windows.Controls.ComboBox();
                    stretchCombo.Items.Add("Ultra Long Wallpaper Engine Combo Property Option Label That Must Never Overflow The Drawer");
                    stretchCombo.SelectedIndex = 0;
                    stack.Children.Add(stretchCombo);
                    scroll.Content = stack;
                    scroll.Measure(new System.Windows.Size(280, 120));
                    scroll.Arrange(new System.Windows.Rect(0, 0, 280, 120));
                    scroll.UpdateLayout();

                    Assert(stretchCombo.ActualWidth <= 280.5, "Unconstrained ComboBox overflowed parent ScrollViewer: " + stretchCombo.ActualWidth);
                    var stretchTb = FindVisualChild<System.Windows.Controls.TextBlock>(FindVisualChild<System.Windows.Controls.ContentPresenter>(stretchCombo));
                    Assert(stretchTb != null && stretchTb.TextTrimming == System.Windows.TextTrimming.CharacterEllipsis && stretchTb.ActualWidth <= 247.5,
                        "Unconstrained ComboBox TextBlock did not trim cleanly inside 280px container");
                }
                catch (Exception ex) { caught = ex; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join(5000);
            if (caught != null) throw caught;
        }

        private static void TestEditDrawerFlushAndBoundedThumbQueue()
        {
            Exception caught = null;
            var thread = new System.Threading.Thread(() =>
            {
                var engine = new ContentEngine();
                try
                {
                    System.Windows.ResourceDictionary dict = Theme.Build();
                    var drawer = new LcdFusion.UI.EditDrawerView();
                    drawer.Resources.MergedDictionaries.Add(dict);

                    var vm = new LcdFusion.UI.ScreenViewModel
                    {
                        ScreenKey = ScreenKeys.BoWei,
                        ShortName = "BoWei",
                        CanvasWidth = 480,
                        CanvasHeight = 480,
                        IsPoweredOn = true
                    };
                    engine.Edit(ScreenKeys.BoWei, s => s.Background = BackgroundKind.Wallpaper);
                    drawer.Bind(vm, engine, new List<string>(), autoSelectTab: false);

                    int sceneChangedCount = 0;
                    drawer.SceneChanged += k => { sceneChangedCount++; };

                    // 1. Queue a debounced WPE property and flush immediately before 40ms timer fires
                    MethodInfo queueMethod = typeof(LcdFusion.UI.EditDrawerView).GetMethod(
                        "QueueSingleWpeProp", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert(queueMethod != null, "QueueSingleWpeProp method missing");
                    queueMethod.Invoke(drawer, new object[] { "speed", "2.5", null });

                    Assert(!engine.Scene(ScreenKeys.BoWei).WallpaperProps.ContainsKey("speed"),
                        "Property should still be buffered before debounce flush");

                    drawer.FlushPendingWpeProps();
                    string flushedVal;
                    Assert(engine.Scene(ScreenKeys.BoWei).WallpaperProps.TryGetValue("speed", out flushedVal) && flushedVal == "2.5",
                        "FlushPendingWpeProps did not apply buffered property to engine");
                    Assert(sceneChangedCount == 1, "FlushPendingWpeProps should notify SceneChanged once, got " + sceneChangedCount);

                    // Second flush must be a no-op
                    drawer.FlushPendingWpeProps();
                    Assert(sceneChangedCount == 1, "Second FlushPendingWpeProps should be a no-op");

                    // 1b. ApplySingleWpeProp must merge buffered slider props and cancel pending debounce timer
                    MethodInfo applyMethod = typeof(LcdFusion.UI.EditDrawerView).GetMethod(
                        "ApplySingleWpeProp", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert(applyMethod != null, "ApplySingleWpeProp method missing");
                    queueMethod.Invoke(drawer, new object[] { "speed", "1.5", null });
                    queueMethod.Invoke(drawer, new object[] { "scale", "0.8", null });
                    applyMethod.Invoke(drawer, new object[] { "speed", "3.0", null });
                    // Wait beyond 40ms debounce window and pump dispatcher: stale 1.5 must NOT overwrite 3.0
                    System.Threading.Thread.Sleep(60);
                    PumpDispatcherOnce();
                    string speedAfterApply, scaleAfterApply;
                    Assert(engine.Scene(ScreenKeys.BoWei).WallpaperProps.TryGetValue("speed", out speedAfterApply) && speedAfterApply == "3.0",
                        "ApplySingleWpeProp value was overwritten by stale debounce timer: " + speedAfterApply);
                    Assert(engine.Scene(ScreenKeys.BoWei).WallpaperProps.TryGetValue("scale", out scaleAfterApply) && scaleAfterApply == "0.8",
                        "ApplySingleWpeProp dropped sibling buffered WPE property: " + scaleAfterApply);

                    // 1c. RebuildParams must flush pending WPE props before reading scene
                    MethodInfo rebuildParamsMethod = typeof(LcdFusion.UI.EditDrawerView).GetMethod(
                        "RebuildParams", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert(rebuildParamsMethod != null, "RebuildParams method missing");
                    queueMethod.Invoke(drawer, new object[] { "speed", "4.2", null });
                    rebuildParamsMethod.Invoke(drawer, null);
                    string speedAfterRebuild;
                    Assert(engine.Scene(ScreenKeys.BoWei).WallpaperProps.TryGetValue("speed", out speedAfterRebuild) && speedAfterRebuild == "4.2",
                        "RebuildParams did not flush pending WPE props before rebuilding controls");

                    // 2. Bounded concurrency thumbnail decode queue
                    int active = 0;
                    int maxConcurrent = 0;
                    int decodeCalls = 0;
                    var dummyBmp = System.Windows.Media.Imaging.BitmapSource.Create(
                        2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8);
                    dummyBmp.Freeze();

                    drawer._thumbDecoder = path =>
                    {
                        int cur = System.Threading.Interlocked.Increment(ref active);
                        while (true)
                        {
                            int prev = maxConcurrent;
                            if (cur <= prev) break;
                            if (System.Threading.Interlocked.CompareExchange(ref maxConcurrent, cur, prev) == prev) break;
                        }
                        System.Threading.Interlocked.Increment(ref decodeCalls);
                        System.Threading.Thread.Sleep(20);
                        System.Threading.Interlocked.Decrement(ref active);
                        if (path.EndsWith("fail.png", StringComparison.OrdinalIgnoreCase)) return null;
                        return dummyBmp;
                    };

                    FieldInfo genField = typeof(LcdFusion.UI.EditDrawerView).GetField(
                        "_gridGeneration", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert(genField != null, "_gridGeneration field missing");
                    int gen = (int)genField.GetValue(drawer);

                    var boxes = new List<System.Windows.Controls.Border>();
                    for (int i = 0; i < 12; i++)
                    {
                        var box = new System.Windows.Controls.Border();
                        boxes.Add(box);
                        drawer.QueueAsyncThumbDecode(@"C:\fake\thumb_" + i + ".png", box, gen);
                    }
                    var failBox = new System.Windows.Controls.Border();
                    drawer.QueueAsyncThumbDecode(@"C:\fake\fail.png", failBox, gen);

                    // Pump Dispatcher until all 13 decodes complete (max 3 seconds)
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 3000)
                    {
                        PumpDispatcherOnce();
                        bool allDone = true;
                        for (int i = 0; i < boxes.Count; i++)
                        {
                            if (!(boxes[i].Background is System.Windows.Media.ImageBrush)) { allDone = false; break; }
                        }
                        if (allDone && System.Threading.Volatile.Read(ref decodeCalls) >= 13 && System.Threading.Volatile.Read(ref active) == 0)
                            break;
                        System.Threading.Thread.Sleep(10);
                    }

                    Assert(maxConcurrent >= 1 && maxConcurrent <= 3,
                        "Thumbnail decode concurrency exceeded bound (expected 1..3, got " + maxConcurrent + ")");
                    Assert(decodeCalls == 13, "Expected 13 decode calls, got " + decodeCalls);
                    for (int i = 0; i < boxes.Count; i++)
                        Assert(boxes[i].Background is System.Windows.Media.ImageBrush, "Box " + i + " did not receive decoded thumbnail");
                    Assert(!(failBox.Background is System.Windows.Media.ImageBrush), "Failed decode should not apply ImageBrush");

                    // 2b. Null targetBox (even for cached path) and stale generation must be safely ignored
                    drawer.QueueAsyncThumbDecode(@"C:\fake\thumb_0.png", null, gen);
                    drawer.QueueAsyncThumbDecode(@"C:\fake\should_not_run.png", new System.Windows.Controls.Border(), gen - 1);
                    PumpDispatcherOnce();
                    Assert(decodeCalls == 13, "Null box or stale generation should not trigger decode, got " + decodeCalls);

                    // 3. Stale generation items sitting in queue must be skipped without decoding
                    int callsBeforeStale = decodeCalls;
                    for (int i = 0; i < 12; i++)
                        drawer.QueueAsyncThumbDecode(@"C:\fake\stale_" + i + ".png", new System.Windows.Controls.Border(), gen);
                    // Bump generation immediately while up to 3 are in-flight and >= 9 are queued
                    genField.SetValue(drawer, gen + 1);

                    sw.Restart();
                    while (sw.ElapsedMilliseconds < 2000)
                    {
                        PumpDispatcherOnce();
                        if (System.Threading.Volatile.Read(ref active) == 0)
                        {
                            // Wait one extra pump cycle to ensure queue drained
                            System.Threading.Thread.Sleep(30);
                            PumpDispatcherOnce();
                            if (System.Threading.Volatile.Read(ref active) == 0) break;
                        }
                        System.Threading.Thread.Sleep(10);
                    }

                    int staleDecoded = decodeCalls - callsBeforeStale;
                    Assert(staleDecoded <= 3, "Stale queued thumbnails should be skipped (expected <= 3 in-flight, decoded " + staleDecoded + ")");

                    // 4. CancelPendingThumbDecodes clears queued work immediately and deduplicates re-requested in-flight path
                    int callsBeforeCancel = decodeCalls;
                    int curGen = (int)genField.GetValue(drawer);
                    for (int i = 0; i < 12; i++)
                        drawer.QueueAsyncThumbDecode(@"C:\fake\cancel_" + i + ".png", new System.Windows.Controls.Border(), curGen);
                    drawer.CancelPendingThumbDecodes();

                    FieldInfo queueField = typeof(LcdFusion.UI.EditDrawerView).GetField(
                        "_thumbDecodeQueue", BindingFlags.Instance | BindingFlags.NonPublic);
                    FieldInfo pendingField = typeof(LcdFusion.UI.EditDrawerView).GetField(
                        "_pendingThumbs", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert(((System.Collections.ICollection)queueField.GetValue(drawer)).Count == 0,
                        "CancelPendingThumbDecodes must clear _thumbDecodeQueue immediately");
                    Assert(((System.Collections.ICollection)pendingField.GetValue(drawer)).Count == 0,
                        "CancelPendingThumbDecodes must clear _pendingThumbs immediately");

                    // Re-request cancel_0 (currently in-flight) in the new generation: must NOT trigger a 2nd decode yet must deliver brush
                    int nextGen = (int)genField.GetValue(drawer);
                    var reattachedBox = new System.Windows.Controls.Border();
                    drawer.QueueAsyncThumbDecode(@"C:\fake\cancel_0.png", reattachedBox, nextGen);

                    sw.Restart();
                    while (sw.ElapsedMilliseconds < 2000)
                    {
                        PumpDispatcherOnce();
                        if (reattachedBox.Background is System.Windows.Media.ImageBrush && System.Threading.Volatile.Read(ref active) == 0)
                        {
                            System.Threading.Thread.Sleep(30);
                            PumpDispatcherOnce();
                            if (System.Threading.Volatile.Read(ref active) == 0) break;
                        }
                        System.Threading.Thread.Sleep(10);
                    }
                    int cancelDecoded = decodeCalls - callsBeforeCancel;
                    Assert(cancelDecoded <= 3, "CancelPendingThumbDecodes should prevent queued items from decoding (decoded " + cancelDecoded + ")");
                    Assert(reattachedBox.Background is System.Windows.Media.ImageBrush,
                        "Re-requested in-flight thumbnail did not deliver decoded ImageBrush to new generation Border");
                }
                catch (Exception ex) { caught = ex; }
                finally
                {
                    engine.Shutdown();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join(8000);
            if (caught != null) throw caught;
        }

        private static void PumpDispatcherOnce()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ContextIdle,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        private static void TestOverviewStageUpdateAllCardBezels()
        {
            Exception caught = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    System.Windows.ResourceDictionary dict = Theme.Build();
                    var overview = new LcdFusion.UI.OverviewStageView();
                    overview.Resources.MergedDictionaries.Add(dict);

                    var vms = new List<LcdFusion.UI.ScreenViewModel>
                    {
                        new LcdFusion.UI.ScreenViewModel { ScreenKey = ScreenKeys.Valkyrie, ShortName = "Valkyrie", CanvasWidth = 960, CanvasHeight = 360, IsPoweredOn = true, RoundMask = false },
                        new LcdFusion.UI.ScreenViewModel { ScreenKey = ScreenKeys.BoWei, ShortName = "BoWei", CanvasWidth = 480, CanvasHeight = 480, IsPoweredOn = true, RoundMask = true }
                    };
                    overview.SetScreens(vms, hasInitialScan: true, vendorBusy: false);

                    // Measure/Arrange wide (900px, 2 columns -> bezel capped at 290)
                    overview.Measure(new System.Windows.Size(900, 600));
                    overview.Arrange(new System.Windows.Rect(0, 0, 900, 600));
                    overview.UpdateLayout();

                    FieldInfo cardsField = typeof(LcdFusion.UI.OverviewStageView).GetField("_cards", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert(cardsField != null, "_cards field missing");
                    var cards = cardsField.GetValue(overview) as System.Collections.IList;
                    Assert(cards != null && cards.Count == 2, "Expected 2 cards");

                    object card0 = cards[0];
                    var root0 = (System.Windows.Controls.Border)card0.GetType().GetField("Root").GetValue(card0);
                    var title0 = (System.Windows.Controls.TextBlock)card0.GetType().GetField("Title").GetValue(card0);
                    var bezel0 = (System.Windows.Controls.Border)card0.GetType().GetField("Bezel").GetValue(card0);
                    var content0 = (System.Windows.UIElement)bezel0.Child;

                    // 2 screens on 900x600 (1 row) -> adaptive stage fill + enlarged bezel
                    Assert(root0.Height > 450, "2-screen single-row card should fill stage height, got " + root0.Height);
                    double wideW = bezel0.Width;
                    Assert(wideW > 300, "2-screen wide bezel should scale up beyond 290px, got " + wideW);
                    System.Windows.Media.Geometry clipBefore = content0.Clip;
                    Assert(clipBefore != null && clipBefore.IsFrozen, "Bezel clip geometry should be created and frozen");

                    // Mutate Title text as a sentinel: UpdateAllCardBezels must NOT touch Title text
                    title0.Text = "SENTINEL";
                    overview.UpdateAllCardBezels();
                    Assert(title0.Text == "SENTINEL", "UpdateAllCardBezels must not re-sync card text/tooltips");
                    Assert(object.ReferenceEquals(content0.Clip, clipBefore),
                        "UpdateAllCardBezels at unchanged size should be a zero-allocation no-op");

                    // Vertical-only resize in 2-screen single-row mode adapts card height without re-syncing text
                    double preVertH = root0.Height;
                    overview.Measure(new System.Windows.Size(900, 450));
                    overview.Arrange(new System.Windows.Rect(0, 0, 900, 450));
                    overview.UpdateLayout();
                    Assert(root0.Height < preVertH, "Single-row card height should adapt on vertical resize");
                    Assert(title0.Text == "SENTINEL", "Vertical resize must not re-sync card text");

                    // Resize narrow (320px, 1 column -> 2 rows -> compact 256px card + narrower bezel)
                    overview.Measure(new System.Windows.Size(320, 600));
                    overview.Arrange(new System.Windows.Rect(0, 0, 320, 600));
                    overview.UpdateLayout();
                    Assert(root0.Height == 256.0, "Narrow 1-column 2-row mode should revert to 256px card height, got " + root0.Height);
                    Assert(bezel0.Width < wideW, "Bezel width should shrink on narrow stage (wide=" + wideW + ", narrow=" + bezel0.Width + ")");
                    Assert(title0.Text == "SENTINEL", "OnStageSizeChanged must call UpdateAllCardBezels, not full RefreshAllCards");

                    // Rotation (960x360 -> 360x960) and RoundMask toggle must invalidate cached bezel geometry
                    double preRotW = bezel0.Width;
                    double preRotH = bezel0.Height;
                    vms[0].CanvasWidth = 360;
                    vms[0].CanvasHeight = 960;
                    overview.UpdateAllCardBezels();
                    Assert(bezel0.Height > preRotH && bezel0.Width < preRotW,
                        "UpdateAllCardBezels did not update dimensions after 90-deg rotation");

                    vms[0].RoundMask = true;
                    overview.UpdateAllCardBezels();
                    Assert(content0.Clip is System.Windows.Media.EllipseGeometry && content0.Clip.IsFrozen,
                        "UpdateAllCardBezels did not switch clip to frozen EllipseGeometry when RoundMask toggled on");

                    // 3 screens -> multi-row compact mode (256px cards), vertical-only resize is a zero-allocation no-op
                    vms.Add(new LcdFusion.UI.ScreenViewModel { ScreenKey = ScreenKeys.Thermalright, ShortName = "Thermalright", CanvasWidth = 320, CanvasHeight = 240, IsPoweredOn = true });
                    overview.SetScreens(vms, hasInitialScan: true, vendorBusy: false);
                    overview.Measure(new System.Windows.Size(900, 600));
                    overview.Arrange(new System.Windows.Rect(0, 0, 900, 600));
                    overview.UpdateLayout();

                    var cards3 = cardsField.GetValue(overview) as System.Collections.IList;
                    Assert(cards3 != null && cards3.Count == 3, "Expected 3 cards");
                    var root3 = (System.Windows.Controls.Border)cards3[0].GetType().GetField("Root").GetValue(cards3[0]);
                    var bezel3 = (System.Windows.Controls.Border)cards3[0].GetType().GetField("Bezel").GetValue(cards3[0]);
                    var content3 = (System.Windows.UIElement)bezel3.Child;
                    Assert(root3.Height == 256.0, "3-screen multi-row mode should use 256px card height, got " + root3.Height);
                    System.Windows.Media.Geometry multiClipBefore = content3.Clip;
                    overview.Measure(new System.Windows.Size(900, 480));
                    overview.Arrange(new System.Windows.Rect(0, 0, 900, 480));
                    overview.UpdateLayout();
                    Assert(object.ReferenceEquals(content3.Clip, multiClipBefore),
                        "Vertical-only resize in multi-row mode should not reallocate bezel clip geometry");
                }
                catch (Exception ex) { caught = ex; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join(5000);
            if (caught != null) throw caught;
        }

        private static void TestOverviewCollapsedToVisiblePreservesCardHeight()
        {
            Exception caught = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    System.Windows.ResourceDictionary dict = Theme.Build();
                    var overview = new LcdFusion.UI.OverviewStageView();
                    overview.Resources.MergedDictionaries.Add(dict);

                    var vms = new List<LcdFusion.UI.ScreenViewModel>
                    {
                        new LcdFusion.UI.ScreenViewModel { ScreenKey = ScreenKeys.Valkyrie, ShortName = "Valkyrie", CanvasWidth = 960, CanvasHeight = 360, IsPoweredOn = true },
                        new LcdFusion.UI.ScreenViewModel { ScreenKey = ScreenKeys.BoWei, ShortName = "BoWei", CanvasWidth = 480, CanvasHeight = 480, IsPoweredOn = true }
                    };
                    overview.SetScreens(vms, hasInitialScan: true, vendorBusy: false);

                    // 1. Initial visible layout at 1200x800 -> cardHeight = 800 - (14+18+16) = 752
                    overview.Measure(new System.Windows.Size(1200, 800));
                    overview.Arrange(new System.Windows.Rect(0, 0, 1200, 800));
                    overview.UpdateLayout();

                    FieldInfo cardsField = typeof(LcdFusion.UI.OverviewStageView).GetField("_cards", BindingFlags.Instance | BindingFlags.NonPublic);
                    var cards = (System.Collections.IList)cardsField.GetValue(overview);
                    var root0 = (System.Windows.Controls.Border)cards[0].GetType().GetField("Root").GetValue(cards[0]);
                    Assert(root0.Height == 752.0, "Expected 752px card height at 1200x800, got " + root0.Height);

                    // 2. Simulate entering Edit Mode: OverviewStageView collapses (ActualWidth/Height become 0)
                    overview.Visibility = System.Windows.Visibility.Collapsed;
                    overview.Measure(new System.Windows.Size(1200, 800));
                    overview.Arrange(new System.Windows.Rect(0, 0, 0, 0));
                    overview.UpdateLayout();

                    // 3. Simulate ExitEditMode calling RefreshAllCards() while still Collapsed:
                    //    must keep cached 752px height instead of falling back to 512px!
                    overview.RefreshAllCards();
                    Assert(root0.Height == 752.0, "RefreshAllCards while Collapsed fell back to stale height: " + root0.Height);

                    // 4. Restore Visible at same size (1200x800): height stays 752px immediately on Measure
                    overview.Visibility = System.Windows.Visibility.Visible;
                    overview.Measure(new System.Windows.Size(1200, 800));
                    Assert(root0.Height == 752.0, "Returning to Visible at same size changed card height: " + root0.Height);
                    overview.Arrange(new System.Windows.Rect(0, 0, 1200, 800));
                    overview.UpdateLayout();
                    Assert(root0.Height == 752.0, "Card height drifted after Arrange: " + root0.Height);

                    // 5. Collapse again, then restore Visible at a resized stage (1000x650):
                    //    MeasureOverride must compute 602px BEFORE Arrange/Render (zero frame-0 stretch)
                    overview.Visibility = System.Windows.Visibility.Collapsed;
                    overview.Measure(new System.Windows.Size(1000, 650));
                    overview.Arrange(new System.Windows.Rect(0, 0, 0, 0));
                    overview.UpdateLayout();

                    overview.Visibility = System.Windows.Visibility.Visible;
                    overview.Measure(new System.Windows.Size(1000, 650));
                    Assert(root0.Height == 602.0, "MeasureOverride should update card height to 602px before Arrange, got " + root0.Height);
                }
                catch (Exception ex) { caught = ex; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join(5000);
            if (caught != null) throw caught;
        }

        private static void TestSensorSmoother()
        {
            var smoother = new SensorService.SensorSmoother();

            // 1. First reading seeds immediately at true value
            var r0 = new SensorReading { Available = true, HasCpuTemp = true, CpuTempC = 45.0, HasGpuTemp = true, GpuTempC = 40.0 };
            smoother.Apply(r0, 1000);
            Assert(Math.Abs(r0.CpuTempC - 45.0) < 0.01, "Initial CPU temp should seed immediately, got " + r0.CpuTempC);

            // 2. Single-sample boost spike (45 -> 72 -> 46) is rejected by median-of-3
            var rSpike = new SensorReading { Available = true, HasCpuTemp = true, CpuTempC = 72.0 };
            smoother.Apply(rSpike, 2500);
            Assert(Math.Abs(rSpike.CpuTempC - 45.0) < 0.1, "Single-sample CPU temp spike should be filtered, got " + rSpike.CpuTempC);

            var rAfter = new SensorReading { Available = true, HasCpuTemp = true, CpuTempC = 46.0 };
            smoother.Apply(rAfter, 4000);
            Assert(rAfter.CpuTempC >= 45.0 && rAfter.CpuTempC <= 46.0, "Post-spike CPU temp should remain calm, got " + rAfter.CpuTempC);

            // 3. Sustained load smoothly converges toward 80C
            double last = rAfter.CpuTempC;
            for (int i = 0; i < 8; i++)
            {
                var rLoad = new SensorReading { Available = true, HasCpuTemp = true, CpuTempC = 80.0 };
                smoother.Apply(rLoad, 5500 + i * 1500);
                Assert(rLoad.CpuTempC >= last - 0.01, "Sustained load temp should rise monotonically");
                last = rLoad.CpuTempC;
            }
            Assert(last > 75.0 && last <= 80.1, "Sustained load should converge toward 80C, got " + last);

            // 4. Stale gap (>10s) resets smoother immediately to fresh reading
            var rFresh = new SensorReading { Available = true, HasCpuTemp = true, CpuTempC = 38.0 };
            smoother.Apply(rFresh, 40000);
            Assert(Math.Abs(rFresh.CpuTempC - 38.0) < 0.01, "Stale gap should reset smoother to fresh temp, got " + rFresh.CpuTempC);
        }

        private static void TestWallpaperSliderPrecision()
        {
            string dir = Path.Combine(Path.GetTempPath(), "lcdfusion_wpe_slider_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string json = @"{
  ""title"": ""Slider Precision Test"",
  ""type"": ""web"",
  ""file"": ""index.html"",
  ""general"": {
    ""properties"": {
      ""int_default"": { ""type"": ""slider"", ""text"": ""Opacity"", ""min"": 0, ""max"": 100, ""value"": 50 },
      ""int_step"":    { ""type"": ""slider"", ""text"": ""Scale"", ""min"": 0, ""max"": 100, ""step"": 5, ""fraction"": false, ""value"": 50 },
      ""frac_p1"":     { ""type"": ""slider"", ""text"": ""Speed"", ""min"": 0, ""max"": 5, ""fraction"": true, ""precision"": 1, ""value"": 1.5 },
      ""frac_step"":   { ""type"": ""slider"", ""text"": ""Step"", ""min"": 0, ""max"": 2, ""fraction"": true, ""precision"": 2, ""step"": 0.25, ""value"": 0.5 }
    }
  }
}";
                File.WriteAllText(Path.Combine(dir, "project.json"), json, Encoding.UTF8);
                File.WriteAllText(Path.Combine(dir, "index.html"), "<html></html>", Encoding.UTF8);

                WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(dir);
                Assert(entry != null && entry.Properties.Count == 4, "Expected 4 slider properties");

                var byKey = new Dictionary<string, WallpaperPropertyDef>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in entry.Properties) byKey[p.Key] = p;

                // 1. Default slider without "fraction": true -> integer (precision 0, step 1)
                Assert(!byKey["int_default"].Fraction && byKey["int_default"].Precision == 0 && byKey["int_default"].Step == 1.0,
                    "Default WPE slider should be integer step=1, got frac=" + byKey["int_default"].Fraction + " step=" + byKey["int_default"].Step);
                Assert(byKey["int_default"].FormatValue(42.739) == "43", "Integer slider should format as integer, got " + byKey["int_default"].FormatValue(42.739));

                // 2. Explicit integer step=5
                Assert(!byKey["int_step"].Fraction && byKey["int_step"].Step == 5.0, "Expected step=5");
                Assert(byKey["int_step"].FormatValue(43.2) == "45", "Expected snap to 45, got " + byKey["int_step"].FormatValue(43.2));

                // 3. Fractional precision=1 -> step=0.1
                Assert(byKey["frac_p1"].Fraction && byKey["frac_p1"].Precision == 1 && Math.Abs(byKey["frac_p1"].Step - 0.1) < 1e-6,
                    "Expected fraction precision=1 step=0.1");
                Assert(byKey["frac_p1"].FormatValue(1.46) == "1.5", "Expected 1.5, got " + byKey["frac_p1"].FormatValue(1.46));

                // 4. Fractional step=0.25
                Assert(byKey["frac_step"].Fraction && Math.Abs(byKey["frac_step"].Step - 0.25) < 1e-6, "Expected step=0.25");
                Assert(byKey["frac_step"].FormatValue(0.68) == "0.75", "Expected snap to 0.75, got " + byKey["frac_step"].FormatValue(0.68));

                // 5. Typed map emits int for integer slider and double for fractional slider
                var typed = WallpaperCatalog.ConvertPropsToTypedMap(
                    new Dictionary<string, string> { { "int_default", "42.6" }, { "frac_p1", "1.46" } },
                    entry.Properties);
                Assert(typed["int_default"] is int && (int)typed["int_default"] == 43, "Integer slider should convert to int 43");
                Assert(typed["frac_p1"] is double && Math.Abs((double)typed["frac_p1"] - 1.5) < 1e-6, "Fractional slider should convert to double 1.5");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
