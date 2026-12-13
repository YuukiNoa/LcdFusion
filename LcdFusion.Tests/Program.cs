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
            Run("DeviceRegistry_MatchesAll19Factories", TestDeviceRegistryMatching);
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
            Run("RoundMask_NonSquarePreviewIsCentered", TestRoundMaskNonSquarePreviewCentered);
            Run("SensorService_NaNResilienceAndCpuPowerScoring", TestSensorNaNAndCpuPowerScore);
            Run("ProfileService_AtomicBackupRecoveryAndBlobStorage", TestProfileServiceAtomicAndSanitize);
            Run("Drivers_ThermaltakeHongtaiTuringRevCAndCompositeDedup", TestDriverFixesRegressions);
            Run("AsyncDriverHost_NonBlockingPushCoalesceAndPanelEvent", TestAsyncDriverHostNonBlockingAndBackoff);
            Run("PixelEncoders_FastIntoAndTiledRotation", TestPixelEncodersFastPathsAndRotation);
            Run("GifState_FrameSequenceAndPostSleepClamp", TestGifStateFrameSequenceAndSleepClamp);
            Run("AutoStartService_TaskXmlAndMatcher", TestAutoStartXmlAndMatcher);
            Run("WallpaperFrameSource_LogicalSizeAndResizeWatchdog", TestWallpaperLogicalSizeAndResizeWatchdog);
            Run("WallpaperCatalog_SystemTextJsonTrailingCommaAndComments", TestWallpaperCatalogSystemTextJson);
            Run("WallpaperIpc_SddlSharedMemoryAndWpeMockEndToEnd", TestWallpaperIpcSddlAndMockEndToEnd);
            Run("AutoStart_DotNet8ExePathNotDll", TestAutoStartExePathNotDll);
            Run("AsyncDriverHost_ContinuousRefreshAndBrightnessWake", TestAsyncDriverHostRefreshAndBrightnessWake);
            Run("UsbValkyrieMs9132_UyvyAndBgr888FrameEncoding", TestUsbValkyrieMs9132FrameEncodingAndPanelConfig);
            Run("UsbBoWeiWinUsb_BayerDitheredBgr565AndBrightness", TestUsbBoWeiWinUsbBayerAndBrightness);
            Run("UsbThermalrightTrofeo_PacketizeAndVariantDetection", TestUsbThermalrightTrofeoPacketizeAndVariant);
            Run("AsyncDriverHost_HighFreqPushBgraNoTearing", TestAsyncDriverHostNoBgraTearing);
            Run("ContentEngine_SinglePreviewSeqAndMultiDirectSeq", TestSinglePreviewSeqAndMultiDirectSeq);
            Run("ProfileService_FailedBlobMoveAndOrphanCleanup", TestProfileServiceBlobFailureAndOrphanCleanup);
            Run("AppLogger_ConcurrentFlushSafety", TestAppLoggerConcurrentFlush);
            Run("SensorSmoother_PowerNaNAndOutOfRangeSanitization", TestSensorSmootherPowerSanitization);
            Run("Transports_ExplicitSerialRejectsFallback", TestTransportsExplicitSerialRejectsFallback);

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
                Console.WriteLine("[FAIL] " + name + " -> " + ex.ToString());
            }
        }

        private static void RunSta(Action body, int timeoutMs = 8000)
        {
            Exception caught = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    body();
                }
                catch (Exception ex) { caught = ex; }
                finally
                {
                    try { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); } catch { }
                }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            Assert(thread.Join(timeoutMs), "STA test thread timed out after " + timeoutMs + "ms");
            if (caught != null) throw caught;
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
                new DetectedHardwareCandidate { Vid = 0x345F, Pid = 0x9132, UsbSerial = "VK1", PnpDeviceId = @"USB\VID_345F&PID_9132\VK1", ConfigManagerErrorCode = 10 },
                new DetectedHardwareCandidate { Vid = 0x374A, Pid = 0xA005, UsbSerial = "BW1", PnpDeviceId = @"USB\VID_374A&PID_A005\BW1" },
                new DetectedHardwareCandidate { Vid = 0x0416, Pid = 0x5408, UsbSerial = "TR1", PnpDeviceId = @"USB\VID_0416&PID_5408\TR1" },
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
            Assert(regs.Count == 19, "Expected 19 matched registrations across all factories, got " + regs.Count);

            DriverRegistration valk = regs.Find(r => r.ProtocolId == UsbValkyrieMs9132Driver.ProtocolName);
            Assert(valk != null && valk.ScreenKey == ScreenKeys.Valkyrie && valk.ErrorCode == 10,
                "First Valkyrie registration must keep legacy ScreenKey 'valkyrie' and propagate ErrorCode");

            DriverRegistration bowei = regs.Find(r => r.ProtocolId == UsbBoWeiWinUsbDriver.ProtocolName);
            Assert(bowei != null && bowei.ScreenKey == ScreenKeys.BoWei,
                "First BoWei registration must keep legacy ScreenKey 'bowei'");

            DriverRegistration thermal = regs.Find(r => r.ProtocolId == UsbThermalrightTrofeoDriver.ProtocolName);
            Assert(thermal != null && thermal.ScreenKey == ScreenKeys.Thermalright,
                "First Thermalright Trofeo registration must keep legacy ScreenKey 'thermalright'");

            DriverRegistration udisp = regs.Find(r => r.ProtocolId == "usb-udisp");
            Assert(udisp != null && udisp.NeedsWinUsbBind, "udisp with error code 28 should flag NeedsWinUsbBind");

            // Multi-instance check: 2nd unit of Valkyrie / BoWei / Thermalright gets "<key>:<serial>"
            var multi = new List<DetectedHardwareCandidate>
            {
                new DetectedHardwareCandidate { Vid = 0x345F, Pid = 0x9132, UsbSerial = "VK1" },
                new DetectedHardwareCandidate { Vid = 0x345F, Pid = 0x9132, UsbSerial = "VK2" },
                new DetectedHardwareCandidate { Vid = 0x374A, Pid = 0xA005, UsbSerial = "BW1" },
                new DetectedHardwareCandidate { Vid = 0x374A, Pid = 0xA005, UsbSerial = "BW2" },
                new DetectedHardwareCandidate { Vid = 0x0416, Pid = 0x5408, UsbSerial = "TR1" },
                new DetectedHardwareCandidate { Vid = 0x0416, Pid = 0x5408, UsbSerial = "TR2" },
            };
            List<DriverRegistration> multiRegs = DeviceRegistry.MatchAll(multi);
            Assert(multiRegs.Count == 6, "Expected 6 registrations for 3x2 dual units, got " + multiRegs.Count);
            Assert(multiRegs.Exists(r => r.ScreenKey == ScreenKeys.Valkyrie) && multiRegs.Exists(r => r.ScreenKey == ScreenKeys.Valkyrie + ":VK2"),
                "Dual Valkyrie ScreenKeys mismatch");
            Assert(multiRegs.Exists(r => r.ScreenKey == ScreenKeys.BoWei) && multiRegs.Exists(r => r.ScreenKey == ScreenKeys.BoWei + ":BW2"),
                "Dual BoWei ScreenKeys mismatch");
            Assert(multiRegs.Exists(r => r.ScreenKey == ScreenKeys.Thermalright) && multiRegs.Exists(r => r.ScreenKey == ScreenKeys.Thermalright + ":TR2"),
                "Dual Thermalright ScreenKeys mismatch");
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
            byte[] frame = UsbValkyrieMs9132Driver.BuildBgr888Frame(bgra, 376, 4, clamp0xFF: true, frame: null);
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

            Assert(DashboardRenderer.Presets.Length == 12, "Expected 12 built-in C# dashboard presets, got " + DashboardRenderer.Presets.Length);
            Assert(DashboardRenderer.GetAllPresets().Count == 12, "GetAllPresets should return 12 built-in presets");
            Assert(DashboardRenderer.NormalizeId("earth-3d") == DashboardRenderer.DefaultId, "Removed earth-3d must normalize to DefaultId");

            Color accent = Color.FromArgb(94, 139, 255);
            foreach (DashboardPresetInfo preset in DashboardRenderer.Presets)
            {
                Assert(!string.Equals(preset.Id, "earth-3d", StringComparison.OrdinalIgnoreCase), "earth-3d must be removed");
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

                // Verify tiny canvas (24x24) and null/NaN SensorReading never throw (e.g. ThermalBars barW / RingGauge NaN)
                var nanSensors = new SensorReading
                {
                    Available = true,
                    HasCpuTemp = true, CpuTempC = double.NaN,
                    HasCpuLoad = true, CpuLoad = double.PositiveInfinity,
                    HasGpuTemp = true, GpuTempC = double.NaN,
                    HasGpuLoad = true, GpuLoad = double.NaN,
                    HasRamLoad = true, RamLoad = double.NaN,
                    CpuCoreLoads = new double[] { double.NaN, 50, double.PositiveInfinity, 10 }
                };
                using (var tinyBmp = new Bitmap(24, 24, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (Graphics g = Graphics.FromImage(tinyBmp))
                    DashboardRenderer.Render(g, preset.Id, nanSensors, accent, 24, 24, false);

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
            RunSta(() =>
            {
                var engine = new ContentEngine();
                TrayMenuWindow tray = null;
                try
                {
                    System.Windows.ResourceDictionary dict = Theme.Build();
                    Assert(dict != null && dict.Contains("Bg") && dict.Contains("GhostIconBtn") && dict.Contains("LedDotBtn") && dict.Contains("SegTabBtnActive"),
                        "Theme ResourceDictionary missing expected v2 keys");
                    Assert(object.ReferenceEquals(dict, Theme.Shared), "Theme.Build() should reuse thread-local Theme.Shared");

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
                    tray = new TrayMenuWindow(trayItems, k => false, () => { }, () => { });
                    Assert(tray.Content != null, "TrayMenuWindow content missing");
                }
                finally
                {
                    if (tray != null) tray.SafeClose();
                    engine.Shutdown();
                }
            });
        }

        private static void TestLoopSleepAndPoweredOffFocusPreview()
        {
            // 1. Multi-preview idle dashboard (next preview due in 900ms) must sleep full 900ms (no 50ms idle spin)
            int idleSleep = ContentEngine.ComputeLoopSleepMs(
                streamWaitMs: long.MaxValue, anyFastStream: false,
                previewActive: true, previewWaitMs: 900, anyFastPreview: false);
            Assert(idleSleep == 900, "Idle dashboard multi-preview should sleep 900ms, got " + idleSleep);

            // 2. Dynamic screen streaming 30fps while minimized (no preview) must sleep <= 12ms
            int dynFastSleep = ContentEngine.ComputeLoopSleepMs(
                streamWaitMs: 10, anyFastStream: true,
                previewActive: false, previewWaitMs: long.MaxValue, anyFastPreview: false);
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
            RunSta(() =>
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
            });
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
            RunSta(() =>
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
            });
        }

        private static void TestEditDrawerFlushAndBoundedThumbQueue()
        {
            RunSta(() =>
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
                finally
                {
                    engine.Shutdown();
                }
            }, 10000);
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
            RunSta(() =>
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
            });
        }

        private static void TestOverviewCollapsedToVisiblePreservesCardHeight()
        {
            RunSta(() =>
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
            });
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

        private static System.Windows.Media.Imaging.WriteableBitmap CreateCenteredCircleTestBitmap(int w, int h)
        {
            var wb = new System.Windows.Media.Imaging.WriteableBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            int stride = w * 4;
            byte[] buf = new byte[stride * h];
            double cx = w * 0.5;
            double cy = h * 0.5;
            double r = Math.Min(w, h) * 0.5 - 1.0;
            double r2 = r * r;
            for (int y = 0; y < h; y++)
            {
                double dy = (y + 0.5) - cy;
                for (int x = 0; x < w; x++)
                {
                    double dx = (x + 0.5) - cx;
                    int idx = y * stride + x * 4;
                    bool inside = (dx * dx + dy * dy) <= r2;
                    buf[idx + 0] = 0;
                    buf[idx + 1] = inside ? (byte)255 : (byte)0; // bright green inside circle, black outside
                    buf[idx + 2] = 0;
                    buf[idx + 3] = 255;
                }
            }
            wb.WritePixels(new System.Windows.Int32Rect(0, 0, w, h), buf, stride, 0);
            return wb;
        }

        private static void AssertBezelCircleIsCenteredGreen(System.Windows.Controls.Border bezel, string label)
        {
            int rw = Math.Max(1, (int)Math.Round(bezel.ActualWidth));
            int rh = Math.Max(1, (int)Math.Round(bezel.ActualHeight));
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(rw, rh, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            var dv = new System.Windows.Media.DrawingVisual();
            using (System.Windows.Media.DrawingContext dc = dv.RenderOpen())
            {
                var vb = new System.Windows.Media.VisualBrush(bezel) { Stretch = System.Windows.Media.Stretch.None };
                dc.DrawRectangle(vb, null, new System.Windows.Rect(0, 0, rw, rh));
            }
            rtb.Render(dv);

            int stride = rw * 4;
            byte[] px = new byte[stride * rh];
            rtb.CopyPixels(px, stride, 0);

            int cx = rw / 2;
            int cy = rh / 2;
            int offset = Math.Max(4, (int)(Math.Min(rw, rh) * 0.28));
            int[,] pts = new int[,]
            {
                { cx, cy },
                { cx - offset, cy },
                { cx + offset, cy },
                { cx, cy - offset },
                { cx, cy + offset }
            };
            for (int i = 0; i < pts.GetLength(0); i++)
            {
                int x = pts[i, 0];
                int y = pts[i, 1];
                int idx = y * stride + x * 4;
                byte g = px[idx + 1];
                Assert(g > 200, label + " pixel (" + x + "," + y + ") expected green>200, got G=" + g);
            }
        }

        private static void TestRoundMaskNonSquarePreviewCentered()
        {
            RunSta(() =>
            {
                    System.Windows.ResourceDictionary dict = Theme.Build();
                    int[,] sizes = new int[,] { { 960, 360 }, { 360, 960 } };

                    for (int s = 0; s < sizes.GetLength(0); s++)
                    {
                        int cw = sizes[s, 0];
                        int ch = sizes[s, 1];
                        var wb = CreateCenteredCircleTestBitmap(cw, ch);
                        var vm = new LcdFusion.UI.ScreenViewModel
                        {
                            ScreenKey = ScreenKeys.Valkyrie,
                            ShortName = "Valkyrie",
                            CanvasWidth = cw,
                            CanvasHeight = ch,
                            IsPoweredOn = true,
                            RoundMask = true,
                            PreviewBitmap = wb
                        };

                        // 1. FocusStageView
                        var focus = new LcdFusion.UI.FocusStageView();
                        focus.Resources.MergedDictionaries.Add(dict);
                        focus.Bind(vm, null);
                        focus.Measure(new System.Windows.Size(700, 560));
                        focus.Arrange(new System.Windows.Rect(0, 0, 700, 560));
                        focus.UpdateLayout();
                        var focusBezel = (System.Windows.Controls.Border)typeof(LcdFusion.UI.FocusStageView)
                            .GetField("_bezel", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(focus);
                        AssertBezelCircleIsCenteredGreen(focusBezel, "FocusStageView " + cw + "x" + ch);

                        // 2. OverviewStageView
                        var overview = new LcdFusion.UI.OverviewStageView();
                        overview.Resources.MergedDictionaries.Add(dict);
                        overview.SetScreens(new List<LcdFusion.UI.ScreenViewModel> { vm }, hasInitialScan: true, vendorBusy: false);
                        overview.Measure(new System.Windows.Size(700, 560));
                        overview.Arrange(new System.Windows.Rect(0, 0, 700, 560));
                        overview.UpdateLayout();
                        var cards = (System.Collections.IList)typeof(LcdFusion.UI.OverviewStageView)
                            .GetField("_cards", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(overview);
                        var ovBezel = (System.Windows.Controls.Border)cards[0].GetType().GetField("Bezel").GetValue(cards[0]);
                        AssertBezelCircleIsCenteredGreen(ovBezel, "OverviewStageView " + cw + "x" + ch);
                    }
            }, 10000);
        }

        private static void TestSensorNaNAndCpuPowerScore()
        {
            // 1. ScoreCpuPowerName rejects unknown sensors (returns 0, not picked over Package/PPT)
            Assert(SensorService.ScoreCpuPowerName("cpu package") == 3, "CPU Package should score 3");
            Assert(SensorService.ScoreCpuPowerName("package power") == 2, "Package substring should score 2");
            Assert(SensorService.ScoreCpuPowerName("cpu ppt") == 1, "PPT should score 1");
            Assert(SensorService.ScoreCpuPowerName("dram") == 0, "Unrelated DRAM power sensor must score 0");
            Assert(SensorService.ScoreCpuPowerName("core #0") == 0, "Core power sensor must score 0");

            // 2. SensorSmoother tolerates NaN / Infinity without poisoning state
            var smoother = new SensorService.SensorSmoother();
            var r0 = new SensorReading { Available = true, HasCpuTemp = true, CpuTempC = 50.0, HasCpuLoad = true, CpuLoad = 25.0 };
            smoother.Apply(r0, 1000);

            var rNan = new SensorReading
            {
                Available = true,
                HasCpuTemp = true, CpuTempC = double.NaN,
                HasCpuLoad = true, CpuLoad = double.PositiveInfinity
            };
            smoother.Apply(rNan, 2500);
            Assert(!double.IsNaN(rNan.CpuTempC) && !double.IsInfinity(rNan.CpuTempC) && Math.Abs(rNan.CpuTempC - 50.0) < 0.1,
                "NaN CPU temp must not poison smoother, got " + rNan.CpuTempC);
            Assert(!double.IsNaN(rNan.CpuLoad) && !double.IsInfinity(rNan.CpuLoad),
                "Infinity CPU load must not poison smoother, got " + rNan.CpuLoad);
        }

        private static void TestProfileServiceAtomicAndSanitize()
        {
            // 1. GetRoundMask / GetRotation / GetBrightness are pure read-only (never mutate ScreenSettings)
            var s = new AppSettings();
            Assert(s.ScreenSettings.Count == 0, "Fresh AppSettings should have 0 entries");
            bool rm = s.GetRoundMask("usb-test:1");
            int rot = s.GetRotation("usb-test:1");
            int br = s.GetBrightness("usb-test:1");
            Assert(!rm && rot == 0 && br == 100 && s.ScreenSettings.Count == 0,
                "Read-only getters must not mutate ScreenSettings list");

            s.SetBrightness("usb-test:1", 75);
            AppSettings clone = s.DeepCloneForSave();
            s.SetBrightness("usb-test:1", 20);
            Assert(clone.GetBrightness("usb-test:1") == 75, "DeepCloneForSave must isolate subsequent UI mutations");

            // 2. Safe filename sanitization handles whitespace and Windows reserved device names
            MethodInfo safeMethod = typeof(ProfileService).GetMethod("Safe", BindingFlags.Static | BindingFlags.NonPublic);
            Assert(safeMethod != null, "ProfileService.Safe missing");
            Assert((string)safeMethod.Invoke(null, new object[] { "   " }) == "profile", "Whitespace name should normalize to profile");
            Assert(((string)safeMethod.Invoke(null, new object[] { "CON" })).StartsWith("_"), "Reserved name CON must be prefixed");
            Assert(((string)safeMethod.Invoke(null, new object[] { "nul." })).StartsWith("_"), "Reserved name nul. must be prefixed");

            // 3. Atomic XML write + .bak recovery on primary corruption
            string tmpDir = Path.Combine(Path.GetTempPath(), "LcdFusionProfileTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                string xmlPath = Path.Combine(tmpDir, "test-settings.xml");
                var v1 = new AppSettings { Lang = "en", BoWeiBrightness = 66 };
                var v2 = new AppSettings { Lang = "zh", BoWeiBrightness = 88 };
                Assert(ProfileService.WriteXmlAtomic(xmlPath, v1), "First atomic write failed");
                Assert(ProfileService.WriteXmlAtomic(xmlPath, v2), "Second atomic write failed");
                Assert(File.Exists(xmlPath + ".bak"), "Expected .bak file after overwrite");

                // Corrupt primary XML and verify fallback recovers v1 from .bak
                File.WriteAllText(xmlPath, "<corrupt-xml");
                AppSettings recovered = ProfileService.ReadXmlWithFallback<AppSettings>(xmlPath);
                Assert(recovered != null && recovered.BoWeiBrightness == 66 && recovered.Lang == "en",
                    "ReadXmlWithFallback did not recover .bak backup");

                // 4. Content-addressed media blob save/load + path traversal rejection (isolated in temp dir)
                string mediaDir = Path.Combine(tmpDir, "media");
                byte[] sample = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
                string blobRef = ProfileService.SaveMediaBlobInto(mediaDir, sample, "test.png");
                Assert(!string.IsNullOrEmpty(blobRef) && blobRef.EndsWith(".png"), "SaveMediaBlobInto failed");
                byte[] loaded = ProfileService.LoadMediaBlobFrom(mediaDir, blobRef);
                Assert(loaded != null && loaded.Length == sample.Length && loaded[7] == 8, "LoadMediaBlobFrom mismatch");
                Assert(ProfileService.LoadMediaBlobFrom(mediaDir, "..\\test-settings.xml") == null, "LoadMediaBlobFrom must reject path traversal");
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        private static void TestDriverFixesRegressions()
        {
            // 1. Thermaltake BuildControlReport with oversized body must not throw IndexOutOfRangeException
            string longBody = new string('A', 2000);
            byte[] ctrl = UsbThermaltakeDriver.BuildControlReport("POST cfg 1", longBody, 1);
            Assert(ctrl.Length == 1024 && ctrl[0] == 0x5A, "Oversized Thermaltake control report failed");

            // 2. Hongtai BuildPictureFrame rejects oversized JPEG (> 65530B) instead of overflowing 16-bit length
            bool threw = false;
            try { SerialHongtaiDriver.BuildPictureFrame(new byte[70000]); }
            catch (ArgumentException) { threw = true; }
            Assert(threw, "Hongtai BuildPictureFrame must reject JPEG > 65530 bytes");

            // 3. Turing rev.C 250-byte boundary workaround: 58-pixel single row -> 10 + 6 + 232 = 248B -> (248+2)%249 == 1
            //    Must emit redundant 1-pixel record BEFORE EF 69 so EF 69 is never split across block terminator 0x00!
            byte[] bgra = new byte[64 * 4 * 4];
            byte[] packed = SerialTuringRevCDriver.BuildPartialBoxPacket(bgra, 64, 4, new Rectangle(0, 0, 58, 1));
            Assert(packed.Length == 500, "Expected 2 packed 250-byte blocks, got " + packed.Length);
            Assert(packed[249] == 0x00 && packed[499] == 0x00, "Chunk terminators missing");
            Assert(!(packed[248] == 0xEF && packed[250] == 0x69), "EF 69 trailer was split across 250-byte chunk boundary!");
            bool foundContiguousTrailer = false;
            for (int i = 250; i < 498; i++)
            {
                if (packed[i] == 0xEF && packed[i + 1] == 0x69) { foundContiguousTrailer = true; break; }
            }
            Assert(foundContiguousTrailer, "Contiguous EF 69 trailer missing in second 250-byte block");

            // 4. Composite USB+HID candidate deduplication merges sibling PnP entries into a single device
            var raw = new List<DetectedHardwareCandidate>
            {
                new DetectedHardwareCandidate { Vid = 0x0416, Pid = 0x5302, PnpDeviceId = @"USB\VID_0416&PID_5302\TR_SN1", UsbSerial = "TR_SN1", IsHid = false },
                new DetectedHardwareCandidate { Vid = 0x0416, Pid = 0x5302, PnpDeviceId = @"HID\VID_0416&PID_5302&MI_00\7&1234", UsbSerial = "", IsHid = true }
            };
            List<DetectedHardwareCandidate> deduped = DeviceService.DeduplicateCompositeCandidates(raw);
            Assert(deduped.Count == 1 && deduped[0].UsbSerial == "TR_SN1",
                "Composite USB+HID entries should deduplicate to 1 candidate, got " + deduped.Count);
        }

        private sealed class FakeSlowDriver : ILcdDriver, IDynamicPanelDriver
        {
            public string ScreenKey { get { return "fake:slow"; } }
            public string DisplayName { get { return "FakeSlow"; } }
            public string ProtocolId { get { return "fake"; } }
            public string SerialNumber { get { return "FAKE001"; } }
            public int NativeWidth { get; set; }
            public int NativeHeight { get; set; }
            public DriverCapabilities Capabilities { get { return new DriverCapabilities { DefaultFps = 30, StreamIntervalMs = 33 }; } }
            public bool IsConnected { get; private set; }
            public int Brightness { get; private set; }
            public int PushCount;
            public byte LastFirstPixel;
            public event Action PanelChanged;

            public FakeSlowDriver() { NativeWidth = 16; NativeHeight = 16; Brightness = 100; }

            public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRegion = null)
            {
                IsConnected = true;
                System.Threading.Thread.Sleep(60);
                if (bgra != null && bgra.Length > 0) LastFirstPixel = bgra[0];
                System.Threading.Interlocked.Increment(ref PushCount);
                return new DirectSendResult(true, "ok");
            }

            public DirectSendResult PushBitmap(Bitmap bitmap) { return new DirectSendResult(true, "ok"); }
            public void SetBrightness(int percent) { Brightness = percent; }
            public void ScreenOff() { }
            public void Stop() { IsConnected = false; }
            public void Dispose() { IsConnected = false; }
            public void RaisePanelChanged() { if (PanelChanged != null) PanelChanged(); }
        }

        private static void TestAsyncDriverHostNonBlockingAndBackoff()
        {
            var inner = new FakeSlowDriver();
            using (var host = new AsyncDriverHost(inner))
            {
                bool panelFired = false;
                host.PanelChanged += () => { panelFired = true; };
                inner.RaisePanelChanged();
                Assert(panelFired, "AsyncDriverHost did not forward PanelChanged event");

                byte[] f1 = new byte[16 * 16 * 4]; f1[0] = 11;
                byte[] f2 = new byte[16 * 16 * 4]; f2[0] = 22;
                byte[] f3 = new byte[16 * 16 * 4]; f3[0] = 33;

                var sw = System.Diagnostics.Stopwatch.StartNew();
                Assert(host.PushBgra(f1, 16, 16).Success, "Push 1 failed");
                Assert(host.PushBgra(f2, 16, 16).Success, "Push 2 failed");
                Assert(host.PushBgra(f3, 16, 16).Success, "Push 3 failed");
                sw.Stop();
                Assert(sw.ElapsedMilliseconds < 40, "AsyncDriverHost.PushBgra blocked caller for " + sw.ElapsedMilliseconds + "ms");

                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (wait.ElapsedMilliseconds < 1500 && inner.LastFirstPixel != 33)
                    System.Threading.Thread.Sleep(15);
                Assert(inner.LastFirstPixel == 33, "Expected latest coalesced frame (33), got " + inner.LastFirstPixel);
            }
        }

        private static void TestPixelEncodersFastPathsAndRotation()
        {
            int w = 2, h = 3;
            byte[] src = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int off = (y * w + x) * 4;
                    src[off + 0] = (byte)(x + 1);
                    src[off + 1] = (byte)(y + 1);
                    src[off + 2] = 100;
                    src[off + 3] = 255;
                }
            }

            byte[] rot90 = new byte[src.Length];
            byte[] back = new byte[src.Length];
            PixelEncoders.RotateBgraInto(src, w, h, 90, rot90);
            PixelEncoders.RotateBgraInto(rot90, h, w, 270, back);
            for (int i = 0; i < src.Length; i++)
                Assert(src[i] == back[i], "RotateBgraInto 90+270 round-trip mismatch at byte " + i);

            byte[] rot180 = new byte[src.Length];
            PixelEncoders.RotateBgraInto(src, w, h, 180, rot180);
            PixelEncoders.RotateBgraInto(rot180, w, h, 180, back);
            for (int i = 0; i < src.Length; i++)
                Assert(src[i] == back[i], "RotateBgraInto 180+180 round-trip mismatch at byte " + i);

            byte[] dimmed = PixelEncoders.ApplyBrightness(src, 50);
            byte[] expected565 = PixelEncoders.ToRgb565(dimmed, w, h, bigEndian: false);
            byte[] fast565 = new byte[w * h * 2];
            int written = PixelEncoders.ToRgb565Into(src, w, h, bigEndian: false, fast565, 0, null, brightnessPercent: 50);
            Assert(written == expected565.Length, "ToRgb565Into byte count mismatch");
            for (int i = 0; i < expected565.Length; i++)
                Assert(fast565[i] == expected565[i], "ToRgb565Into brightness mismatch at byte " + i);
        }

        private static void TestGifStateFrameSequenceAndSleepClamp()
        {
            byte[] gifBytes = new byte[]
            {
                0x47,0x49,0x46,0x38,0x39,0x61,
                0x01,0x00,0x01,0x00,0x80,0x00,0x00,
                0xFF,0x00,0x00, 0x00,0xFF,0x00,
                0x21,0xF9,0x04,0x00,0x0A,0x00,0x00,0x00,
                0x2C,0x00,0x00,0x00,0x00,0x01,0x00,0x01,0x00,0x00,
                0x02,0x02,0x44,0x01,0x00,
                0x21,0xF9,0x04,0x00,0x0A,0x00,0x00,0x00,
                0x2C,0x00,0x00,0x00,0x00,0x01,0x00,0x01,0x00,0x00,
                0x02,0x02,0x4C,0x01,0x00,
                0x3B
            };
            using (GifState gif = GifState.LoadBytes(gifBytes))
            {
                Assert(gif.IsAnimated && gif.FrameSequence == 1, "Initial GIF FrameSequence should be 1");
                gif.Advance(20);
                Assert(gif.FrameSequence == 1, "FrameSequence should not increment before delay elapses");
                gif.Advance(100);
                Assert(gif.FrameSequence == 2, "FrameSequence should increment on frame change, got " + gif.FrameSequence);
                ulong beforeSleep = gif.FrameSequence;
                gif.Advance(600000);
                Assert(gif.AcquireFrame() != null && gif.FrameSequence >= beforeSleep, "Post-sleep Advance broke GifState");
            }
        }

        private static void TestAutoStartXmlAndMatcher()
        {
            string exe = @"C:\Program Files\LcdFusion\LcdFusion.exe";
            string xml = AutoStartService.BuildTaskXml(exe, "S-1-5-21-1000");
            Assert(xml.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>"), "Battery start setting missing");
            Assert(xml.Contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"), "Battery stop setting missing");
            Assert(xml.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>"), "ExecutionTimeLimit PT0S missing");
            Assert(AutoStartService.IsTaskXmlMatchingExe(xml, exe), "Matching task XML should return true");
            Assert(!AutoStartService.IsTaskXmlMatchingExe(xml, @"D:\Other\LcdFusion.exe"), "Mismatched exe path must return false");

            string disabledXml = xml.Replace("<Enabled>true</Enabled>", "<Enabled>false</Enabled>");
            Assert(!AutoStartService.IsTaskXmlMatchingExe(disabledXml, exe), "Disabled task XML must return false");
        }

        private static void TestWallpaperLogicalSizeAndResizeWatchdog()
        {
            // 1. Verify EffectiveWallpaperRenderSize scales down cleanly while CanvasSize stays constant
            var engine = new ContentEngine();
            try
            {
                int cw, ch, rw, rh;
                engine.CanvasSize(ScreenId.BoWei, out cw, out ch);
                Assert(cw == 480 && ch == 480, "Expected BoWei 480x480 canvas, got " + cw + "x" + ch);

                engine.SetWallpaperPerformance(0, 100);
                engine.EffectiveWallpaperRenderSize(ScreenId.BoWei, out rw, out rh);
                Assert(rw == 480 && rh == 480, "100% scale expected 480x480, got " + rw + "x" + rh);

                engine.SetWallpaperPerformance(0, 75);
                engine.EffectiveWallpaperRenderSize(ScreenId.BoWei, out rw, out rh);
                Assert(rw == 360 && rh == 360, "75% scale expected 360x360, got " + rw + "x" + rh);

                engine.SetWallpaperPerformance(0, 60);
                engine.EffectiveWallpaperRenderSize(ScreenId.BoWei, out rw, out rh);
                Assert(rw == 288 && rh == 288, "60% scale expected 288x288, got " + rw + "x" + rh);

                engine.SetWallpaperPerformance(0, 50);
                engine.EffectiveWallpaperRenderSize(ScreenId.BoWei, out rw, out rh);
                Assert(rw == 240 && rh == 240, "50% scale expected 240x240, got " + rw + "x" + rh);
            }
            finally
            {
                engine.Shutdown();
            }

            // 2. Verify WallpaperFrameSource tracks logical size separately and does NOT trigger watchdog kill on live resize >20s after launch
            string testsDir = Path.GetDirectoryName(typeof(Program).Assembly.Location) ?? "";
            string configDir = Path.GetFileName(testsDir); // Debug or Release
            string repoRoot = Path.GetFullPath(Path.Combine(testsDir, "..", "..", ".."));
            string mockExe = Path.Combine(repoRoot, "tools", "wpe-renderer-mock", "bin", configDir, "wpe-renderer.exe");
            Assert(File.Exists(mockExe), "WpeRendererMock not found at " + mockExe);

            string tmpDir = Path.Combine(Path.GetTempPath(), "LcdFusionWpeScaleTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                File.WriteAllText(Path.Combine(tmpDir, "project.json"), "{\"title\":\"ScaleTest\",\"type\":\"web\",\"file\":\"index.html\"}");
                using (var wpe = new WallpaperFrameSource(ScreenId.BoWei, mockExe, tmpDir, "", 480, 480, 25, null, null, FitMode.Fill, 480, 480))
                {
                    Assert(wpe.RenderWidth == 480 && wpe.RenderHeight == 480, "Initial render size mismatch");
                    Assert(wpe.LogicalWidth == 480 && wpe.LogicalHeight == 480, "Initial logical size mismatch");

                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 4000 && wpe.AcquireFrame() == null)
                        System.Threading.Thread.Sleep(25);
                    Assert(wpe.LastFrameSequence > 0, "Mock renderer did not deliver initial frame");

                    int initialPid = wpe.ProcessId;
                    Assert(initialPid > 0, "Initial PID invalid");

                    // Simulate child having been running for >20s (past StartupStallTimeoutMs) before user lowers render scale
                    FieldInfo startedField = typeof(WallpaperFrameSource).GetField("_childStartedAtMs", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert(startedField != null, "_childStartedAtMs field missing");
                    startedField.SetValue(wpe, -60000L);

                    // Downscale live to 50% (240x240 render, 480x480 logical) and immediately tick Advance()
                    wpe.EnsureSizeAndFps(240, 240, 25, FitMode.Fill, 480, 480);
                    wpe.Advance(16);

                    Assert(wpe.RenderWidth == 240 && wpe.RenderHeight == 240, "Resized render size mismatch");
                    Assert(wpe.LogicalWidth == 480 && wpe.LogicalHeight == 480, "Resized logical size mismatch");
                    Assert(wpe.RestartCount == 0, "Live resize must NOT trigger startup-stall watchdog restart, got RestartCount=" + wpe.RestartCount);
                    Assert(wpe.ProcessId == initialPid, "Live resize must keep the same renderer process PID");

                    sw.Restart();
                    Image frame = null;
                    while (sw.ElapsedMilliseconds < 4000)
                    {
                        wpe.Advance(25);
                        frame = wpe.AcquireFrame();
                        if (frame != null && frame.Width == 240 && frame.Height == 240 && wpe.LastFrameSequence > 0)
                            break;
                        System.Threading.Thread.Sleep(25);
                    }
                    Assert(frame != null && frame.Width == 240 && frame.Height == 240,
                        "Expected 240x240 frame after live downscale, got " + (frame == null ? "null" : frame.Width + "x" + frame.Height));
                    Assert(wpe.RestartCount == 0 && wpe.ProcessId == initialPid,
                        "Renderer restarted unexpectedly after live downscale");
                }
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        // ---- Phase 4: .NET 8 platform regression tests ---------------------------------------

        private static string ResolveMockRendererExe()
        {
            string testsDir = Path.GetDirectoryName(typeof(Program).Assembly.Location) ?? "";
            string configDir = Path.GetFileName(testsDir); // Debug or Release
            string repoRoot = Path.GetFullPath(Path.Combine(testsDir, "..", "..", ".."));
            return Path.Combine(repoRoot, "tools", "wpe-renderer-mock", "bin", configDir, "wpe-renderer.exe");
        }

        private static void TestWallpaperCatalogSystemTextJson()
        {
            string root = Path.Combine(Path.GetTempPath(), "lcdfusion_wpe_stj_" + Guid.NewGuid().ToString("N"));
            string dirGood = Path.Combine(root, "good");
            string dirOddTypes = Path.Combine(root, "odd");
            string dirBroken = Path.Combine(root, "broken");
            Directory.CreateDirectory(dirGood);
            Directory.CreateDirectory(dirOddTypes);
            Directory.CreateDirectory(dirBroken);
            try
            {
                // 1. Community-style project.json: // and /* */ comments, trailing commas, mixed-case keys, junk entries.
                string json = @"{
  // Steam Workshop project.json with comments and trailing commas
  ""Title"": ""Comment Trail Test"",   /* mixed-case key */
  ""TYPE"": ""Web"",
  ""file"": ""index.html"",
  ""preview"": ""preview.png"",
  ""tags"": [ ""a"", ""b"", ],
  ""general"": {
    ""Properties"": {
      ""enable_fx"": { ""type"": ""bool"", ""text"": ""<b>Enable</b>  FX"", ""value"": true, ""order"": 2, },
      ""mode"": {
        ""type"": ""combo"", ""text"": ""Mode"", ""value"": 1, ""order"": 1,
        ""options"": [ { ""label"": ""Low"", ""value"": 0 }, { ""label"": ""High"", ""value"": 1 }, ""junk"", ],
      },
      ""speed"": { ""type"": ""slider"", ""text"": ""Speed"", ""min"": ""0"", ""max"": 10, ""value"": 2.5, ""order"": 3 },
      ""bad_entry"": ""not-an-object"",
      ""unsupported"": { ""type"": ""scenetexture"", ""text"": ""skip me"" },
    },
  },
}";
                File.WriteAllText(Path.Combine(dirGood, "project.json"), json, Encoding.UTF8);
                File.WriteAllBytes(Path.Combine(dirGood, "preview.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47 });

                WallpaperEntry entry = WallpaperCatalog.TryLoadWallpaperDir(dirGood);
                Assert(entry != null, "TryLoadWallpaperDir returned null for commented/trailing-comma project.json");
                Assert(entry.Title == "Comment Trail Test", "Case-insensitive title lookup failed, got '" + entry.Title + "'");
                Assert(entry.Type == "web", "Type should be lower-cased 'web', got '" + entry.Type + "'");
                Assert(entry.File == "index.html", "File mismatch: '" + entry.File + "'");
                Assert(string.Equals(entry.PreviewPath, Path.GetFullPath(Path.Combine(dirGood, "preview.png")), StringComparison.OrdinalIgnoreCase),
                    "PreviewPath mismatch: '" + entry.PreviewPath + "'");

                Assert(entry.Properties.Count == 3, "Expected 3 supported properties (junk/unsupported skipped), got " + entry.Properties.Count);
                Assert(entry.Properties[0].Key == "mode" && entry.Properties[1].Key == "enable_fx" && entry.Properties[2].Key == "speed",
                    "Properties not sorted by 'order'");

                WallpaperPropertyDef mode = entry.Properties[0];
                Assert(mode.Type == "combo" && mode.DefaultValue == "1", "Combo default should be '1', got '" + mode.DefaultValue + "'");
                Assert(mode.Options.Count == 2 && mode.Options[0].Label == "Low" && mode.Options[0].Value == "0" && mode.Options[1].Value == "1",
                    "Combo options mismatch (non-object array items must be skipped)");

                WallpaperPropertyDef fx = entry.Properties[1];
                Assert(fx.Type == "bool" && fx.DefaultValue == "true", "Bool default should be 'true', got '" + fx.DefaultValue + "'");
                Assert(fx.Label == "Enable FX", "HTML-stripped label mismatch: '" + fx.Label + "'");

                WallpaperPropertyDef speed = entry.Properties[2];
                Assert(speed.Type == "slider" && speed.Min == 0.0 && speed.Max == 10.0, "Slider bounds mismatch (string 'min' must parse)");
                Assert(speed.DefaultValue == "2.5" && speed.Fraction && speed.Precision == 2,
                    "Fractional slider default/precision mismatch: value=" + speed.DefaultValue + " frac=" + speed.Fraction + " prec=" + speed.Precision);

                // 2. Unexpected value kinds (numeric title, array 'general') must never throw.
                File.WriteAllText(Path.Combine(dirOddTypes, "project.json"),
                    "{ \"title\": 42, \"type\": null, \"general\": [ 1, 2, ], }", Encoding.UTF8);
                WallpaperEntry odd = WallpaperCatalog.TryLoadWallpaperDir(dirOddTypes);
                Assert(odd != null && odd.Title == "42", "Numeric title should stringify to '42', got '" + (odd == null ? "null" : odd.Title) + "'");
                Assert(odd.Type == "scene" && odd.Properties.Count == 0, "Null type / array general should fall back safely");

                // 3. Completely invalid JSON falls back to directory name instead of throwing.
                File.WriteAllText(Path.Combine(dirBroken, "project.json"), "{ this is not json", Encoding.UTF8);
                WallpaperEntry broken = WallpaperCatalog.TryLoadWallpaperDir(dirBroken);
                Assert(broken != null && broken.Title == "broken" && broken.Type == "scene",
                    "Invalid project.json should fall back to directory defaults");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        // Minimal NativeObjectSecurity wrapper to read a kernel object's DACL from a SafeHandle in tests.
        private sealed class KernelObjectSecurityReader : System.Security.AccessControl.NativeObjectSecurity
        {
            public KernelObjectSecurityReader(System.Runtime.InteropServices.SafeHandle handle)
                : base(false, System.Security.AccessControl.ResourceType.KernelObject, handle, System.Security.AccessControl.AccessControlSections.Access)
            {
            }

            public override Type AccessRightType { get { return typeof(int); } }
            public override Type AccessRuleType { get { return typeof(System.Security.AccessControl.AccessRule); } }
            public override Type AuditRuleType { get { return typeof(System.Security.AccessControl.AuditRule); } }

            public override System.Security.AccessControl.AccessRule AccessRuleFactory(
                System.Security.Principal.IdentityReference identityReference, int accessMask, bool isInherited,
                System.Security.AccessControl.InheritanceFlags inheritanceFlags, System.Security.AccessControl.PropagationFlags propagationFlags,
                System.Security.AccessControl.AccessControlType type)
            {
                throw new NotSupportedException();
            }

            public override System.Security.AccessControl.AuditRule AuditRuleFactory(
                System.Security.Principal.IdentityReference identityReference, int accessMask, bool isInherited,
                System.Security.AccessControl.InheritanceFlags inheritanceFlags, System.Security.AccessControl.PropagationFlags propagationFlags,
                System.Security.AccessControl.AuditFlags flags)
            {
                throw new NotSupportedException();
            }
        }

        private static void TestWallpaperIpcSddlAndMockEndToEnd()
        {
            // 1. Exact single atomic SDDL string (DACL + Medium mandatory label).
            const string sid = "S-1-5-21-1111-2222-3333-1001";
            Assert(RendererSecurity.BuildSharedMemorySddl(sid, true) ==
                   "D:(A;;GA;;;BA)(A;;GA;;;SY)(A;;GRGW;;;" + sid + ")S:(ML;;NW;;;ME)",
                "Shared memory SDDL mismatch: " + RendererSecurity.BuildSharedMemorySddl(sid, true));
            Assert(RendererSecurity.BuildSharedMemorySddl(sid, false) == "D:(A;;GA;;;BA)(A;;GA;;;SY)(A;;GRGW;;;" + sid + ")",
                "SDDL without label mismatch");
            Assert(RendererSecurity.BuildSharedMemorySddl(null, false) == "D:(A;;GA;;;BA)(A;;GA;;;SY)",
                "SDDL without user SID mismatch");

            // 2. CreateSecuredSharedMemory: real section, read/write round-trip, DACL scoped to BA/SY/current user, no duplicates.
            var userSid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            string name = @"Local\LcdFusion_Test_Sddl_" + Guid.NewGuid().ToString("N");
            using (System.IO.MemoryMappedFiles.MemoryMappedFile mmf = RendererSecurity.CreateSecuredSharedMemory(name, 4096))
            {
                Assert(mmf != null && !mmf.SafeMemoryMappedFileHandle.IsInvalid, "CreateSecuredSharedMemory returned invalid mapping");
                using (var view = mmf.CreateViewAccessor(0, 4096, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite))
                {
                    view.Write(0, WallpaperIpcProtocol.Magic);
                    view.Write(4088, 0x1122334455667788UL);
                }

                using (var reopened = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(name,
                    System.IO.MemoryMappedFiles.MemoryMappedFileRights.ReadWrite | System.IO.MemoryMappedFiles.MemoryMappedFileRights.ReadPermissions,
                    HandleInheritability.None))
                {
                    using (var view2 = reopened.CreateViewAccessor(0, 4096, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read))
                    {
                        Assert(view2.ReadUInt32(0) == WallpaperIpcProtocol.Magic && view2.ReadUInt64(4088) == 0x1122334455667788UL,
                            "Shared memory contents not visible through re-opened mapping");
                    }

                    var sec = new KernelObjectSecurityReader(reopened.SafeMemoryMappedFileHandle);
                    var raw = new System.Security.AccessControl.RawSecurityDescriptor(
                        sec.GetSecurityDescriptorBinaryForm(), 0);
                    Assert(raw.DiscretionaryAcl != null, "Section must have an explicit DACL");

                    var ba = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
                    var sy = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null);
                    int baMask = -1, syMask = -1, userMask = -1, explicitAceCount = 0;
                    foreach (System.Security.AccessControl.GenericAce ace in raw.DiscretionaryAcl)
                    {
                        var common = ace as System.Security.AccessControl.CommonAce;
                        if (common == null || common.IsInherited) continue;
                        Assert(common.AceQualifier == System.Security.AccessControl.AceQualifier.AccessAllowed,
                            "Unexpected non-allow explicit ACE in section DACL");
                        explicitAceCount++;
                        if (common.SecurityIdentifier == ba) baMask = common.AccessMask;
                        else if (common.SecurityIdentifier == sy) syMask = common.AccessMask;
                        else if (userSid != null && common.SecurityIdentifier == userSid) userMask = common.AccessMask;
                    }
                    Assert(explicitAceCount == 3, "Expected exactly 3 explicit ACEs (BA, SY, user), got " + explicitAceCount + ": " +
                        sec.GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access));
                    Assert(baMask != -1 && syMask != -1 && userMask != -1, "Explicit DACL missing BA/SY/current-user ACE");
                    const int WriteDacOwnerMask = 0x000C0000;
                    const int GenericAllMask = 0x10000000;
                    Assert((userMask & (WriteDacOwnerMask | GenericAllMask)) == 0,
                        "Current user explicit ACE must be read/write only (no WRITE_DAC/WRITE_OWNER/GENERIC_ALL), got 0x" + userMask.ToString("X"));
                    Assert(baMask != userMask && syMask == baMask, "Administrators/SYSTEM must have full access distinct from user ACE");
                }

                bool dupThrew = false;
                try
                {
                    using (RendererSecurity.CreateSecuredSharedMemory(name, 4096)) { }
                }
                catch (IOException) { dupThrew = true; }
                Assert(dupThrew, "CreateSecuredSharedMemory must refuse to reuse an existing section (ERROR_ALREADY_EXISTS)");
            }

            // 3. End-to-end IPC v1 through the .NET 8 WpeRendererMock (System.Text.Json on both sides).
            string mockExe = ResolveMockRendererExe();
            Assert(File.Exists(mockExe), "WpeRendererMock not found at " + mockExe);

            string tmpDir = Path.Combine(Path.GetTempPath(), "LcdFusionWpeStjE2E_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                File.WriteAllText(Path.Combine(tmpDir, "project.json"),
                    "{\n  // comment\n  \"title\": \"E2E\",\n  \"type\": \"web\",\n  \"file\": \"index.html\",\n}\n", Encoding.UTF8);

                var initialProps = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    { "speed", 1.5 }, { "count", 3 }, { "enabled", true }, { "label", "quote\"and\\slash" }
                };
                var gpuSel = new Dictionary<string, object> { { "key", "pci:10DE:2704:0" }, { "luidLow", 12345 } };

                using (var wpe = new WallpaperFrameSource("StjE2E", mockExe, tmpDir, "", 256, 256, 30, initialProps, gpuSel, FitMode.Fill, 256, 256))
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Image frame = null;
                    while (sw.ElapsedMilliseconds < 5000 && (frame == null || string.IsNullOrEmpty(wpe.BackendName)))
                    {
                        wpe.Advance(16);
                        frame = wpe.AcquireFrame();
                        System.Threading.Thread.Sleep(20);
                    }
                    Assert(frame != null && frame.Width == 256 && frame.Height == 256, "Mock renderer did not deliver a 256x256 SHM frame");
                    Assert(wpe.BackendName == "mock-x64", "Inbound 'ready' event not parsed (backend='" + wpe.BackendName + "')");
                    Assert(string.IsNullOrEmpty(wpe.StatusErrorCode), "Unexpected renderer error after load: " + wpe.StatusErrorCode + " " + wpe.StatusError);

                    int pid = wpe.ProcessId;
                    Assert(pid > 0, "Renderer PID invalid");

                    // Outbound commands with typed object payloads must serialize to valid JSON (else mock emits BAD_JSON).
                    wpe.SetProperties(new Dictionary<string, object> { { "speed", 2.25 }, { "enabled", false }, { "name", "\u00e9\u4e2d" } });
                    wpe.SetSensors(new Dictionary<string, object>
                    {
                        { "cpu", new Dictionary<string, object> { { "temp", 55.5 }, { "load", 12 } } },
                        { "gpu", new Dictionary<string, object> { { "temp", 61.0 } } }
                    });
                    wpe.SetPaused(true);
                    System.Threading.Thread.Sleep(200);
                    wpe.SetPaused(false);

                    ulong seqAfterResume = wpe.LastFrameSequence;
                    sw.Restart();
                    while (sw.ElapsedMilliseconds < 3000 && wpe.LastFrameSequence <= seqAfterResume)
                    {
                        wpe.Advance(16);
                        wpe.AcquireFrame();
                        System.Threading.Thread.Sleep(20);
                    }
                    Assert(wpe.LastFrameSequence > seqAfterResume, "Renderer did not resume producing frames after pause=false");
                    Assert(string.IsNullOrEmpty(wpe.StatusErrorCode),
                        "Renderer reported error after props/sensors/pause commands: " + wpe.StatusErrorCode + " " + wpe.StatusError);
                    Assert(wpe.RestartCount == 0 && wpe.ProcessId == pid, "Renderer restarted during end-to-end IPC exchange");
                }
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        private static void TestAutoStartExePathNotDll()
        {
            string exe = AutoStartService.ExePath();
            Assert(!string.IsNullOrEmpty(exe), "AutoStartService.ExePath() returned empty path");
            Assert(exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
                "AutoStartService.ExePath() must point to an .exe on .NET 8, got: " + exe);
            Assert(!exe.EndsWith(".dll", StringComparison.OrdinalIgnoreCase), "AutoStartService.ExePath() returned a .dll: " + exe);
            Assert(Path.IsPathRooted(exe) && File.Exists(exe), "AutoStartService.ExePath() must be an existing absolute path: " + exe);

            string processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath))
            {
                Assert(string.Equals(Path.GetFullPath(processPath), exe, StringComparison.OrdinalIgnoreCase),
                    "ExePath() should match Environment.ProcessPath (" + processPath + "), got " + exe);
            }

            string asmLocation = typeof(AutoStartService).Assembly.Location;
            Assert(!string.Equals(asmLocation, exe, StringComparison.OrdinalIgnoreCase),
                "ExePath() must not use Assembly.Location (" + asmLocation + ")");

            string xml = AutoStartService.BuildTaskXml(exe, "S-1-5-21-1000");
            Assert(AutoStartService.IsTaskXmlMatchingExe(xml, exe), "Task XML built from ExePath() should match ExePath()");
            Assert(xml.Contains(".exe\"</Command>"), "Task XML <Command> must reference an .exe");
        }

        private sealed class FakeRefreshableDriver : ILcdDriver, IRefreshableDriver
        {
            private readonly DriverCapabilities _caps;
            private int _brightness = 100;

            public FakeRefreshableDriver(int refreshIntervalMs, bool softwareBrightness)
            {
                RefreshIntervalMs = refreshIntervalMs;
                _caps = new DriverCapabilities
                {
                    SupportsSoftwareBrightness = softwareBrightness,
                    SupportsHardwareBrightness = false,
                    DefaultFps = 30,
                    StreamIntervalMs = 33
                };
            }

            public int PushCount;
            public int RefreshCount;
            public int LastRefreshBrightness = -1;
            public volatile bool FailRefresh;

            public string ScreenKey { get { return "fake:refresh"; } }
            public string ProtocolId { get { return "fake-refresh"; } }
            public string DisplayName { get { return "FakeRefresh"; } }
            public string SerialNumber { get { return "FR001"; } }
            public int NativeWidth { get { return 8; } }
            public int NativeHeight { get { return 8; } }
            public DriverCapabilities Capabilities { get { return _caps; } }
            public bool IsConnected { get; private set; }
            public int Brightness { get { return System.Threading.Volatile.Read(ref _brightness); } }
            public int RefreshIntervalMs { get; private set; }

            public void SetBrightness(int percent) { System.Threading.Volatile.Write(ref _brightness, percent); }

            public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
            {
                IsConnected = true;
                System.Threading.Interlocked.Increment(ref PushCount);
                return new DirectSendResult(true, "ok");
            }

            public DirectSendResult PushBitmap(Bitmap bmp)
            {
                IsConnected = true;
                System.Threading.Interlocked.Increment(ref PushCount);
                return new DirectSendResult(true, "ok");
            }

            public DirectSendResult RefreshCurrentFrame()
            {
                System.Threading.Interlocked.Increment(ref RefreshCount);
                System.Threading.Volatile.Write(ref LastRefreshBrightness, Brightness);
                return FailRefresh ? new DirectSendResult(false, "refresh failed") : new DirectSendResult(true, "refreshed");
            }

            public void ScreenOff() { }
            public void Stop() { IsConnected = false; }
            public void Dispose() { IsConnected = false; }
        }

        private static bool WaitUntil(Func<bool> cond, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (cond()) return true;
                System.Threading.Thread.Sleep(5);
            }
            return cond();
        }

        private static void TestAsyncDriverHostRefreshAndBrightnessWake()
        {
            byte[] frame = new byte[8 * 8 * 4];

            // 1. Periodic RefreshCurrentFrame() only after the first successful frame, stops after Stop().
            var fast = new FakeRefreshableDriver(40, softwareBrightness: false);
            using (var host = new AsyncDriverHost(fast))
            {
                IRefreshableDriver cap;
                Assert(host.TryGetCapability(out cap) && object.ReferenceEquals(cap, fast), "TryGetCapability<IRefreshableDriver> failed");
                Assert(object.ReferenceEquals(((ILcdDriver)host).AsCapability<IRefreshableDriver>(), fast), "AsCapability<IRefreshableDriver> failed");

                System.Threading.Thread.Sleep(150);
                Assert(fast.RefreshCount == 0, "No refresh may happen before the first frame is pushed");

                Assert(host.PushBgra(frame, 8, 8).Success, "PushBgra failed");
                Assert(WaitUntil(() => fast.PushCount == 1, 1000), "First frame was not pushed to inner driver");
                Assert(WaitUntil(() => fast.RefreshCount >= 3, 1500),
                    "Expected periodic RefreshCurrentFrame() at ~40ms after first frame, got " + fast.RefreshCount);
                Assert(fast.PushCount == 1, "Refresh must not re-push pixels (PushCount=" + fast.PushCount + ")");

                // 1b. Failure backoff: failing refreshes are throttled (500ms first backoff) instead of spinning every 40ms.
                fast.FailRefresh = true;
                int beforeFail = fast.RefreshCount;
                Assert(WaitUntil(() => fast.RefreshCount > beforeFail, 500), "Refresh did not run while failing");
                int atFirstFail = fast.RefreshCount;
                System.Threading.Thread.Sleep(350);
                Assert(fast.RefreshCount - atFirstFail <= 1,
                    "Failing refreshes must back off, got " + (fast.RefreshCount - atFirstFail) + " extra refreshes in 350ms");
                fast.FailRefresh = false;
                int beforeRecover = fast.RefreshCount;
                Assert(WaitUntil(() => fast.RefreshCount >= beforeRecover + 3, 2500), "Refresh did not recover after failures cleared");

                host.Stop();
                int afterStop = fast.RefreshCount;
                System.Threading.Thread.Sleep(200);
                Assert(fast.RefreshCount == afterStop, "RefreshCurrentFrame() must stop after Stop()");
            }

            // 2. SetBrightness wakes worker and refreshes immediately when SupportsSoftwareBrightness (static frame re-encode).
            var sw = new FakeRefreshableDriver(5000, softwareBrightness: true);
            using (var host = new AsyncDriverHost(sw))
            {
                Assert(host.PushBgra(frame, 8, 8).Success, "PushBgra failed");
                Assert(WaitUntil(() => sw.PushCount == 1, 1000), "First frame was not pushed");
                System.Threading.Thread.Sleep(80);
                Assert(sw.RefreshCount == 0, "Periodic refresh should not fire within a 5000ms interval");

                var t = System.Diagnostics.Stopwatch.StartNew();
                host.SetBrightness(40);
                Assert(host.Brightness == 40, "Host should report pending brightness immediately");
                Assert(WaitUntil(() => sw.RefreshCount >= 1, 1000), "SetBrightness did not trigger immediate refresh for software-brightness driver");
                t.Stop();
                Assert(t.ElapsedMilliseconds < 500, "Brightness wake refresh took too long: " + t.ElapsedMilliseconds + "ms");
                Assert(sw.Brightness == 40 && sw.LastRefreshBrightness == 40,
                    "Brightness must be applied BEFORE the refresh re-encode (inner=" + sw.Brightness + ", seenByRefresh=" + sw.LastRefreshBrightness + ")");

                host.SetBrightness(70);
                Assert(WaitUntil(() => sw.RefreshCount >= 2 && sw.LastRefreshBrightness == 70, 1000), "Second brightness change did not refresh with 70%");
                Assert(sw.PushCount == 1, "Brightness wake must not re-push pixels");
            }

            // 3. Hardware-only brightness drivers apply brightness without forcing a refresh.
            var hw = new FakeRefreshableDriver(5000, softwareBrightness: false);
            using (var host = new AsyncDriverHost(hw))
            {
                Assert(host.PushBgra(frame, 8, 8).Success, "PushBgra failed");
                Assert(WaitUntil(() => hw.PushCount == 1, 1000), "First frame was not pushed");
                host.SetBrightness(25);
                Assert(WaitUntil(() => hw.Brightness == 25, 1000), "Brightness not forwarded to inner driver");
                System.Threading.Thread.Sleep(150);
                Assert(hw.RefreshCount == 0, "Non-software-brightness driver must not refresh on SetBrightness, got " + hw.RefreshCount);
            }
        }

        // ---- Phase 3B: Unified USB driver protocol regression tests --------------------------

        private static void TestUsbValkyrieMs9132FrameEncodingAndPanelConfig()
        {
            // 1. UYVY header/footer and color encoding (320x240 and 360x960)
            byte[] bgra320 = new byte[320 * 240 * 4];
            // Pixel pair 0: pure white (B=255, G=255, R=255), pixel pair 1: pure black (0, 0, 0)
            for (int i = 0; i < 8; i++) bgra320[i] = 255;
            byte[] uyvy320 = UsbValkyrieMs9132Driver.BuildUyvyFrame(bgra320, 320, 240);
            Assert(uyvy320.Length == 8 + 320 * 240 * 2 + 8, "320x240 UYVY length mismatch");
            Assert(uyvy320[0] == 0xFF && uyvy320[5] == 0x14 && uyvy320[6] == 0x00 && uyvy320[7] == 0xF0,
                "320x240 UYVY header mismatch");
            Assert(uyvy320[8] == 128 && uyvy320[9] == 235 && uyvy320[10] == 128 && uyvy320[11] == 235,
                "Pure white UYVY pixel pair mismatch");
            Assert(uyvy320[12] == 128 && uyvy320[13] == 16 && uyvy320[14] == 128 && uyvy320[15] == 16,
                "Pure black UYVY pixel pair mismatch");
            Assert(uyvy320[uyvy320.Length - 8] == 0xFF && uyvy320[uyvy320.Length - 7] == 0xC0,
                "UYVY footer mismatch");

            // Buffer reuse overload must reuse matching buffer without reallocating
            byte[] reused = UsbValkyrieMs9132Driver.BuildUyvyFrame(bgra320, 320, 240, uyvy320);
            Assert(object.ReferenceEquals(reused, uyvy320), "BuildUyvyFrame should reuse pre-allocated buffer");

            byte[] bgra360 = new byte[360 * 960 * 4];
            byte[] uyvy360 = UsbValkyrieMs9132Driver.BuildUyvyFrame(bgra360, 360, 960);
            Assert(uyvy360.Length == 8 + 360 * 960 * 2 + 8, "360x960 UYVY length mismatch");
            Assert(uyvy360[0] == 0xFF && uyvy360[5] == 0x16 && uyvy360[6] == 0x83 && uyvy360[7] == 0xC0,
                "360x960 UYVY header mismatch");

            // 2. BGR888 encoding: DS339 clamp0xFF=true vs VMAX clamp0xFF=false
            byte[] bgra376 = new byte[376 * 2 * 4];
            bgra376[0] = 0xFF; bgra376[1] = 0x7F; bgra376[2] = 0xFF; bgra376[3] = 0xFF;
            byte[] bgrClamped = UsbValkyrieMs9132Driver.BuildBgr888Frame(bgra376, 376, 2);
            Assert(bgrClamped.Length == 8 + 376 * 2 * 3 + 8, "BGR888 length mismatch");
            Assert(bgrClamped[0] == 0xFF && (bgrClamped[6] & 0x80) == 0x80, "BGR888 header flag missing");
            Assert(bgrClamped[8] == 0xFE && bgrClamped[9] == 0x7F && bgrClamped[10] == 0xFE, "Default BuildBgr888Frame must clamp 0xFF -> 0xFE");
            Assert(bgrClamped[bgrClamped.Length - 8] == 0xFF && bgrClamped[bgrClamped.Length - 7] == 0xC0, "BGR888 footer mismatch");

            byte[] bgrRaw = UsbValkyrieMs9132Driver.BuildBgr888Frame(bgra376, 376, 2, clamp0xFF: false);
            Assert(bgrRaw[8] == 0xFF && bgrRaw[9] == 0x7F && bgrRaw[10] == 0xFF, "Unclamped BGR888 must preserve 0xFF");

            // 3. ConfigurePanel updates geometry, refresh cadence, and fires PanelChanged only on actual change
            using (var drv = new UsbValkyrieMs9132Driver())
            {
                int panelEvents = 0;
                drv.PanelChanged += () => { panelEvents++; };

                Assert(drv.IsAutoMode && drv.NativeWidth == 320 && drv.NativeHeight == 240 && drv.RefreshIntervalMs == 33,
                    "Default Valkyrie driver panel state mismatch (expected ProductCatalog.DefaultValkyriePanel 320x240)");
                Assert(drv.Capabilities.SupportsPanelSelection && !drv.Capabilities.SupportsAnyBrightness,
                    "Valkyrie capabilities mismatch");

                drv.ConfigurePanel("360x960");
                Assert(panelEvents == 1 && !drv.IsAutoMode && drv.NativeWidth == 360 && drv.NativeHeight == 960 && drv.RefreshIntervalMs == 40,
                    "ConfigurePanel('360x960') did not update dimensions/refresh/event");
                Assert(drv.CurrentPanelKey == "360x960", "CurrentPanelKey mismatch: " + drv.CurrentPanelKey);

                // Repeat identical mode -> no spurious PanelChanged
                drv.ConfigurePanel("360x960");
                Assert(panelEvents == 1, "Redundant ConfigurePanel fired spurious PanelChanged");

                drv.ConfigurePanel("376x960-bgr");
                Assert(panelEvents == 2 && drv.NativeWidth == 376 && drv.NativeHeight == 960 && drv.CurrentPanelKey == "376x960-bgr" && drv.RefreshIntervalMs == 40,
                    "ConfigurePanel('376x960-bgr') mismatch");

                drv.ConfigurePanel("auto", fallbackKey: "320x240");
                Assert(panelEvents == 3 && drv.IsAutoMode && drv.NativeWidth == 320 && drv.NativeHeight == 240 && drv.RefreshIntervalMs == 33,
                    "ConfigurePanel('auto', '320x240') mismatch");
            }
        }

        private static void TestUsbBoWeiWinUsbBayerAndBrightness()
        {
            // 1. Primary BGR565 LE channel mapping at 100% brightness
            byte[] primaries = new byte[4 * 4]; // 4x1: Red, Green, Blue, White
            primaries[0] = 0;   primaries[1] = 0;   primaries[2] = 255; primaries[3] = 255; // Red
            primaries[4] = 0;   primaries[5] = 255; primaries[6] = 0;   primaries[7] = 255; // Green
            primaries[8] = 255; primaries[9] = 0;   primaries[10] = 0;  primaries[11] = 255; // Blue
            primaries[12] = 255; primaries[13] = 255; primaries[14] = 255; primaries[15] = 255; // White

            byte[] enc100 = UsbBoWeiWinUsbDriver.EncodeBgr565Frame(primaries, 4, 1, 100);
            Assert(enc100.Length == 8, "BoWei BGR565 length mismatch");
            ushort pxR = (ushort)(enc100[0] | (enc100[1] << 8));
            ushort pxG = (ushort)(enc100[2] | (enc100[3] << 8));
            ushort pxB = (ushort)(enc100[4] | (enc100[5] << 8));
            ushort pxW = (ushort)(enc100[6] | (enc100[7] << 8));
            Assert(pxR == 0x001F, "BoWei BGR565 LE red mismatch: 0x" + pxR.ToString("X4"));
            Assert(pxG == 0x07E0, "BoWei BGR565 LE green mismatch: 0x" + pxG.ToString("X4"));
            Assert(pxB == 0xF800, "BoWei BGR565 LE blue mismatch: 0x" + pxB.ToString("X4"));
            Assert(pxW == 0xFFFF, "BoWei BGR565 LE white mismatch: 0x" + pxW.ToString("X4"));

            // 2. Low-brightness (5%) neutral gray patch must have zero green tint (r5 == b5 and g6 == (r5<<1)|(r5>>4))
            const int w = 16, h = 16;
            byte[] gray = new byte[w * h * 4];
            for (int i = 0; i < gray.Length; i += 4)
            {
                gray[i] = 128; gray[i + 1] = 128; gray[i + 2] = 128; gray[i + 3] = 255;
            }

            byte[] enc0 = UsbBoWeiWinUsbDriver.EncodeBgr565Frame(gray, w, h, 0);
            byte[] enc5 = UsbBoWeiWinUsbDriver.EncodeBgr565Frame(gray, w, h, 5);
            byte[] enc50 = UsbBoWeiWinUsbDriver.EncodeBgr565Frame(gray, w, h, 50);
            byte[] encFull = UsbBoWeiWinUsbDriver.EncodeBgr565Frame(gray, w, h, 100);

            long sum0 = 0, sum5 = 0, sum50 = 0, sumFull = 0;
            for (int p = 0; p < w * h; p++)
            {
                ushort v0 = (ushort)(enc0[p * 2] | (enc0[p * 2 + 1] << 8));
                ushort v5 = (ushort)(enc5[p * 2] | (enc5[p * 2 + 1] << 8));
                ushort v50 = (ushort)(enc50[p * 2] | (enc50[p * 2 + 1] << 8));
                ushort v100 = (ushort)(encFull[p * 2] | (encFull[p * 2 + 1] << 8));

                Assert(v0 == 0, "0% brightness must encode all pixels to black");

                int r5 = v5 & 0x1F;
                int g6 = (v5 >> 5) & 0x3F;
                int b5 = (v5 >> 11) & 0x1F;
                int expectedG6 = (r5 << 1) | (r5 >> 4);
                Assert(r5 == b5 && g6 == expectedG6,
                    string.Format("5% gray pixel {0} has color cast (r5={1}, g6={2}, b5={3}, expectedG6={4})", p, r5, g6, b5, expectedG6));

                sum0 += v0 & 0x1F;
                sum5 += r5;
                sum50 += v50 & 0x1F;
                sumFull += v100 & 0x1F;
            }
            Assert(sum0 == 0 && sum5 > 0 && sum50 > sum5 && sumFull > sum50,
                string.Format("BoWei brightness LUT non-monotonic or dark at 5%: 0%={0}, 5%={1}, 50%={2}, 100%={3}", sum0, sum5, sum50, sumFull));

            // 3. Driver instance capabilities and brightness clamping
            using (var drv = new UsbBoWeiWinUsbDriver())
            {
                Assert(drv.Capabilities.SupportsSoftwareBrightness && !drv.Capabilities.SupportsHardwareBrightness,
                    "BoWei capabilities mismatch");
                Assert(drv.RefreshIntervalMs == 33 && drv.NativeWidth == 480 && drv.NativeHeight == 480,
                    "BoWei defaults mismatch");
                drv.SetBrightness(45);
                Assert(drv.Brightness == 45, "SetBrightness(45) failed");
                drv.SetBrightness(-10);
                Assert(drv.Brightness == 0, "SetBrightness(-10) did not clamp to 0");
                drv.SetBrightness(200);
                Assert(drv.Brightness == 100, "SetBrightness(200) did not clamp to 100");
            }
        }

        private static void TestUsbThermalrightTrofeoPacketizeAndVariant()
        {
            // 1. Packetize 1200B JPEG -> 3 data packets (496 + 496 + 208), padded to 4 packets = 2048B
            byte[] jpeg = new byte[1200];
            for (int i = 0; i < jpeg.Length; i++) jpeg[i] = (byte)((i * 37 + 11) & 0xFF);

            byte[] wire = UsbThermalrightTrofeoDriver.Packetize(jpeg);
            Assert(wire.Length == 4 * 512, "Expected 4-packet-aligned 2048B wire buffer, got " + wire.Length);

            int[] expectedLens = { 496, 496, 208 };
            for (int pkt = 0; pkt < 3; pkt++)
            {
                int off = pkt * 512;
                Assert(wire[off] == 0x01 && wire[off + 1] == 0xFF, "Packet " + pkt + " magic mismatch");
                int totalLen = wire[off + 2] | (wire[off + 3] << 8) | (wire[off + 4] << 16) | (wire[off + 5] << 24);
                int chunkLen = wire[off + 6] | (wire[off + 7] << 8);
                int pktCount = wire[off + 9] | (wire[off + 10] << 8);
                int pktIdx = wire[off + 11] | (wire[off + 12] << 8);
                Assert(totalLen == 1200 && chunkLen == expectedLens[pkt] && wire[off + 8] == 0x01 && pktCount == 3 && pktIdx == pkt,
                    string.Format("Packet {0} header mismatch (total={1}, len={2}, count={3}, idx={4})", pkt, totalLen, chunkLen, pktCount, pktIdx));
                for (int b = 0; b < chunkLen; b++)
                    Assert(wire[off + 16 + b] == jpeg[pkt * 496 + b], "Packet " + pkt + " payload mismatch at byte " + b);
            }
            for (int b = 3 * 512; b < 4 * 512; b++)
                Assert(wire[b] == 0, "4th padding packet must be zero-filled");

            // Exact 4*496 boundary -> 5 packets -> padded to 8 packets (4096B)
            byte[] exactBoundary = UsbThermalrightTrofeoDriver.Packetize(new byte[4 * 496]);
            Assert(exactBoundary.Length == 8 * 512, "Exact 4*496 boundary should pad to 8 packets (4096B), got " + exactBoundary.Length);

            // 2. Variant dimension mapping
            int vw, vh;
            Assert(UsbThermalrightTrofeoDriver.TryGetTrofeoVariantDimensions(4, out vw, out vh) && vw == 480 && vh == 1280,
                "Variant 4 should map to 480x1280");
            Assert(UsbThermalrightTrofeoDriver.TryGetTrofeoVariantDimensions(5, out vw, out vh) && vw == 440 && vh == 1920,
                "Variant 5 should map to 440x1920");
            Assert(!UsbThermalrightTrofeoDriver.TryGetTrofeoVariantDimensions(1, out vw, out vh) && vw == 1920 && vh == 462,
                "Default variant should fall back to 1920x462");

            // 3. Handshake ACK variant detection updates NativeWidth/NativeHeight and fires PanelChanged
            using (var drv = new UsbThermalrightTrofeoDriver())
            {
                int panelEvents = 0;
                drv.PanelChanged += () => { panelEvents++; };

                Assert(drv.NativeWidth == 1920 && drv.NativeHeight == 462 && drv.RefreshIntervalMs == 150 &&
                       drv.Capabilities.PreferredInput == FrameInputFormat.Bgra32,
                    "Default Thermalright Trofeo driver state mismatch");

                byte[] reply4 = new byte[16];
                reply4[0] = 0x03; reply4[1] = 0xFF; reply4[8] = 4;
                Assert(drv.ApplyHandshakeReplyForTest(reply4), "Variant 4 reply should report panel change");
                Assert(panelEvents == 1 && drv.NativeWidth == 480 && drv.NativeHeight == 1280,
                    "Variant 4 did not update dimensions or fire PanelChanged");

                // Repeating variant 4 must not re-fire PanelChanged
                Assert(!drv.ApplyHandshakeReplyForTest(reply4) && panelEvents == 1,
                    "Duplicate variant 4 reply must not fire PanelChanged");

                byte[] reply5 = new byte[16];
                reply5[0] = 0x03; reply5[1] = 0xFF; reply5[8] = 5;
                Assert(drv.ApplyHandshakeReplyForTest(reply5) && panelEvents == 2 && drv.NativeWidth == 440 && drv.NativeHeight == 1920,
                    "Variant 5 did not update dimensions or fire PanelChanged");

                byte[] replyDefault = new byte[16];
                replyDefault[0] = 0x03; replyDefault[1] = 0xFF; replyDefault[8] = 0;
                Assert(drv.ApplyHandshakeReplyForTest(replyDefault) && panelEvents == 3 && drv.NativeWidth == 1920 && drv.NativeHeight == 462,
                    "Default variant reply did not revert to 1920x462");

                // Short reply must be ignored safely
                Assert(!drv.ApplyHandshakeReplyForTest(new byte[4]) && panelEvents == 3,
                    "Short handshake reply must be ignored");
            }
        }

        private sealed class TearDetectingSlowDriver : ILcdDriver
        {
            private int _tornCount;
            private int _framesReceived;
            private byte _lastCompleteValue;

            public int TornCount => System.Threading.Volatile.Read(ref _tornCount);
            public int FramesReceived => System.Threading.Volatile.Read(ref _framesReceived);
            public byte LastCompleteValue => _lastCompleteValue;

            public string ScreenKey => "test-tear-screen";
            public string DisplayName => "TearDetectingSlowDriver";
            public string ProtocolId => "test-tear";
            public string ProtocolName => "test-tear";
            public string SerialNumber => "TEST-TEAR-001";
            public int Brightness => 100;
            public int NativeWidth => 64;
            public int NativeHeight => 64;
            public bool IsConnected => true;
            public DriverCapabilities Capabilities => new DriverCapabilities
            {
                PreferredInput = FrameInputFormat.Bgra32,
                StreamIntervalMs = 16
            };

            public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
            {
                int len = width * height * 4;
                byte expected = bgra[0];
                // Hold the buffer across multiple producer pushes to expose any double-buffer overwrite race.
                System.Threading.Thread.Sleep(6);
                for (int i = 0; i < len; i++)
                {
                    if (bgra[i] != expected)
                    {
                        System.Threading.Interlocked.Increment(ref _tornCount);
                        break;
                    }
                }
                _lastCompleteValue = expected;
                System.Threading.Interlocked.Increment(ref _framesReceived);
                return new DirectSendResult(true, "ok");
            }

            public DirectSendResult PushBitmap(Bitmap bmp) => new DirectSendResult(true, "ok");
            public void SetBrightness(int percent) { }
            public void ScreenOff() { }
            public void Stop() { }
            public void Dispose() { }
        }

        private static void TestAsyncDriverHostNoBgraTearing()
        {
            var inner = new TearDetectingSlowDriver();
            using (var host = new AsyncDriverHost(inner))
            {
                const int w = 64, h = 64;
                byte[] frame = new byte[w * h * 4];
                for (int f = 1; f <= 45; f++)
                {
                    byte val = (byte)f;
                    Array.Fill(frame, val);
                    host.PushBgra(frame, w, h);
                    if ((f % 3) == 0) System.Threading.Thread.Sleep(1);
                }

                // Wait for worker to drain the latest coalesced frame (45)
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 2000 && inner.LastCompleteValue != 45)
                    System.Threading.Thread.Sleep(10);

                Assert(inner.FramesReceived > 0, "Worker should have processed at least one frame");
                Assert(inner.TornCount == 0, "AsyncDriverHost double-buffer tearing detected: " + inner.TornCount);
                Assert(inner.LastCompleteValue == 45, "Latest coalesced frame (45) was not delivered, got " + inner.LastCompleteValue);
            }
        }

        private static void TestSinglePreviewSeqAndMultiDirectSeq()
        {
            var engine = new ContentEngine();
            try
            {
                // 1. Single-screen preview: PublishSinglePreviewWriting + TryConsumePreview must never drop alternating frames
                MethodInfo renderSingle = typeof(ContentEngine).GetMethod("RenderSinglePreview", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert(renderSingle != null, "RenderSinglePreview method not found");

                long lastSeq = 0;
                for (int i = 1; i <= 10; i++)
                {
                    renderSingle.Invoke(engine, new object[] { ScreenKeys.BoWei });
                    int cbCalls = 0;
                    bool consumed = engine.TryConsumePreview(ref lastSeq, (buf, w, h, s) =>
                    {
                        cbCalls++;
                        Assert(buf != null && w > 0 && h > 0, "Invalid single preview dimensions");
                    });
                    Assert(consumed && cbCalls == 1, "Single preview frame dropped on iteration " + i + " (lastSeq=" + lastSeq + ")");
                    Assert(lastSeq == i, "Expected monotonic preview seq " + i + ", got " + lastSeq);
                }

                // 2. Multi-screen preview: repeated dirty renders must produce monotonically increasing ReadySeq and never stall
                engine.SetTargets(false, true, false);
                engine.SetVisiblePreviewKeys(new[] { ScreenKeys.BoWei }, isFocusedMode: true);
                long multiSeq = 0;
                for (int i = 1; i <= 5; i++)
                {
                    engine.SetVisiblePreviewKeys(new[] { ScreenKeys.BoWei }, isFocusedMode: (i % 2) == 0);
                    engine.RenderVisiblePreviewsNowForTest();
                    byte firstR = 0;
                    bool got = engine.TryConsumePreview(ScreenKeys.BoWei, ref multiSeq, (buf, w, h, s) =>
                    {
                        if (buf != null && buf.Length >= 4) firstR = buf[2];
                    });
                    Assert(got, "Multi-screen preview frame missing on iteration " + i);
                    Assert(multiSeq >= i, "Multi-screen preview seq not advancing on iteration " + i);
                }
            }
            finally
            {
                engine.Shutdown();
            }
        }

        private static void TestProfileServiceBlobFailureAndOrphanCleanup()
        {
            string root = Path.Combine(Path.GetTempPath(), "LcdFusionBlobTest_" + Guid.NewGuid().ToString("N"));
            string mediaDir = Path.Combine(root, "media");
            string profilesDir = Path.Combine(root, "profiles");
            string lastPath = Path.Combine(root, "last-session.xml");
            Directory.CreateDirectory(mediaDir);
            Directory.CreateDirectory(profilesDir);
            try
            {
                // 1. If File.Move cannot place the target file (e.g. a directory occupies fullPath), SaveMediaBlobInto must NOT return a dangling ref
                byte[] sample = Encoding.UTF8.GetBytes("test-media-payload-0123456789");
                string expectedBlob = ProfileService.SaveMediaBlobInto(mediaDir, sample, ".png");
                Assert(!string.IsNullOrEmpty(expectedBlob) && File.Exists(Path.Combine(mediaDir, expectedBlob)),
                    "Normal SaveMediaBlobInto should succeed");

                string failDir = Path.Combine(root, "media-fail");
                Directory.CreateDirectory(failDir);
                // Occupy the exact target path with a subdirectory so File.Exists(fullPath) is false AND File.Move(tmp, fullPath) throws IOException
                Directory.CreateDirectory(Path.Combine(failDir, expectedBlob));
                string failedRef = ProfileService.SaveMediaBlobInto(failDir, sample, ".png");
                Assert(string.IsNullOrEmpty(failedRef),
                    "SaveMediaBlobInto must return empty string when File.Move fails and target file does not exist, got '" + failedRef + "'");

                // 2. Orphan cleanup: keep referenced blob and fresh unreferenced blob, delete old unreferenced orphan
                string liveBlob = expectedBlob;
                string freshOrphan = Path.Combine(mediaDir, "fresh_orphan.png");
                string staleOrphan = Path.Combine(mediaDir, "stale_orphan.png");
                File.WriteAllBytes(freshOrphan, new byte[] { 1, 2, 3 });
                File.WriteAllBytes(staleOrphan, new byte[] { 4, 5, 6 });
                File.SetLastWriteTimeUtc(staleOrphan, DateTime.UtcNow.AddHours(-3));

                var profile = new ProfileData
                {
                    BoWei = new SceneData { MediaBlobRef = liveBlob }
                };
                var xs = new XmlSerializer(typeof(ProfileData));
                using (var fs = new FileStream(lastPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    xs.Serialize(fs, profile);

                int deleted = ProfileService.CleanupOrphanedMediaBlobsIn(lastPath, profilesDir, mediaDir, TimeSpan.FromHours(1));
                Assert(deleted == 1, "Expected exactly 1 stale orphan deleted, got " + deleted);
                Assert(File.Exists(Path.Combine(mediaDir, liveBlob)), "Referenced live blob must not be deleted");
                Assert(File.Exists(freshOrphan), "Fresh unreferenced blob within grace period must not be deleted");
                Assert(!File.Exists(staleOrphan), "Stale orphan blob should have been deleted");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static void TestAppLoggerConcurrentFlush()
        {
            const int threads = 6;
            Exception err = null;
            var barrier = new System.Threading.Barrier(threads);
            var tasks = new System.Threading.Tasks.Task[threads];
            for (int t = 0; t < threads; t++)
            {
                int id = t;
                tasks[t] = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        barrier.SignalAndWait(2000);
                        for (int i = 0; i < 10; i++)
                        {
                            AppLogger.Info("TestFlush", "thread=" + id + " iter=" + i);
                            AppLogger.Flush(1500);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Threading.Interlocked.CompareExchange(ref err, ex, null);
                    }
                });
            }
            bool completed = System.Threading.Tasks.Task.WaitAll(tasks, 8000);
            Assert(completed, "Concurrent AppLogger.Flush timed out (possible deadlock/contention)");
            Assert(err == null, "Concurrent AppLogger.Flush threw: " + (err != null ? err.Message : ""));
        }

        private static void TestSensorSmootherPowerSanitization()
        {
            var smoother = new SensorService.SensorSmoother();

            // First reading with NaN power and no prior valid reading must clear HasCpuPower/HasGpuPower
            var r0 = new SensorReading
            {
                Available = true,
                HasCpuPower = true,
                CpuPowerW = double.NaN,
                HasGpuPower = true,
                GpuPowerW = double.PositiveInfinity
            };
            smoother.Apply(r0, 1000);
            Assert(!r0.HasCpuPower && r0.CpuPowerW == 0, "Initial NaN CpuPowerW should be cleared");
            Assert(!r0.HasGpuPower && r0.GpuPowerW == 0, "Initial Infinity GpuPowerW should be cleared");

            // Feed valid baseline power readings
            var r1 = new SensorReading
            {
                Available = true,
                HasCpuPower = true,
                CpuPowerW = 75.0,
                HasGpuPower = true,
                GpuPowerW = 210.0
            };
            smoother.Apply(r1, 2000);
            Assert(r1.HasCpuPower && Math.Abs(r1.CpuPowerW - 75.0) < 0.01, "Valid CpuPowerW baseline mismatch");
            Assert(r1.HasGpuPower && Math.Abs(r1.GpuPowerW - 210.0) < 0.01, "Valid GpuPowerW baseline mismatch");

            // Feed NaN / negative / out-of-range power readings; smoother must fall back to last valid EMA
            var r2 = new SensorReading
            {
                Available = true,
                HasCpuPower = true,
                CpuPowerW = -15.0,
                HasGpuPower = true,
                GpuPowerW = double.NaN
            };
            smoother.Apply(r2, 3000);
            Assert(r2.HasCpuPower && Math.Abs(r2.CpuPowerW - 75.0) < 0.01, "Negative CpuPowerW should fall back to baseline");
            Assert(r2.HasGpuPower && Math.Abs(r2.GpuPowerW - 210.0) < 0.01, "NaN GpuPowerW should fall back to baseline");
        }

        private static void TestTransportsExplicitSerialRejectsFallback()
        {
            // Explicit non-matching serialNumber must throw IOException rather than silently falling back to another device
            bool hidThrew = false;
            try
            {
                using (WinHidTransport.Open(0x0416, 0x5302, serialNumber: "NON_EXISTENT_SERIAL_VERIFIER_99999")) { }
            }
            catch (IOException)
            {
                hidThrew = true;
            }
            Assert(hidThrew, "WinHidTransport.Open with unmatched serialNumber must throw IOException");

            bool bulkThrew = false;
            try
            {
                using (UsbBulkTransport.Open(0x87AD, 0x70DB, serialNumber: "NON_EXISTENT_SERIAL_VERIFIER_99999")) { }
            }
            catch (IOException)
            {
                bulkThrew = true;
            }
            Assert(bulkThrew, "UsbBulkTransport.Open with unmatched serialNumber must throw IOException");
        }
    }
}
