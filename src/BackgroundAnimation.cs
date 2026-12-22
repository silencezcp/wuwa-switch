using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading;

namespace WuWaSwitch
{
    /// <summary>
    /// Official launcher animated background. The clip published by the official launcher CDN
    /// (H.264, 15 s seamless loop) is packed as 8 fps JPEG frames into one embedded resource.
    /// Frames are decoded lazily with a small LRU cache on a background worker so the UI only
    /// pays one JPEG decode ahead of playback and never holds the whole loop in memory.
    /// </summary>
    internal sealed class BackgroundAnimation : IDisposable
    {
        private const int CacheLimit = 10;
        private readonly byte[] _pack;
        private readonly long[] _offsets;
        private readonly int[] _lengths;
        private readonly int _count;
        private readonly int _width;
        private readonly int _height;
        private readonly int _fps;
        private readonly object _sync = new object();
        private readonly Dictionary<int, Bitmap> _cache = new Dictionary<int, Bitmap>();
        private readonly List<int> _order = new List<int>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private Thread _worker;
        private volatile bool _stop;
        private volatile bool _disposed;
        private int _wantA = -1;
        private int _wantB = -1;
        private int _activeA = -1;
        private int _activeB = -1;
        private double _origin = Double.NaN;

        public int FrameCount { get { return _count; } }
        public int Fps { get { return _fps; } }
        public int Width { get { return _width; } }
        public int Height { get { return _height; } }

        public static BackgroundAnimation TryLoad(Assembly assembly, string resourceName)
        {
            if (assembly == null) return null;
            using (Stream stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null) return null;
                byte[] data = new byte[stream.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = stream.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read != data.Length) return null;
                return new BackgroundAnimation(data);
            }
        }

