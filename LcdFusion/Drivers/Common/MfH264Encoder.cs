using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Clean-room Windows Media Foundation H.264 Annex B encoder (in-box on Windows 10/11, zero GPL dependencies).
    /// Prefers hardware H.264 MFT (NVENC/QSV/AMF) with automatic fallback to Windows CMSH264EncoderMFT.
    /// Uses unsafe direct-to-buffer NV12 conversion and reuses COM samples/buffers to avoid per-frame unmanaged churn.
    /// </summary>
    internal sealed class MfH264Encoder : IDisposable
    {
        private const uint MF_VERSION = 0x00020070;
        private const uint MFSTARTUP_NOSOCKET = 1;
        private const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
        private const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D61);
        private const int MFT_MESSAGE_NOTIFY_BEGIN_STREAMING = 0x10000000;
        private const int MFT_MESSAGE_NOTIFY_START_OF_STREAM = 0x10000003;
        private const int MFT_MESSAGE_COMMAND_FLUSH = 0x00000000;
        private const int MFT_MESSAGE_COMMAND_DRAIN = 0x00000001;

        private const uint MFT_ENUM_FLAG_HARDWARE = 0x00000004;
        private const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x00000040;

        private static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new Guid("f79eac7d-e545-4387-bdee-d647d7bde42a");
        private static readonly Guid CLSID_CMSH264EncoderMFT = new Guid("6ca50344-051a-4ded-9779-a43305165e35");
        private static readonly Guid IID_IMFTransform = new Guid("bf94c121-5b05-4e6f-8000-ba598961414d");

        private static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_AVG_BITRATE = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        private static readonly Guid MF_MT_INTERLACE_MODE = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid MF_MT_FRAME_RATE = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        private static readonly Guid MF_MT_MPEG2_PROFILE = new Guid("ad76a80b-2d5c-4e0b-84fd-1d5c5ec856b7");
        private static readonly Guid MF_MT_YUV_MATRIX = new Guid("3e23d450-2c75-4d25-a00e-b91670d12327");
        private static readonly Guid MF_MT_VIDEO_NOMINAL_RANGE = new Guid("c21b8ee5-b956-4071-8daf-325edf5cab11");

        private static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFVideoFormat_H264 = new Guid("34363248-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFVideoFormat_NV12 = new Guid("3231564e-0000-0010-8000-00aa00389b71");

        private static readonly Guid CODECAPI_AVEncCommonRateControlMode = new Guid("1c0608e9-370c-4710-8a58-cb6181c42423");
        private static readonly Guid CODECAPI_AVEncCommonLowLatency = new Guid("9d3ecd55-89e8-490a-970a-0c9548d5a56e");
        private static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new Guid("8d390aac-dc5c-4200-b57f-814d04babab2");
        private static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new Guid("398c1b98-8353-475a-9ef2-8f265d260345");
        private static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new Guid("f7222374-2144-4815-b550-a37f8e12ee52");

        private const int MFT_OUTPUT_STREAM_PROVIDES_SAMPLES = 0x00000100;
        private const int MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES = 0x00000200;

        private static readonly object MfInitLock = new object();
        private static int _mfRefCount;

        private readonly int _width;
        private readonly int _height;
        private readonly int _fps;
        private readonly bool _fullRange;
        private readonly int _nv12Size;
        private readonly MemoryStream _outStream = new MemoryStream(65536);

        private IMFTransform _mft;
        private IMFActivate _hwActivate;
        private ICodecAPI _codecApi;
        private IMFSample _reusableInSample;
        private IMFMediaBuffer _reusableInBuf;
        private IMFSample _reusableOutSample;
        private IMFMediaBuffer _reusableOutBuf;
        private byte[] _copyChunk = new byte[65536];

        private bool _mfStarted;
        private bool _mftProvidesSamples;
        private bool _isHardware;
        private bool _disposed;
        private long _frameIndex;
        private int _outputBufSize;

        public int Width { get { return _width; } }
        public int Height { get { return _height; } }
        public int Fps { get { return _fps; } }
        public bool IsHardware { get { return _isHardware; } }
        public bool IsReady { get { return !_disposed && _mft != null; } }
        internal int LastProcessOutputHr { get; private set; }
        internal int OutputStreamFlags { get; private set; }

        public MfH264Encoder(int width, int height, int fps = 50, int bitrateBps = 8000000, bool fullRange = false)
        {
            if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
                throw new ArgumentException("H.264 encoder requires positive even dimensions.");

            _width = width;
            _height = height;
            _fps = Math.Max(1, Math.Min(60, fps));
            _fullRange = fullRange;
            _nv12Size = width * height * 3 / 2;

            AcquireMediaFoundation();
            _mfStarted = true;

            try
            {
                // Prefer hardware H.264 MFT (sync-only or low-latency HW encoder) with clean fallback to Windows software MFT.
                if (!TryInitializeHardwareMft(bitrateBps))
                {
                    InitializeSoftwareMft(bitrateBps);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static void AcquireMediaFoundation()
        {
            lock (MfInitLock)
            {
                if (_mfRefCount == 0)
                {
                    int hr = MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                }
                _mfRefCount++;
            }
        }

        private static void ReleaseMediaFoundation()
        {
            lock (MfInitLock)
            {
                if (_mfRefCount <= 0) return;
                _mfRefCount--;
                if (_mfRefCount == 0)
                {
                    try { MFShutdown(); } catch { }
                }
            }
        }

        ~MfH264Encoder()
        {
            DisposeInternal(false);
        }

        private bool TryInitializeHardwareMft(int bitrateBps)
        {
            IntPtr ppActivate = IntPtr.Zero;
            uint count = 0;
            try
            {
                var inType = new MFT_REGISTER_TYPE_INFO { guidMajorType = MFMediaType_Video, guidSubtype = MFVideoFormat_NV12 };
                var outType = new MFT_REGISTER_TYPE_INFO { guidMajorType = MFMediaType_Video, guidSubtype = MFVideoFormat_H264 };
                int hr = MFTEnumEx(
                    MFT_CATEGORY_VIDEO_ENCODER,
                    MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER,
                    ref inType,
                    ref outType,
                    out ppActivate,
                    out count);
                if (hr < 0 || count == 0 || ppActivate == IntPtr.Zero) return false;

                for (uint i = 0; i < count; i++)
                {
                    IntPtr pAct = Marshal.ReadIntPtr(ppActivate, (int)(i * IntPtr.Size));
                    if (pAct == IntPtr.Zero) continue;
                    IMFActivate act = null;
                    IMFTransform candidate = null;
                    bool activated = false;
                    try
                    {
                        act = (IMFActivate)Marshal.GetObjectForIUnknown(pAct);
                        Guid iid = IID_IMFTransform;
                        object obj;
                        if (act.ActivateObject(ref iid, out obj) < 0 || obj == null) continue;
                        activated = true;
                        candidate = (IMFTransform)obj;

                        // Skip async-only hardware MFTs (they require IMFMediaEventGenerator event pumping).
                        IMFAttributes attrs;
                        if (candidate.GetAttributes(out attrs) >= 0 && attrs != null)
                        {
                            try
                            {
                                Guid asyncKey = new Guid("f81a699a-649a-497d-8c73-29f8fed6ad7a"); // MF_TRANSFORM_ASYNC
                                uint isAsync;
                                if (attrs.GetUINT32(ref asyncKey, out isAsync) >= 0 && isAsync != 0)
                                    continue;
                            }
                            finally { Marshal.ReleaseComObject(attrs); }
                        }

                        _mft = candidate;
                        candidate = null;
                        _hwActivate = act;
                        act = null;
                        activated = false;
                        _codecApi = _mft as ICodecAPI;
                        ConfigureCodecApi(bitrateBps);
                        ConfigureMediaTypes(bitrateBps);
                        StartStreaming();
                        _isHardware = true;
                        return true;
                    }
                    catch
                    {
                        ReleaseMftState();
                    }
                    finally
                    {
                        if (candidate != null) { try { Marshal.ReleaseComObject(candidate); } catch { } }
                        if (activated && act != null) { try { act.ShutdownObject(); } catch { } }
                        if (act != null) { try { Marshal.ReleaseComObject(act); } catch { } }
                    }
                }
            }
            catch
            {
                ReleaseMftState();
            }
            finally
            {
                if (ppActivate != IntPtr.Zero)
                {
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr pAct = Marshal.ReadIntPtr(ppActivate, (int)(i * IntPtr.Size));
                        if (pAct != IntPtr.Zero) Marshal.Release(pAct);
                    }
                    Marshal.FreeCoTaskMem(ppActivate);
                }
            }
            return false;
        }

        private void InitializeSoftwareMft(int bitrateBps)
        {
            Type mftType = Type.GetTypeFromCLSID(CLSID_CMSH264EncoderMFT);
            if (mftType == null)
                throw new InvalidOperationException("Windows Media Foundation H.264 MFT not registered.");

            _mft = (IMFTransform)Activator.CreateInstance(mftType);
            _codecApi = _mft as ICodecAPI;
            ConfigureCodecApi(bitrateBps);
            ConfigureMediaTypes(bitrateBps);
            StartStreaming();
            _isHardware = false;
        }

        private void StartStreaming()
        {
            int hr = _mft.ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            hr = _mft.ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            RefreshOutputStreamInfo();
        }

        private void RefreshOutputStreamInfo()
        {
            MFT_OUTPUT_STREAM_INFO info;
            int hr = _mft.GetOutputStreamInfo(0, out info);
            OutputStreamFlags = hr >= 0 ? info.dwFlags : hr;
            _mftProvidesSamples = hr >= 0 && (info.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
            int neededSize = (hr >= 0 && info.cbSize > 0) ? Math.Max(info.cbSize, 262144) : 524288;
            if (neededSize != _outputBufSize)
            {
                ReleaseReusableOutSample();
                _outputBufSize = neededSize;
            }
        }

        private void EnsureReusableInSample()
        {
            if (_reusableInSample != null && _reusableInBuf != null) return;
            ReleaseReusableInSample();
            int hr = MFCreateSample(out _reusableInSample);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            hr = MFCreateMemoryBuffer(_nv12Size, out _reusableInBuf);
            if (hr < 0)
            {
                ReleaseReusableInSample();
                Marshal.ThrowExceptionForHR(hr);
            }
            _reusableInSample.AddBuffer(_reusableInBuf);
        }

        private void ReleaseReusableInSample()
        {
            if (_reusableInBuf != null) { try { Marshal.ReleaseComObject(_reusableInBuf); } catch { } _reusableInBuf = null; }
            if (_reusableInSample != null) { try { Marshal.ReleaseComObject(_reusableInSample); } catch { } _reusableInSample = null; }
        }

        private void EnsureReusableOutSample()
        {
            if (_reusableOutSample != null && _reusableOutBuf != null) return;
            ReleaseReusableOutSample();
            int hr = MFCreateSample(out _reusableOutSample);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            hr = MFCreateMemoryBuffer(_outputBufSize, out _reusableOutBuf);
            if (hr < 0)
            {
                ReleaseReusableOutSample();
                Marshal.ThrowExceptionForHR(hr);
            }
            _reusableOutSample.AddBuffer(_reusableOutBuf);
        }

        private void ReleaseReusableOutSample()
        {
            if (_reusableOutBuf != null) { try { Marshal.ReleaseComObject(_reusableOutBuf); } catch { } _reusableOutBuf = null; }
            if (_reusableOutSample != null) { try { Marshal.ReleaseComObject(_reusableOutSample); } catch { } _reusableOutSample = null; }
        }

        private void ConfigureCodecApi(int bitrateBps)
        {
            if (_codecApi == null) return;
            try
            {
                Guid k = CODECAPI_AVEncCommonRateControlMode;
                object cbr = (uint)0; // eAVEncCommonRateControlMode_CBR
                _codecApi.SetValue(ref k, ref cbr);
            }
            catch { }
            try
            {
                Guid k = CODECAPI_AVEncCommonLowLatency;
                object lowLat = true;
                _codecApi.SetValue(ref k, ref lowLat);
            }
            catch { }
            try
            {
                Guid k = CODECAPI_AVEncMPVDefaultBPictureCount;
                object bFrames = (uint)0;
                _codecApi.SetValue(ref k, ref bFrames);
            }
            catch { }
            try
            {
                Guid k = CODECAPI_AVEncCommonMeanBitRate;
                object br = (uint)Math.Max(500000, bitrateBps);
                _codecApi.SetValue(ref k, ref br);
            }
            catch { }
        }

        private static void CheckHr(int hr)
        {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }

        private void ConfigureMediaTypes(int bitrateBps)
        {
            ulong frameSize = ((ulong)(uint)_width << 32) | (uint)_height;
            ulong frameRate = ((ulong)(uint)_fps << 32) | 1UL;
            ulong par = (1UL << 32) | 1UL;

            // Output type (H.264 Annex B)
            IMFMediaType outType;
            CheckHr(MFCreateMediaType(out outType));
            try
            {
                CheckHr(outType.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
                CheckHr(outType.SetGUID(MF_MT_SUBTYPE, MFVideoFormat_H264));
                CheckHr(outType.SetUINT32(MF_MT_AVG_BITRATE, (uint)Math.Max(500000, bitrateBps)));
                CheckHr(outType.SetUINT32(MF_MT_INTERLACE_MODE, 2)); // Progressive
                CheckHr(outType.SetUINT64(MF_MT_FRAME_SIZE, frameSize));
                CheckHr(outType.SetUINT64(MF_MT_FRAME_RATE, frameRate));
                CheckHr(outType.SetUINT64(MF_MT_PIXEL_ASPECT_RATIO, par));
                outType.SetUINT32(MF_MT_MPEG2_PROFILE, 66); // Constrained Baseline (best effort)
                outType.SetUINT32(MF_MT_YUV_MATRIX, 2);     // BT.601
                outType.SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, _fullRange ? 1u : 2u);

                CheckHr(_mft.SetOutputType(0, outType, 0));
            }
            finally
            {
                Marshal.ReleaseComObject(outType);
            }

            // Input type (NV12)
            IMFMediaType inType;
            CheckHr(MFCreateMediaType(out inType));
            try
            {
                CheckHr(inType.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
                CheckHr(inType.SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12));
                CheckHr(inType.SetUINT32(MF_MT_INTERLACE_MODE, 2));
                CheckHr(inType.SetUINT64(MF_MT_FRAME_SIZE, frameSize));
                CheckHr(inType.SetUINT64(MF_MT_FRAME_RATE, frameRate));
                CheckHr(inType.SetUINT64(MF_MT_PIXEL_ASPECT_RATIO, par));
                inType.SetUINT32(MF_MT_YUV_MATRIX, 2);
                inType.SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, _fullRange ? 1u : 2u);

                CheckHr(_mft.SetInputType(0, inType, 0));
            }
            finally
            {
                Marshal.ReleaseComObject(inType);
            }
        }

        public void ForceKeyFrame()
        {
            if (_codecApi == null || _disposed) return;
            try
            {
                Guid k = CODECAPI_AVEncVideoForceKeyFrame;
                object one = (uint)1;
                _codecApi.SetValue(ref k, ref one);
            }
            catch { }
        }

        public void SetBitrate(int bitrateBps)
        {
            if (_codecApi == null || _disposed) return;
            try
            {
                Guid k = CODECAPI_AVEncCommonMeanBitRate;
                object br = (uint)Math.Max(500000, Math.Min(32000000, bitrateBps));
                _codecApi.SetValue(ref k, ref br);
            }
            catch { }
        }

        /// <summary>
        /// Encodes a BGRA32 frame and returns Annex B H.264 bytes (or null if encoder buffered input).
        /// </summary>
        public unsafe byte[] EncodeBgraFrame(byte[] bgra, bool forceKeyFrame = false)
        {
            if (_disposed || _mft == null) throw new ObjectDisposedException("MfH264Encoder");
            if (bgra == null || bgra.Length < _width * _height * 4)
                throw new ArgumentException("BGRA buffer too small.");

            if (forceKeyFrame) ForceKeyFrame();

            EnsureReusableInSample();
            IntPtr ptr;
            int maxLen, curLen;
            CheckHr(_reusableInBuf.Lock(out ptr, out maxLen, out curLen));
            try
            {
                if (maxLen < _nv12Size)
                    throw new InvalidOperationException("Media Foundation NV12 buffer smaller than required.");
                fixed (byte* pBgra = bgra)
                {
                    BgraToNv12Core(pBgra, _width, _height, (byte*)ptr, _fullRange);
                }
            }
            finally
            {
                _reusableInBuf.Unlock();
            }
            _reusableInBuf.SetCurrentLength(_nv12Size);

            long duration100Ns = 10000000L / _fps;
            _reusableInSample.SetSampleTime(_frameIndex * duration100Ns);
            _reusableInSample.SetSampleDuration(duration100Ns);
            _frameIndex++;

            CheckHr(_mft.ProcessInput(0, _reusableInSample, 0));

            return DrainOutput();
        }

        public byte[] Drain()
        {
            if (_disposed || _mft == null) return null;
            _mft.ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, IntPtr.Zero);
            return DrainOutput();
        }

        private bool RenegotiateOutputType()
        {
            IMFMediaType newType = null;
            try
            {
                int hr = _mft.GetOutputAvailableType(0, 0, out newType);
                if (hr < 0 || newType == null) return false;
                hr = _mft.SetOutputType(0, newType, 0);
                if (hr < 0) return false;
                RefreshOutputStreamInfo();
                return true;
            }
            finally
            {
                if (newType != null) Marshal.ReleaseComObject(newType);
            }
        }

        private byte[] DrainOutput()
        {
            _outStream.SetLength(0);
            _outStream.Position = 0;

            int streamChanges = 0;
            const int maxIterations = 64;

            for (int iter = 0; iter < maxIterations; iter++)
            {
                IMFSample mftProvidedSample = null;
                var dataBuf = new MFT_OUTPUT_DATA_BUFFER
                {
                    dwStreamID = 0,
                    pSample = IntPtr.Zero,
                    dwStatus = 0,
                    pEvents = IntPtr.Zero
                };

                try
                {
                    if (!_mftProvidesSamples)
                    {
                        EnsureReusableOutSample();
                        _reusableOutBuf.SetCurrentLength(0);
                        dataBuf.pSample = Marshal.GetIUnknownForObject(_reusableOutSample);
                    }

                    int status;
                    int hr = _mft.ProcessOutput(0, 1, ref dataBuf, out status);
                    LastProcessOutputHr = hr;

                    if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT)
                        break;

                    if (hr == MF_E_TRANSFORM_STREAM_CHANGE)
                    {
                        streamChanges++;
                        if (streamChanges > 4 || !RenegotiateOutputType())
                            break;
                        continue;
                    }

                    if (hr < 0)
                        break;

                    IMFSample sampleToRead;
                    if (_mftProvidesSamples)
                    {
                        if (dataBuf.pSample == IntPtr.Zero) continue;
                        mftProvidedSample = (IMFSample)Marshal.GetObjectForIUnknown(dataBuf.pSample);
                        sampleToRead = mftProvidedSample;
                    }
                    else
                    {
                        // Do NOT call GetObjectForIUnknown on our own caller sample (would bump RCW refcount to 2 and leak).
                        sampleToRead = _reusableOutSample;
                    }

                    if (sampleToRead != null)
                    {
                        IMFMediaBuffer contig;
                        if (sampleToRead.ConvertToContiguousBuffer(out contig) >= 0 && contig != null)
                        {
                            try
                            {
                                IntPtr ptr;
                                int maxLen, curLen;
                                if (contig.Lock(out ptr, out maxLen, out curLen) >= 0)
                                {
                                    try
                                    {
                                        if (curLen > 0)
                                        {
                                            if (_copyChunk.Length < curLen)
                                                _copyChunk = new byte[Math.Max(curLen, _copyChunk.Length * 2)];
                                            Marshal.Copy(ptr, _copyChunk, 0, curLen);
                                            _outStream.Write(_copyChunk, 0, curLen);
                                        }
                                    }
                                    finally
                                    {
                                        contig.Unlock();
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(contig);
                            }
                        }
                    }
                }
                finally
                {
                    if (dataBuf.pSample != IntPtr.Zero) Marshal.Release(dataBuf.pSample);
                    if (dataBuf.pEvents != IntPtr.Zero) Marshal.Release(dataBuf.pEvents);
                    if (mftProvidedSample != null) Marshal.ReleaseComObject(mftProvidedSample);
                }
            }

            if (_outStream.Length == 0) return null;
            int total = (int)_outStream.Length;
            byte[] result = new byte[total];
            Buffer.BlockCopy(_outStream.GetBuffer(), 0, result, 0, total);
            return result;
        }

        /// <summary>
        /// Converts BGRA32 to NV12 (BT.601 limited or full range) with 2x2 row-pair unrolling and averaged 2x2 chroma.
        /// </summary>
        internal static unsafe void BgraToNv12(byte[] bgra, int width, int height, byte[] nv12, bool fullRange)
        {
            if (bgra == null || nv12 == null || width <= 0 || height <= 0) return;
            if (bgra.Length < width * height * 4 || nv12.Length < width * height * 3 / 2) return;
            fixed (byte* pBgra = bgra)
            fixed (byte* pNv12 = nv12)
            {
                BgraToNv12Core(pBgra, width, height, pNv12, fullRange);
            }
        }

        private static unsafe void BgraToNv12Core(byte* bgra, int width, int height, byte* nv12, bool fullRange)
        {
            int stride = width * 4;
            byte* yPlane = nv12;
            byte* uvPlane = nv12 + width * height;

            if (fullRange)
            {
                for (int y = 0; y < height; y += 2)
                {
                    byte* s0 = bgra + y * stride;
                    byte* s1 = s0 + stride;
                    byte* y0 = yPlane + y * width;
                    byte* y1 = y0 + width;
                    byte* uv = uvPlane + (y >> 1) * width;

                    for (int x = 0; x < width; x += 2)
                    {
                        int b00 = s0[0], g00 = s0[1], r00 = s0[2];
                        int b01 = s0[4], g01 = s0[5], r01 = s0[6];
                        int b10 = s1[0], g10 = s1[1], r10 = s1[2];
                        int b11 = s1[4], g11 = s1[5], r11 = s1[6];

                        y0[0] = ClampByte((77 * r00 + 150 * g00 + 29 * b00 + 128) >> 8);
                        y0[1] = ClampByte((77 * r01 + 150 * g01 + 29 * b01 + 128) >> 8);
                        y1[0] = ClampByte((77 * r10 + 150 * g10 + 29 * b10 + 128) >> 8);
                        y1[1] = ClampByte((77 * r11 + 150 * g11 + 29 * b11 + 128) >> 8);

                        int rAvg = (r00 + r01 + r10 + r11 + 2) >> 2;
                        int gAvg = (g00 + g01 + g10 + g11 + 2) >> 2;
                        int bAvg = (b00 + b01 + b10 + b11 + 2) >> 2;

                        uv[0] = ClampByte(((-43 * rAvg - 85 * gAvg + 128 * bAvg + 128) >> 8) + 128);
                        uv[1] = ClampByte(((128 * rAvg - 107 * gAvg - 21 * bAvg + 128) >> 8) + 128);

                        s0 += 8; s1 += 8; y0 += 2; y1 += 2; uv += 2;
                    }
                }
            }
            else
            {
                for (int y = 0; y < height; y += 2)
                {
                    byte* s0 = bgra + y * stride;
                    byte* s1 = s0 + stride;
                    byte* y0 = yPlane + y * width;
                    byte* y1 = y0 + width;
                    byte* uv = uvPlane + (y >> 1) * width;

                    for (int x = 0; x < width; x += 2)
                    {
                        int b00 = s0[0], g00 = s0[1], r00 = s0[2];
                        int b01 = s0[4], g01 = s0[5], r01 = s0[6];
                        int b10 = s1[0], g10 = s1[1], r10 = s1[2];
                        int b11 = s1[4], g11 = s1[5], r11 = s1[6];

                        y0[0] = ClampByte(((66 * r00 + 129 * g00 + 25 * b00 + 128) >> 8) + 16);
                        y0[1] = ClampByte(((66 * r01 + 129 * g01 + 25 * b01 + 128) >> 8) + 16);
                        y1[0] = ClampByte(((66 * r10 + 129 * g10 + 25 * b10 + 128) >> 8) + 16);
                        y1[1] = ClampByte(((66 * r11 + 129 * g11 + 25 * b11 + 128) >> 8) + 16);

                        int rAvg = (r00 + r01 + r10 + r11 + 2) >> 2;
                        int gAvg = (g00 + g01 + g10 + g11 + 2) >> 2;
                        int bAvg = (b00 + b01 + b10 + b11 + 2) >> 2;

                        uv[0] = ClampByte(((-38 * rAvg - 74 * gAvg + 112 * bAvg + 128) >> 8) + 128);
                        uv[1] = ClampByte(((112 * rAvg - 94 * gAvg - 18 * bAvg + 128) >> 8) + 128);

                        s0 += 8; s1 += 8; y0 += 2; y1 += 2; uv += 2;
                    }
                }
            }
        }

        private static byte ClampByte(int v)
        {
            return (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
        }

        /// <summary>
        /// Splits an Annex B stream into blocks of at most maxBlockSize bytes (202,752 B for TURZX V1.x).
        /// </summary>
        internal static List<byte[]> SplitAnnexBBlocks(byte[] annexB, int maxBlockSize = 202752)
        {
            var blocks = new List<byte[]>();
            if (annexB == null || annexB.Length == 0) return blocks;
            if (annexB.Length <= maxBlockSize)
            {
                blocks.Add(annexB);
                return blocks;
            }

            int offset = 0;
            while (offset < annexB.Length)
            {
                int take = Math.Min(maxBlockSize, annexB.Length - offset);
                byte[] block = new byte[take];
                Buffer.BlockCopy(annexB, offset, block, 0, take);
                blocks.Add(block);
                offset += take;
            }
            return blocks;
        }

        private void ReleaseMftState()
        {
            ReleaseReusableInSample();
            ReleaseReusableOutSample();
            if (_mft != null)
            {
                try { _mft.ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, IntPtr.Zero); } catch { }
                try { _mft.ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, IntPtr.Zero); } catch { }
                try { Marshal.ReleaseComObject(_mft); } catch { }
                _mft = null;
                _codecApi = null;
            }
            if (_hwActivate != null)
            {
                try { _hwActivate.ShutdownObject(); } catch { }
                try { Marshal.ReleaseComObject(_hwActivate); } catch { }
                _hwActivate = null;
            }
        }

        public void Dispose()
        {
            DisposeInternal(true);
            GC.SuppressFinalize(this);
        }

        private void DisposeInternal(bool disposing)
        {
            if (_disposed) return;
            _disposed = true;
            // Never call Marshal.ReleaseComObject or MFShutdown on the GC finalizer thread.
            if (disposing)
            {
                ReleaseMftState();
                try { _outStream.Dispose(); } catch { }
                if (_mfStarted)
                {
                    _mfStarted = false;
                    ReleaseMediaFoundation();
                }
            }
        }

        #region Media Foundation P/Invoke & COM Interfaces

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFStartup(uint version, uint dwFlags);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFShutdown();

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateSample(out IMFSample ppIMFSample);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateMemoryBuffer(int cbMaxLength, out IMFMediaBuffer ppBuffer);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFTEnumEx(
            Guid guidCategory,
            uint Flags,
            ref MFT_REGISTER_TYPE_INFO pInputType,
            ref MFT_REGISTER_TYPE_INFO pOutputType,
            out IntPtr pppMFTActivate,
            out uint pcMFTActivate);

        [StructLayout(LayoutKind.Sequential)]
        private struct MFT_REGISTER_TYPE_INFO
        {
            public Guid guidMajorType;
            public Guid guidSubtype;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MFT_INPUT_STREAM_INFO
        {
            public long hnsMaxLatency;
            public int dwFlags;
            public int cbSize;
            public int cbMaxLookahead;
            public int cbAlignment;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MFT_OUTPUT_STREAM_INFO
        {
            public int dwFlags;
            public int cbSize;
            public int cbAlignment;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MFT_OUTPUT_DATA_BUFFER
        {
            public int dwStreamID;
            public IntPtr pSample;
            public int dwStatus;
            public IntPtr pEvents;
        }

        [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFAttributes
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr value, out bool pbResult);
            [PreserveSig] int Compare(IMFAttributes pTheirs, int matchType, out bool pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, uint unValue);
            [PreserveSig] int SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, ulong unValue);
            [PreserveSig] int SetDouble([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, double fValue);
            [PreserveSig] int SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [In, MarshalAs(UnmanagedType.LPStruct)] Guid guidValue);
            [PreserveSig] int SetString([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] int SetBlob([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, byte[] pBuf, uint cbBufSize);
            [PreserveSig] int SetUnknown([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount(out uint pcItems);
            [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] int CopyAllItems(IMFAttributes pDest);
        }

        [ComImport, Guid("7fee9e9a-4a89-47a6-899c-b6a53a70fb67"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFActivate : IMFAttributes
        {
            [PreserveSig] new int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] new int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] new int CompareItem(ref Guid guidKey, IntPtr value, out bool pbResult);
            [PreserveSig] new int Compare(IMFAttributes pTheirs, int matchType, out bool pbResult);
            [PreserveSig] new int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] new int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] new int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] new int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] new int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] new int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] new int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] new int GetBlob(ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] new int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] new int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] new int SetItem(ref Guid guidKey, IntPtr value);
            [PreserveSig] new int DeleteItem(ref Guid guidKey);
            [PreserveSig] new int DeleteAllItems();
            [PreserveSig] new int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, uint unValue);
            [PreserveSig] new int SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, ulong unValue);
            [PreserveSig] new int SetDouble([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, double fValue);
            [PreserveSig] new int SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [In, MarshalAs(UnmanagedType.LPStruct)] Guid guidValue);
            [PreserveSig] new int SetString([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] new int SetBlob([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, byte[] pBuf, uint cbBufSize);
            [PreserveSig] new int SetUnknown([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] new int LockStore();
            [PreserveSig] new int UnlockStore();
            [PreserveSig] new int GetCount(out uint pcItems);
            [PreserveSig] new int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] new int CopyAllItems(IMFAttributes pDest);
            [PreserveSig] int ActivateObject(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
            [PreserveSig] int ShutdownObject();
            [PreserveSig] int DetachObject();
        }

        [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFMediaType : IMFAttributes
        {
            [PreserveSig] new int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] new int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] new int CompareItem(ref Guid guidKey, IntPtr value, out bool pbResult);
            [PreserveSig] new int Compare(IMFAttributes pTheirs, int matchType, out bool pbResult);
            [PreserveSig] new int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] new int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] new int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] new int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] new int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] new int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] new int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] new int GetBlob(ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] new int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] new int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] new int SetItem(ref Guid guidKey, IntPtr value);
            [PreserveSig] new int DeleteItem(ref Guid guidKey);
            [PreserveSig] new int DeleteAllItems();
            [PreserveSig] new int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, uint unValue);
            [PreserveSig] new int SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, ulong unValue);
            [PreserveSig] new int SetDouble([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, double fValue);
            [PreserveSig] new int SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [In, MarshalAs(UnmanagedType.LPStruct)] Guid guidValue);
            [PreserveSig] new int SetString([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] new int SetBlob([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, byte[] pBuf, uint cbBufSize);
            [PreserveSig] new int SetUnknown([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] new int LockStore();
            [PreserveSig] new int UnlockStore();
            [PreserveSig] new int GetCount(out uint pcItems);
            [PreserveSig] new int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] new int CopyAllItems(IMFAttributes pDest);
            [PreserveSig] int GetMajorType(out Guid pguidMajorType);
            [PreserveSig] int IsCompressedFormat(out bool pfCompressed);
            [PreserveSig] int IsEqual(IMFMediaType pIMediaType, out uint pdwFlags);
            [PreserveSig] int GetRepresentation(Guid guidRepresentation, out IntPtr ppvRepresentation);
            [PreserveSig] int FreeRepresentation(Guid guidRepresentation, IntPtr pvRepresentation);
        }

        [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr ppbBuffer, out int pcbMaxLength, out int pcbCurrentLength);
            [PreserveSig] int Unlock();
            [PreserveSig] int GetCurrentLength(out int pcbCurrentLength);
            [PreserveSig] int SetCurrentLength(int cbCurrentLength);
            [PreserveSig] int GetMaxLength(out int pcbMaxLength);
        }

        [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFSample : IMFAttributes
        {
            [PreserveSig] new int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] new int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] new int CompareItem(ref Guid guidKey, IntPtr value, out bool pbResult);
            [PreserveSig] new int Compare(IMFAttributes pTheirs, int matchType, out bool pbResult);
            [PreserveSig] new int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] new int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] new int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] new int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] new int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] new int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] new int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] new int GetBlob(ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] new int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] new int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] new int SetItem(ref Guid guidKey, IntPtr value);
            [PreserveSig] new int DeleteItem(ref Guid guidKey);
            [PreserveSig] new int DeleteAllItems();
            [PreserveSig] new int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, uint unValue);
            [PreserveSig] new int SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, ulong unValue);
            [PreserveSig] new int SetDouble([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, double fValue);
            [PreserveSig] new int SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [In, MarshalAs(UnmanagedType.LPStruct)] Guid guidValue);
            [PreserveSig] new int SetString([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] new int SetBlob([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, byte[] pBuf, uint cbBufSize);
            [PreserveSig] new int SetUnknown([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] new int LockStore();
            [PreserveSig] new int UnlockStore();
            [PreserveSig] new int GetCount(out uint pcItems);
            [PreserveSig] new int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] new int CopyAllItems(IMFAttributes pDest);
            [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
            [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
            [PreserveSig] int GetSampleTime(out long phnsSampleTime);
            [PreserveSig] int SetSampleTime(long hnsSampleTime);
            [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
            [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
            [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
            [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
            [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
            [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
            [PreserveSig] int RemoveBufferByIndex(uint dwIndex);
            [PreserveSig] int RemoveAllBuffers();
            [PreserveSig] int GetTotalLength(out uint pcbTotalLength);
            [PreserveSig] int CopyToBuffer(IMFMediaBuffer pBuffer);
        }

        [ComImport, Guid("bf94c121-5b05-4e6f-8000-ba598961414d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFTransform
        {
            [PreserveSig] int GetStreamLimits(out int pdwInputMinimum, out int pdwInputMaximum, out int pdwOutputMinimum, out int pdwOutputMaximum);
            [PreserveSig] int GetStreamCount(out int pcInputStreams, out int pcOutputStreams);
            [PreserveSig] int GetStreamIDs(int dwInputIDArraySize, [Out] int[] pdwInputIDs, int dwOutputIDArraySize, [Out] int[] pdwOutputIDs);
            [PreserveSig] int GetInputStreamInfo(int dwInputStreamID, out MFT_INPUT_STREAM_INFO pStreamInfo);
            [PreserveSig] int GetOutputStreamInfo(int dwOutputStreamID, out MFT_OUTPUT_STREAM_INFO pStreamInfo);
            [PreserveSig] int GetAttributes(out IMFAttributes pAttributes);
            [PreserveSig] int GetInputStreamAttributes(int dwInputStreamID, out IMFAttributes pAttributes);
            [PreserveSig] int GetOutputStreamAttributes(int dwOutputStreamID, out IMFAttributes pAttributes);
            [PreserveSig] int DeleteInputStream(int dwStreamID);
            [PreserveSig] int AddInputStreams(int cStreams, [In] int[] adwStreamIDs);
            [PreserveSig] int GetInputAvailableType(int dwInputStreamID, int dwTypeIndex, out IMFMediaType ppType);
            [PreserveSig] int GetOutputAvailableType(int dwOutputStreamID, int dwTypeIndex, out IMFMediaType ppType);
            [PreserveSig] int SetInputType(int dwInputStreamID, IMFMediaType pType, int dwFlags);
            [PreserveSig] int SetOutputType(int dwOutputStreamID, IMFMediaType pType, int dwFlags);
            [PreserveSig] int GetInputCurrentType(int dwInputStreamID, out IMFMediaType ppType);
            [PreserveSig] int GetOutputCurrentType(int dwOutputStreamID, out IMFMediaType ppType);
            [PreserveSig] int GetInputStatus(int dwInputStreamID, out int pdwFlags);
            [PreserveSig] int GetOutputStatus(out int pdwFlags);
            [PreserveSig] int SetOutputBounds(long hnsLowerBound, long hnsUpperBound);
            [PreserveSig] int ProcessEvent(int dwInputStreamID, IntPtr pEvent);
            [PreserveSig] int ProcessMessage(int eMessage, IntPtr ulParam);
            [PreserveSig] int ProcessInput(int dwInputStreamID, IMFSample pSample, int dwFlags);
            [PreserveSig] int ProcessOutput(int dwFlags, int cOutputBufferCount, ref MFT_OUTPUT_DATA_BUFFER pOutputSamples, out int pdwStatus);
        }

        [ComImport, Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICodecAPI
        {
            [PreserveSig] int IsSupported(ref Guid Api);
            [PreserveSig] int IsModifiable(ref Guid Api);
            [PreserveSig] int GetParameterRange(ref Guid Api, out object ValueMin, out object ValueMax, out object SteppingDelta);
            [PreserveSig] int GetParameterValues(ref Guid Api, out IntPtr Values, out uint ValuesCount);
            [PreserveSig] int GetDefaultValue(ref Guid Api, out object Value);
            [PreserveSig] int GetValue(ref Guid Api, [MarshalAs(UnmanagedType.Struct)] out object Value);
            [PreserveSig] int SetValue(ref Guid Api, [In, MarshalAs(UnmanagedType.Struct)] ref object Value);
            [PreserveSig] int RegisterForEvent(ref Guid Api, IntPtr userData);
            [PreserveSig] int UnregisterForEvent(ref Guid Api);
            [PreserveSig] int SetAllDefaults();
            [PreserveSig] int SetValueWithNotify(ref Guid Api, ref object Value, out IntPtr ChangedParam, out uint ChangedParamCount);
            [PreserveSig] int SetAllDefaultsWithNotify(out IntPtr ChangedParam, out uint ChangedParamCount);
            [PreserveSig] int GetAllSettings(IntPtr pStream);
            [PreserveSig] int SetAllSettings(IntPtr pStream);
            [PreserveSig] int SetAllSettingsWithNotify(IntPtr pStream, out IntPtr ChangedParam, out uint ChangedParamCount);
        }

        #endregion
    }
}
