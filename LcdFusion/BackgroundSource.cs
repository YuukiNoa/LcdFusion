using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace LcdFusion
{
    // Common contract for any drawable LCD background media (static image, GIF, external wallpaper renderer).
    internal interface IBackgroundSource : IDisposable
    {
        bool IsAnimated { get; }
        bool HasPendingFrame { get; }
        ulong FrameSequence { get; }
        string StatusError { get; }

        void Advance(int deltaMs);
        Image AcquireFrame();
        void MarkFrameConsumed();
    }

    internal sealed class StaticImageSource : IBackgroundSource
    {
        private Image _image;
        private bool _consumed;

        public StaticImageSource(Image image)
        {
            _image = image;
        }

        public bool IsAnimated { get { return false; } }
        public bool HasPendingFrame { get { return !_consumed && _image != null; } }
        public ulong FrameSequence { get { return _image != null ? 1UL : 0UL; } }
        public string StatusError { get { return null; } }

        public void Advance(int deltaMs) { }

        public Image AcquireFrame() { return _image; }

        public void MarkFrameConsumed() { _consumed = true; }

        public void Dispose()
        {
            if (_image != null)
            {
                try { _image.Dispose(); } catch { }
                _image = null;
            }
        }
    }

    // Decodes one GIF and exposes the current frame with per-frame timing, frame-sequence tracking,
    // and cached active frame selection (avoids redundant SelectActiveFrame decoding on unchanged frames).
    internal sealed class GifState : IBackgroundSource
    {
        private readonly Image _image;
        private readonly MemoryStream _stream;
        private readonly int[] _delaysMs;
        private readonly int _count;
        private readonly int _totalCycleMs;
        private int _index;
        private int _selectedIndex = -1;
        private int _elapsed;
        private bool _dirty = true;
        private ulong _frameSeq = 1UL;

        private GifState(Image image, MemoryStream stream, int[] delays)
        {
            _image = image;
            _stream = stream;
            _delaysMs = delays;
            _count = delays.Length;
            int total = 0;
            for (int i = 0; i < delays.Length; i++) total += delays[i];
            _totalCycleMs = total;
        }

        public bool IsAnimated { get { return _count > 1; } }
        public bool HasPendingFrame { get { return _dirty; } }
        public ulong FrameSequence { get { return _frameSeq; } }
        public string StatusError { get { return null; } }

        public static GifState Load(string path)
        {
            return LoadBytes(File.ReadAllBytes(path));
        }

        public static GifState LoadBytes(byte[] data)
        {
            MemoryStream stream = new MemoryStream(data);
            Image image = null;
            try
            {
                image = Image.FromStream(stream);
                int count = 1;
                try { count = image.GetFrameCount(FrameDimension.Time); } catch { count = 1; }
                if (count < 1) count = 1;
                int[] delays = new int[count];
                try
                {
                    PropertyItem item = image.GetPropertyItem(0x5100);
                    byte[] val = item != null ? item.Value : null;
                    for (int i = 0; i < count; i++)
                    {
                        int ticks = (val != null && (i + 1) * 4 <= val.Length)
                            ? BitConverter.ToInt32(val, i * 4) * 10
                            : 100;
                        delays[i] = ticks <= 10 ? 100 : ticks;
                    }
                }
                catch
                {
                    for (int i = 0; i < count; i++) delays[i] = 100;
                }
                return new GifState(image, stream, delays);
            }
            catch
            {
                if (image != null) { try { image.Dispose(); } catch { } }
                try { stream.Dispose(); } catch { }
                throw;
            }
        }

        public Image CurrentFrame()
        {
            if (_selectedIndex != _index)
            {
                _image.SelectActiveFrame(FrameDimension.Time, _index);
                _selectedIndex = _index;
            }
            return _image;
        }

        public Image AcquireFrame()
        {
            return CurrentFrame();
        }

        public void MarkFrameConsumed()
        {
            _dirty = false;
        }

        public void Advance(int deltaMs)
        {
            if (_count <= 1 || deltaMs <= 0) return;
            int prev = _index;
            _elapsed += deltaMs;
            // Prevent post-sleep/stall fast-forward bursts by wrapping elapsed across full animation cycles.
            if (_totalCycleMs > 0 && _elapsed >= _totalCycleMs)
                _elapsed %= _totalCycleMs;

            int guard = 0;
            while (_elapsed >= _delaysMs[_index] && guard++ < _count + 1)
            {
                _elapsed -= _delaysMs[_index];
                _index = (_index + 1) % _count;
            }
            if (_index != prev)
            {
                _dirty = true;
                _frameSeq++;
            }
        }

        public void Dispose()
        {
            try { _image.Dispose(); } catch { }
            try { _stream.Dispose(); } catch { }
        }
    }
}