        /// <summary>Loads a pack from a cached official background file (used by the auto-updater).</summary>
        public static BackgroundAnimation TryLoadFile(string path)
        {
            if (String.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try { return new BackgroundAnimation(File.ReadAllBytes(path)); }
            catch { return null; }
        }

        public static BackgroundAnimation TryLoadBytes(byte[] pack)
        {
            try { return new BackgroundAnimation(pack); }
            catch { return null; }
        }

        private BackgroundAnimation(byte[] pack)
        {
            if (pack == null || pack.Length < 32 || pack[0] != (byte)'W' || pack[1] != (byte)'W' ||
                pack[2] != (byte)'B' || pack[3] != (byte)'G')
                throw new SwitchException("动图帧资源头无效。");
            int version = BitConverter.ToInt32(pack, 4);
            _count = BitConverter.ToInt32(pack, 8);
            _width = BitConverter.ToInt32(pack, 12);
            _height = BitConverter.ToInt32(pack, 16);
            _fps = BitConverter.ToInt32(pack, 20);
            if (version != 1 || _count <= 0 || _width <= 0 || _height <= 0 || _fps <= 0)
                throw new SwitchException("动图帧资源参数无效。");
            int tableStart = 28;
            long dataStart = tableStart + (long)_count * 12;
            if (dataStart > pack.Length) throw new SwitchException("动图帧索引超出资源长度。");
            _offsets = new long[_count];
            _lengths = new int[_count];
            for (int i = 0; i < _count; i++)
            {
                _offsets[i] = BitConverter.ToInt64(pack, tableStart + i * 8);
                _lengths[i] = BitConverter.ToInt32(pack, tableStart + _count * 8 + i * 4);
                if (_offsets[i] < dataStart || _lengths[i] <= 0 || _offsets[i] + _lengths[i] > pack.Length)
                    throw new SwitchException("动图帧索引损坏。");
            }
            _pack = pack;
        }

        private void EnsureWorker()
        {
            if (_worker != null) return;
            _worker = new Thread(WorkerLoop);
            _worker.IsBackground = true;
            _worker.Name = "WuWaSwitch.BackgroundPrefetch";
            _worker.Start();
        }

        private void RequestWarm(int a, int b)
        {
            _wantA = a;
            _wantB = b;
            try { _wake.Set(); }
            catch { }
        }

        private void WorkerLoop()
        {
            while (!_stop)
            {
                try { _wake.WaitOne(400); }
                catch { break; }
                if (_stop) break;
                DecodeInto(_wantA);
                DecodeInto(_wantB);
            }
        }

        private void DecodeInto(int index)
        {
            if (index < 0 || index >= _count) return;
            lock (_sync)
            {
                if (_disposed || _cache.ContainsKey(index)) return;
            }
            Bitmap bitmap = Decode(index);
            if (bitmap == null) return;
            lock (_sync)
            {
                if (_disposed || _cache.ContainsKey(index))
                {
                    bitmap.Dispose();
                    return;
                }
                _cache[index] = bitmap;
                _order.Add(index);
                TrimLocked();
            }
        }

        private Bitmap Decode(int index)
        {
            try
            {
                using (MemoryStream ms = new MemoryStream(_pack, (int)_offsets[index], _lengths[index], false))
                using (Image image = Image.FromStream(ms, true, true))
                    return new Bitmap(image);
            }
            catch { return null; }
        }

        private Bitmap GetFrameLocked(int index)
        {
            Bitmap cached;
            if (_cache.TryGetValue(index, out cached))
            {
                _order.Remove(index);
                _order.Add(index);
                return cached;
            }
            Bitmap bitmap = Decode(index);
            if (bitmap == null) return null;
            _cache[index] = bitmap;
            _order.Add(index);
            TrimLocked();
            return bitmap;
        }

        private void TrimLocked()
        {
            while (_order.Count > CacheLimit)
            {
                int victim = _order[0];
                _order.RemoveAt(0);
                if (victim == _activeA || victim == _activeB)
                {
                    _order.Add(victim);
                    continue;
                }
                Bitmap bitmap;
                if (_cache.TryGetValue(victim, out bitmap))
                {
                    _cache.Remove(victim);
                    bitmap.Dispose();
                }
            }
        }

        private RectangleF CoverSource(float destAspect)
        {
            float frameAspect = (float)_width / _height;
            if (frameAspect > destAspect)
            {
                float w = _height * destAspect;
                return new RectangleF((_width - w) / 2f, 0f, w, _height);
            }
            float h = _width / destAspect;
            return new RectangleF(0f, (_height - h) / 2f, _width, h);
        }

        private static void DrawFrame(Graphics g, Bitmap frame, RectangleF dest, RectangleF src, float opacity)
        {
            PointF[] points = new PointF[]
            {
                new PointF(dest.Left, dest.Top),
                new PointF(dest.Right, dest.Top),
                new PointF(dest.Left, dest.Bottom)
            };
            if (opacity >= 0.999f)
            {
                g.DrawImage(frame, points, src, GraphicsUnit.Pixel);
                return;
            }
            ColorMatrix matrix = new ColorMatrix();
            matrix.Matrix33 = opacity;
            using (ImageAttributes attrs = new ImageAttributes())
            {
                attrs.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                g.DrawImage(frame, points, src, GraphicsUnit.Pixel, attrs);
            }
        }

        /// <summary>Draws the current loop frame, cross-fading into the next frame like 60 fps playback.</summary>
        public void Draw(Graphics g, RectangleF dest, double now)
        {
            if (_disposed || _count <= 0 || dest.Width <= 0f || dest.Height <= 0f) return;
            if (Double.IsNaN(_origin)) _origin = now;
            double pos = (now - _origin) * _fps;
            if (pos < 0) pos = 0;
            double whole = Math.Floor(pos);
            int idx = (int)(whole % _count);
            if (idx < 0) idx = _count - 1;
            float frac = (float)(pos - whole);
            int next = (idx + 1) % _count;
            if (frac < 0.015f) frac = 0f;

            RectangleF src = CoverSource(dest.Width / dest.Height);
            lock (_sync)
            {
                if (_disposed) return;
                _activeA = idx;
                _activeB = next;
                Bitmap first = GetFrameLocked(idx);
                Bitmap second = frac > 0f ? GetFrameLocked(next) : null;
                if (first != null)
                {
                    DrawFrame(g, first, dest, src, 1f);
                    if (second != null && frac > 0f) DrawFrame(g, second, dest, src, frac);
                }
            }
            if (_worker == null) EnsureWorker();
            RequestWarm(next, (next + 1) % _count);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stop = true;
            try { _wake.Set(); } catch { }
            lock (_sync)
            {
                foreach (KeyValuePair<int, Bitmap> pair in _cache) pair.Value.Dispose();
                _cache.Clear();
                _order.Clear();
            }
            try { _wake.Dispose(); } catch { }
        }
    }
}
