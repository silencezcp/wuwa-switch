using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Srv = WuWaSwitch.Region;

namespace WuWaSwitch
{
    /// <summary>
    /// Minimal predownload window drawn as a modern borderless card: state, percent,
    /// rounded progress bar with a moving sheen, elapsed time and throughput.
    /// Region, tier, logs and extra actions stay removed; the main form selection is used.
    /// </summary>
    internal sealed class PredownloadForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        private const float DesignW = 1280f;
        private const float DesignH = 760f;
        private const long PreviewTotal = 36400000000L;

        private readonly ManagerOptions _options;
        private readonly Srv _region;
        private readonly string _tier;
        private readonly float _scale;
        private readonly float _w;
        private readonly float _h;
        private readonly Font _fontState;
        private readonly Font _fontPercent;
        private readonly Font _fontMeta;
        private readonly Font _fontSmall;
        private readonly Font _fontButton;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;

        // Download state (worker writes through UI callbacks only).
        private volatile bool _working;
        private bool _previewMode;
        private bool _suppressCloseConfirm;
        private bool _finished;
        private bool _success;
        private bool _stateSuccess;
        private string _stateText = "准备中";
        private string _footerText = "正在读取官方清单…";
        private DateTime _startedUtc = DateTime.MinValue;
        private DateTime _finishedAtUtc = DateTime.MinValue;
        private TimeSpan _previewElapsed;
        private long _totalBytes;
        private long _displayDoneBytes;
        private double _targetFraction;
        private double _displayFraction;
        private double _speedBytesPerSec;
        private long _previewDoneBytes;
        private bool _preview;

        // Speed sampling (guarded by _sync): a sliding window + monotonic total produces a
        // steady throughput like the official launcher instead of jumping per file chunk.
        private struct SpeedSample
        {
            public DateTime Time;
            public long Bytes;
        }
        private readonly object _sync = new object();
        private readonly Queue<SpeedSample> _speedSamples = new Queue<SpeedSample>();
        private DateTime _lastSpeedSampleUtc = DateTime.MinValue;
        private long _monotonicDone;
        private double _smoothedBytesPerSec;
        private DateTime _lastProgressPaintUtc = DateTime.MinValue;
        private DateTime _lastUiProgressUtc = DateTime.MinValue;

        // Interaction / animation.
        private float _appear;
        private float _closeHover;
        private float _buttonHover;
        private float _buttonPress;
        private bool _hoverClose;
        private bool _hoverButton;
        private bool _pressClose;
        private bool _pressButton;

        private static readonly Color BgA = Color.FromArgb(21, 29, 50);
        private static readonly Color BgB = Color.FromArgb(7, 11, 23);
        private static readonly Color Track = Color.FromArgb(34, 44, 66);
        private static readonly Color Accent = Color.FromArgb(86, 214, 240);
        private static readonly Color Accent2 = Color.FromArgb(116, 150, 255);
        private static readonly Color TextColor = Color.FromArgb(238, 243, 253);
        private static readonly Color Muted = Color.FromArgb(140, 155, 180);

        private static Font MakeFont(float pixels, FontStyle style, float scale)
        {
            try { return new Font("Microsoft YaHei UI", pixels * scale, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, pixels * scale, style, GraphicsUnit.Pixel); }
        }

        private float S(float v) { return v * _scale; }

        public PredownloadForm(ManagerOptions options, Srv region, string tier)
        {
            _options = options;
            _region = region;
            _tier = tier;
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero))
                _scale = Math.Max(1f, screen.DpiX / 96f);
            _w = S(DesignW);
            _h = S(DesignH);

            _fontState = MakeFont(26f, FontStyle.Bold, _scale);
            _fontPercent = MakeFont(42f, FontStyle.Bold, _scale);
            _fontMeta = MakeFont(15f, FontStyle.Regular, _scale);
            _fontSmall = MakeFont(13.5f, FontStyle.Regular, _scale);
            _fontButton = MakeFont(14.5f, FontStyle.Bold, _scale);

            Text = "预下载";
            FormBorderStyle = FormBorderStyle.None;
            // CenterParent is ignored by WinForms for modeless owned windows (they fall back
            // to the top-left of the screen), so OnLoad places the card over the owner explicitly.
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size((int)Math.Round(_w), (int)Math.Round(_h));
            AutoScaleMode = AutoScaleMode.None;
            BackColor = BgB;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            KeyPreview = true;
            DoubleBuffered = true;
            Opacity = 0.05;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 33;
            _timer.Tick += OnTick;
            _lastFrame = _clock.Elapsed.TotalSeconds;

            Shown += delegate
            {
                _lastFrame = _clock.Elapsed.TotalSeconds;
                _timer.Start();
                Start();
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (_working && !_previewMode && !_suppressCloseConfirm)
                {
                    DialogResult r = ModernMessageBox.Show(this,
                        "预下载仍在后台进行，关闭窗口不会中断下载，但不再显示进度。",
                        "任务进行中", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    if (r != DialogResult.OK) e.Cancel = true;
                }
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            using (GraphicsPath path = Draw.RoundRect(0f, 0f, _w, _h, S(20f)))
                Region = new System.Drawing.Region(path);
            if (!_previewMode && Owner != null)
            {
                Rectangle area = Screen.FromControl(Owner).WorkingArea;
                int x = Owner.Left + (Owner.Width - Width) / 2;
                int y = Owner.Top + (Owner.Height - Height) / 2;
                x = Math.Max(area.Left, Math.Min(x, area.Right - Width));
                y = Math.Max(area.Top, Math.Min(y, area.Bottom - Height));
                Location = new Point(x, y);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _timer.Stop(); _timer.Dispose(); } catch { }
                _fontState.Dispose();
                _fontPercent.Dispose();
                _fontMeta.Dispose();
                _fontSmall.Dispose();
                _fontButton.Dispose();
            }
            base.Dispose(disposing);
        }

        private RectangleF CloseRect()
        {
            return new RectangleF(_w - S(60f), S(24f), S(34f), S(34f));
        }

        private RectangleF ButtonRect()
        {
            return new RectangleF(_w - S(56f) - S(140f), _h - S(80f), S(140f), S(46f));
        }

        private void RequestClose()
        {
            Close();
        }

        /// <summary>Closes without the "still downloading" confirmation (used when the main window exits).</summary>
        public void CloseWithoutPrompt()
        {
            _suppressCloseConfirm = true;
            Close();
        }

        // ---- interaction -------------------------------------------------------------

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool overClose = CloseRect().Contains(e.Location);
            bool overButton = ButtonRect().Contains(e.Location);
            if (overClose != _hoverClose || overButton != _hoverButton)
            {
                _hoverClose = overClose;
                _hoverButton = overButton;
                Cursor = (overClose || overButton) ? Cursors.Hand : Cursors.Default;
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverClose = false;
            _hoverButton = false;
            _pressClose = false;
            _pressButton = false;
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (CloseRect().Contains(e.Location)) { _pressClose = true; return; }
            if (ButtonRect().Contains(e.Location)) { _pressButton = true; return; }
            // Drag the borderless card by its background.
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            bool close = _pressClose && CloseRect().Contains(e.Location);
            bool button = _pressButton && ButtonRect().Contains(e.Location);
            _pressClose = false;
            _pressButton = false;
            if (close || button) RequestClose();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { RequestClose(); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter && _finished) { RequestClose(); e.Handled = true; }
        }

        // ---- preview -----------------------------------------------------------------

        /// <summary>Renders a mock download card straight to PNG for preview screenshots.</summary>
        public static void Preview(string path, int percent)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            using (PredownloadForm form = new PredownloadForm(ManagerOptions.Defaults(), Srv.Global, "uhd"))
            {
                form._previewMode = true;
                form._preview = true;
                form._working = percent < 100;
                form._finished = percent >= 100;
                form._success = percent >= 100;
                form._stateSuccess = percent >= 100;
                form._stateText = percent >= 100 ? "下载完成" : "下载中";
                form._footerText = percent >= 100
                    ? "预下载已备齐，版本更新时直接使用本地缓存"
                    : "缓存写入游戏本体 launcherDownload";
                form._totalBytes = PreviewTotal;
                form._previewDoneBytes = (long)(PreviewTotal * percent / 100d);
                form._displayDoneBytes = form._previewDoneBytes;
                form._targetFraction = percent / 100d;
                form._displayFraction = form._targetFraction;
                form._speedBytesPerSec = 45.4 * 1024 * 1024;
                form._previewElapsed = new TimeSpan(0, 8, 52);

                int width = (int)Math.Round(form._w), height = (int)Math.Round(form._h);
                using (Bitmap bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        g.Clear(Color.Transparent);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                        using (GraphicsPath clip = Draw.RoundRect(0f, 0f, width, height, form.S(20f)))
                            g.SetClip(clip);
                        form.Render(g, 2.4);
                    }
                    bitmap.Save(path, ImageFormat.Png);
                }
            }
        }

        // ---- download worker ---------------------------------------------------------

        private void Start()
        {
            if (_previewMode) return;
            if (_working) return;
            _working = true;
            _startedUtc = DateTime.UtcNow;
            Thread worker = new Thread(RunPredownload);
            worker.IsBackground = true;
            worker.Name = "WuWaSwitch.Predownload";
            worker.Start();
        }

        private void Ui(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch { }
        }

        private void SetState(string text)
        {
            Ui(delegate { _stateText = text; Invalidate(); });
        }

        private void SetFooter(string text)
        {
            Ui(delegate { _footerText = text; Invalidate(); });
        }

        private void SetProgress(long done, long total)
        {
            DateTime now = DateTime.UtcNow;
            double speed;
            long paintDone;
            lock (_sync)
            {
                // Progress must be monotonic: parallel file hand-offs used to make the byte
                // counter dip for a moment, which collapsed the sampled speed.
                if (done < _monotonicDone) done = _monotonicDone;
                else _monotonicDone = done;
                bool due = _lastSpeedSampleUtc == DateTime.MinValue ||
                    (now - _lastSpeedSampleUtc).TotalMilliseconds >= 150 ||
                    (total > 0 && done >= total);
                if (due)
                {
                    _speedSamples.Enqueue(new SpeedSample { Time = now, Bytes = done });
                    _lastSpeedSampleUtc = now;
                    while (_speedSamples.Count > 2 && (now - _speedSamples.Peek().Time).TotalSeconds > 1.8)
                        _speedSamples.Dequeue();
                    if (_speedSamples.Count >= 2)
                    {
                        SpeedSample first = _speedSamples.Peek();
                        double span = (now - first.Time).TotalSeconds;
                        if (span >= 0.45)
                        {
                            double instant = (done - first.Bytes) / span;
                            if (instant < 0) instant = 0;
                            // Sliding ~1.8 s window plus light smoothing gives the steady
                            // reading of the official launcher instead of per-chunk spikes.
                            _smoothedBytesPerSec = _smoothedBytesPerSec <= 0
                                ? instant
                                : _smoothedBytesPerSec * 0.7 + instant * 0.3;
                        }
                    }
                }
                speed = _smoothedBytesPerSec;
                paintDone = done;
                if ((now - _lastProgressPaintUtc).TotalMilliseconds < 100) return;
                _lastProgressPaintUtc = now;
            }
            double fraction = total > 0 ? Math.Min(1d, (double)done / total) : 0d;
            Ui(delegate
            {
                if (done > _previewDoneBytes) _previewDoneBytes = done;
                if (fraction > _targetFraction) _targetFraction = fraction;
                if (paintDone > _displayDoneBytes) _displayDoneBytes = paintDone;
                _speedBytesPerSec = speed;
                _totalBytes = total;
                _lastUiProgressUtc = DateTime.UtcNow;
                Invalidate();
            });
        }

        private static void WriteMarker(ResourcePlan plan, bool complete)
        {
            string marker = Path.Combine(plan.RootDir, "wuwa-switch-complete.json");
            try
            {
                if (complete)
                {
                    Directory.CreateDirectory(plan.RootDir);
                    File.WriteAllText(marker,
                        "{\"schema\":\"wuwa-switch-predownload-complete\",\"version\":\"" + plan.Version + "\",\"pack\":\"" +
                        plan.Tier + "\",\"finishedAt\":\"" + DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz") + "\"}");
                }
                else if (File.Exists(marker)) File.Delete(marker);
            }
            catch { }
        }

        private void Finish(bool success, string message)
        {
            Ui(delegate
            {
                if (IsDisposed) return;
                _working = false;
                _finished = true;
                _success = success;
                _stateSuccess = success;
                _stateText = success ? "下载完成" : "下载未完成";
                _footerText = success ? "预下载已备齐，版本更新时直接使用本地缓存"
                    : "下载未完成，可重新打开预下载窗口续传";
                _finishedAtUtc = DateTime.UtcNow;
                if (success)
                {
                    _targetFraction = 1d;
                    _displayFraction = 1d;
                }
                Invalidate();
                if (!success && !String.IsNullOrEmpty(message) && Visible)
                    ModernMessageBox.Show(this, message, "预下载未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            });
        }

        private void RunPredownload()
        {
            try
            {
                SetState("准备中");
                SetFooter("正在读取官方清单并校验本地缓存…");
                string clientDir = ResourcePackPlanner.ResolveClientDir(_options, _region);
                string appId = ResourcePackPlanner.LocalAppId(clientDir);
                if (String.IsNullOrEmpty(appId)) appId = _region == Srv.China ? "10003" : "50004";
                OfficialChannel channel = OfficialChannelReader.Read(_options.LauncherDir(_region), appId);
                OfficialIndex index = ResourcePackPlanner.FetchIndex(channel);
                if (!index.HasPredownload)
                    throw new SwitchException("官方当前没有开放预下载，正式版本已是最新。");

                List<string> packNames = IncrementalApplyPlanner.BundlePacks(clientDir, _tier);
                List<ResourcePlan> plans = new List<ResourcePlan>();
                long totalBytes = 0;
                int totalItems = 0;
                foreach (string pack in packNames)
                {
                    string packCopy = pack;
                    ResourcePlan plan = ResourcePackPlanner.BuildPredownloadPack(index, _region, pack, clientDir, null, null, null,
                        false, delegate(string stage) { SetFooter("[" + packCopy + "] " + stage); });
                    plans.Add(plan);
                    totalBytes += plan.TotalBytes;
                    totalItems += plan.Items.Count;
                }

                string targetVersion = plans.Count > 0 ? plans[0].Version : "";
                if (totalItems == 0)
                {
                    foreach (ResourcePlan plan in plans) WriteMarker(plan, true);
                    IncrementalApplyPlanner.MarkPredownloadComplete(clientDir, _tier, targetVersion);
                    Ui(delegate
                    {
                        _totalBytes = 0;
                        _displayDoneBytes = 0;
                        _targetFraction = 1d;
                        _displayFraction = 1d;
                        _speedBytesPerSec = 0;
                        _stateText = "下载完成";
                        _stateSuccess = true;
                        _success = true;
                    });
                    Finish(true, "");
                    return;
                }

                lock (_sync)
                {
                    _speedSamples.Clear();
                    _lastSpeedSampleUtc = DateTime.MinValue;
                    _monotonicDone = 0;
                    _smoothedBytesPerSec = 0;
                    _speedBytesPerSec = 0;
                    _lastProgressPaintUtc = DateTime.MinValue;
                    _lastUiProgressUtc = DateTime.MinValue;
                }
                SetState("下载中");
                SetFooter("正在下载 " + totalItems + " 项 / " + ResourcePackDownloader.FormatBytes(totalBytes));
                _startedUtc = DateTime.UtcNow;

                int downloaded = 0, skipped = 0, failed = 0;
                long baseDone = 0;
                int baseItems = 0;
                foreach (ResourcePlan plan in plans)
                {
                    if (plan.Items.Count > 0)
                    {
                        string planPath = Path.Combine(plan.RootDir, "wuwa-switch-plan.json");
                        ResourcePackDownloader.WritePlanFile(plan, planPath);
                        long planBase = baseDone;
                        int itemBase = baseItems;
                        int planItems = plan.Items.Count;
                        ResourceDownloadResult result = ResourcePackDownloader.Execute(plan, false, null,
                            delegate(long done, long total, int items, int all)
                            {
                                SetProgress(planBase + done, totalBytes);
                            });
                        downloaded += result.Downloaded;
                        skipped += result.Skipped;
                        failed += result.Failed;
                        baseDone += plan.TotalBytes;
                        baseItems += planItems;
                        WriteMarker(plan, result.Failed == 0);
                    }
                    else
                    {
                        skipped += plan.FileCount;
                        WriteMarker(plan, true);
                    }
                }
                SetProgress(totalBytes, totalBytes);
                if (failed == 0) IncrementalApplyPlanner.MarkPredownloadComplete(clientDir, _tier, targetVersion);
                Finish(failed == 0,
                    "预下载存在失败项：下载 " + downloaded + " 项，跳过 " + skipped + "，失败 " + failed +
                    "，共 " + ResourcePackDownloader.FormatBytes(totalBytes) + "。可重新打开预下载窗口续传。");
            }
            catch (Exception ex)
            {
                Finish(false, "预下载未完成：" + ex.Message);
            }
        }

        // ---- drawing / animation -----------------------------------------------------

        private void OnTick(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.1, Math.Max(0.001, now - _lastFrame));
            _lastFrame = now;
            float ease = Math.Min(1f, dt * 14f);
            bool dirty = false;
            if (_appear < 0.999f)
            {
                _appear += (1f - _appear) * Math.Min(1f, dt * 12f);
                if (_appear > 0.999f) _appear = 1f;
                Opacity = 0.12 + 0.88 * _appear;
                dirty = true;
            }
            if (Math.Abs(_displayFraction - _targetFraction) > 0.0004f)
            {
                _displayFraction += (_targetFraction - _displayFraction) * Math.Min(1f, dt * 7f);
                dirty = true;
            }
            else _displayFraction = _targetFraction;

            float closeTarget = _hoverClose ? 1f : 0f;
            if (Math.Abs(closeTarget - _closeHover) > 0.002f) { _closeHover += (closeTarget - _closeHover) * ease; dirty = true; }
            float buttonTarget = _hoverButton ? 1f : 0f;
            if (Math.Abs(buttonTarget - _buttonHover) > 0.002f) { _buttonHover += (buttonTarget - _buttonHover) * ease; dirty = true; }
            float pressTarget = _pressButton ? 1f : 0f;
            if (Math.Abs(pressTarget - _buttonPress) > 0.002f) { _buttonPress += (pressTarget - _buttonPress) * ease; dirty = true; }
            // A stalled CDN must not keep showing a stale speed / ETA.
            if (_working && _lastUiProgressUtc != DateTime.MinValue &&
                (DateTime.UtcNow - _lastUiProgressUtc).TotalSeconds > 2.4 && _speedBytesPerSec > 0)
            {
                _speedBytesPerSec = 0;
                lock (_sync)
                {
                    _smoothedBytesPerSec = 0;
                    _speedSamples.Clear();
                    _lastSpeedSampleUtc = DateTime.MinValue;
                }
                dirty = true;
            }
            if (_working) dirty = true;
            if (dirty) Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Fully custom painted to avoid a light flash on the borderless card.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Render(e.Graphics, _clock.Elapsed.TotalSeconds);
        }

        private TimeSpan ElapsedNow()
        {
            if (_preview) return _previewElapsed;
            if (_startedUtc == DateTime.MinValue) return TimeSpan.Zero;
            DateTime end = _finishedAtUtc != DateTime.MinValue ? _finishedAtUtc : DateTime.UtcNow;
            return end - _startedUtc;
        }

        private static string FormatElapsed(TimeSpan value)
        {
            if (value < TimeSpan.Zero) value = TimeSpan.Zero;
            return ((int)value.TotalHours).ToString("00", System.Globalization.CultureInfo.InvariantCulture) + ":" +
                value.Minutes.ToString("00", System.Globalization.CultureInfo.InvariantCulture) + ":" +
                value.Seconds.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        }

        private void Render(Graphics g, double now)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Color accent = _groundedAccent();
            RectangleF frame = new RectangleF(0f, 0f, _w, _h);

            using (LinearGradientBrush bg = new LinearGradientBrush(frame, BgA, BgB, 102f))
                g.FillRectangle(bg, frame);
            Draw.FillGlow(g, _w * 0.72f, -_h * 0.14f, _w * 0.58f, accent, 44);
            Draw.FillGlow(g, _w * 0.06f, _h * 1.02f, _w * 0.42f, Accent2, 16);

            using (LinearGradientBrush top = new LinearGradientBrush(new RectangleF(0f, 0f, _w, S(3f)),
                Palette.Alpha(accent, 238), Palette.Alpha(Accent2, 46), 0f))
                g.FillRectangle(top, 0f, 0f, _w, S(3f));
            Draw.StrokeRounded(g, new RectangleF(0.6f, 0.6f, _w - 1.2f, _h - 1.2f), S(20f), Palette.Alpha(accent, 96), 1.1f);

            // Badge: download glyph while working, green check when complete.
            RectangleF badge = new RectangleF(S(56f), S(62f), S(54f), S(54f));
            float bx = badge.X + badge.Width / 2f, by = badge.Y + badge.Height / 2f;
            Draw.FillGlow(g, bx, by, S(46f), accent, 48);
            Draw.FillRounded(g, badge, S(27f), Palette.Alpha(accent, 30));
            Draw.StrokeRounded(g, badge, S(27f), Palette.Alpha(accent, 150), 1.15f);
            if (_working)
            {
                using (Pen spin = new Pen(Palette.Alpha(accent, 165), S(1.8f)))
                {
                    spin.StartCap = LineCap.Round; spin.EndCap = LineCap.Round;
                    RectangleF arcRect = RectangleF.Inflate(badge, S(4.5f), S(4.5f));
                    float start = (float)((now * 170.0) % 360.0);
                    g.DrawArc(spin, arcRect, start, 92f);
                }
                DrawDownloadGlyph(g, bx, by, S(1.4f), Palette.Mix(accent, Color.White, 0.35f));
            }
            else if (_success)
            {
                using (Pen check = new Pen(Palette.Success, S(3.2f)))
                {
                    check.StartCap = LineCap.Round; check.EndCap = LineCap.Round; check.LineJoin = LineJoin.Round;
                    g.DrawLines(check, new PointF[]
                    {
                        new PointF(bx - S(11f), by + S(1.5f)),
                        new PointF(bx - S(3.5f), by + S(9f)),
                        new PointF(bx + S(12f), by - S(8f))
                    });
                }
            }
            else
            {
                using (Pen cross = new Pen(Palette.Danger, S(3.0f)))
                {
                    cross.StartCap = LineCap.Round; cross.EndCap = LineCap.Round;
                    g.DrawLine(cross, bx - S(8.5f), by - S(8.5f), bx + S(8.5f), by + S(8.5f));
                    g.DrawLine(cross, bx + S(8.5f), by - S(8.5f), bx - S(8.5f), by + S(8.5f));
                }
            }

            // State title + big percentage.
            using (SolidBrush stateBrush = new SolidBrush(_stateSuccess ? Palette.Success : TextColor))
                g.DrawString(_stateText, _fontState, stateBrush, S(128f), S(70f), StringFormat.GenericTypographic);
            string percentText = (_displayFraction * 100d).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "%";
            using (SolidBrush percentBrush = new SolidBrush(accent))
            using (StringFormat far = new StringFormat(StringFormat.GenericTypographic))
            {
                far.Alignment = StringAlignment.Far;
                far.LineAlignment = StringAlignment.Center;
                g.DrawString(percentText, _fontPercent, percentBrush, new RectangleF(0f, S(52f), _w - S(68f), S(64f)), far);
            }

            // Top-right close glyph.
            RectangleF close = CloseRect();
            if (_closeHover > 0.01f)
                Draw.FillRounded(g, close, S(14f), Palette.Alpha(Palette.Danger, (int)(34f + _closeHover * 70f)));
            Color cc = Palette.Mix(Muted, Palette.Danger, _closeHover * 0.85f);
            float cx = close.X + close.Width / 2f, cy = close.Y + close.Height / 2f;
            using (Pen pen = new Pen(cc, S(1.55f)))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - S(5.4f), cy - S(5.4f), cx + S(5.4f), cy + S(5.4f));
                g.DrawLine(pen, cx + S(5.4f), cy - S(5.4f), cx - S(5.4f), cy + S(5.4f));
            }

            // Rounded progress track with gradient fill + moving sheen while downloading.
            RectangleF track = new RectangleF(S(56f), S(268f), _w - S(112f), S(14f));
            Draw.FillRounded(g, track, S(7f), Track);
            float fraction = (float)Math.Max(0d, Math.Min(1d, _displayFraction));
            using (GraphicsPath clip = Draw.RoundRect(track, S(7f)))
            {
                GraphicsState saved = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
                float fillW = track.Width * fraction;
                if (fillW > 0.5f)
                {
                    using (LinearGradientBrush fill = new LinearGradientBrush(
                        new RectangleF(track.X, track.Y, Math.Max(fillW, S(8f)), track.Height), accent, Accent2, 0f))
                        g.FillRectangle(fill, track.X, track.Y, fillW, track.Height);
                    // Soft highlight along the top of the filled portion.
                    using (LinearGradientBrush gloss = new LinearGradientBrush(track, Color.FromArgb(80, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255), 90f))
                        g.FillRectangle(gloss, track.X, track.Y + track.Height * 0.45f, fillW, track.Height * 0.55f);
                }
                if (_working)
                {
                    float sheenW = S(190f);
                    float travel = track.Width + sheenW;
                    float sx = track.X + (float)((now * 0.42) % 1.0) * travel - sheenW;
                    if (fraction > 0f)
                    {
                        RectangleF band = new RectangleF(sx, track.Y, sheenW, track.Height);
                        using (LinearGradientBrush sheen = new LinearGradientBrush(band,
                            Color.FromArgb(0, 255, 255, 255), Color.FromArgb(85, 255, 255, 255), 0f))
                        {
                            sheen.SetSigmaBellShape(0.5f);
                            g.FillRectangle(sheen, band.X, track.Y, Math.Min(band.Width, fillW),
                                track.Height);
                        }
                    }
                }
                g.Restore(saved);
            }
            Draw.StrokeRounded(g, track, S(7f), Color.FromArgb(28, 36, 56), 1f);

            // ETA row: estimated time remaining from the smoothed throughput.
            float rowY = S(342f);
            Color iconColor = Muted;
            using (Pen cp = new Pen(iconColor, S(1.7f)))
            {
                RectangleF clock = new RectangleF(S(56f), rowY - S(1f), S(20f), S(20f));
                g.DrawEllipse(cp, clock);
                g.DrawLine(cp, clock.X + S(10f), clock.Y + S(4.6f), clock.X + S(10f), clock.Y + S(10f));
                g.DrawLine(cp, clock.X + S(10f), clock.Y + S(10f), clock.X + S(14.4f), clock.Y + S(12.4f));
            }
            using (SolidBrush metaBrush = new SolidBrush(Muted))
            using (SolidBrush valueBrush = new SolidBrush(Palette.TextSoft))
            using (StringFormat typo = new StringFormat(StringFormat.GenericTypographic))
            {
                string etaText;
                if (_finished)
                    etaText = _success ? "预计剩余 00:00:00" : "下载未完成";
                else etaText = _totalBytes > 0
                    ? ResourcePackDownloader.FormatEta(Math.Max(0L, _totalBytes - _displayDoneBytes), _speedBytesPerSec)
                    : "预计剩余 --:--:--";
                g.DrawString(etaText, _fontMeta, valueBrush, S(92f), rowY - S(3f), typo);
                // Speed + transferred bytes row.
                float speedY = S(402f);
                DrawDownloadGlyphSmall(g, S(65f), speedY + S(10f), S(1.4f), accent);
                string speedText = _speedBytesPerSec > 0
                    ? ResourcePackDownloader.FormatSpeed(_speedBytesPerSec)
                    : "--";
                float sx = S(92f);
                g.DrawString(speedText, _fontMeta, valueBrush, sx, speedY, typo);
                float speedW = g.MeasureString(speedText, _fontMeta, 1000, typo).Width;
                string sizeText;
                if (_totalBytes > 0)
                    sizeText = "(" + ResourcePackDownloader.FormatSize(_displayDoneBytes) + " / " +
                        ResourcePackDownloader.FormatSize(_totalBytes) + ")";
                else sizeText = _finished && _success ? "(缓存已完整)" : "(0 B)";
                g.DrawString(sizeText, _fontMeta, metaBrush, sx + speedW + S(6f), speedY, typo);
            }

            // Footer status + divider.
            float dividerY = _h - S(92f);
            using (Pen line = new Pen(Palette.Alpha(Palette.Faint, 110), 1f))
                g.DrawLine(line, S(56f), dividerY, _w - S(56f), dividerY);
            using (SolidBrush footBrush = new SolidBrush(Palette.Mix(Muted, TextColor, 0.12f)))
            using (StringFormat footFmt = new StringFormat(StringFormat.GenericTypographic))
            {
                footFmt.Trimming = StringTrimming.EllipsisCharacter;
                footFmt.FormatFlags |= StringFormatFlags.NoWrap;
                RectangleF footRect = new RectangleF(S(56f), _h - S(74f), _w - S(56f + 250f), S(28f));
                g.DrawString(_footerText ?? "", _fontSmall, footBrush, footRect, footFmt);
            }

            // Modern pill close/done button.
            RectangleF button = ButtonRect();
            float pressOffset = _buttonPress * S(1.2f);
            RectangleF drawButton = new RectangleF(button.X, button.Y + pressOffset, button.Width, button.Height);
            Color btnAccent = _success && _finished ? Palette.Success : accent;
            using (GraphicsPath bp = Draw.RoundRect(drawButton, S(23f)))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(drawButton,
                    Palette.Alpha(Palette.Mix(btnAccent, Color.White, 0.12f), (int)(44f + _buttonHover * 34f)),
                    Palette.Alpha(btnAccent, (int)(22f + _buttonHover * 26f)), 90f))
                    g.FillPath(fill, bp);
                using (Pen border = new Pen(Palette.Alpha(btnAccent, (int)(120f + _buttonHover * 90f)), S(1.1f)))
                    g.DrawPath(border, bp);
                string label = _finished ? (_success ? "完成" : "关闭") : "关闭";
                using (SolidBrush lb = new SolidBrush(Palette.Mix(btnAccent, Color.White, 0.55f + _buttonHover * 0.25f)))
                using (StringFormat center = new StringFormat(StringFormat.GenericTypographic))
                {
                    center.Alignment = StringAlignment.Center;
                    center.LineAlignment = StringAlignment.Center;
                    g.DrawString(label, _fontButton, lb, drawButton, center);
                }
            }
        }

        private Color _groundedAccent()
        {
            if (_success && _finished) return Palette.Success;
            if (_finished && !_success) return Palette.Danger;
            return Accent;
        }

        private static void DrawDownloadGlyph(Graphics g, float cx, float cy, float s, Color color)
        {
            using (Pen pen = new Pen(color, 2.2f * s))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                g.DrawLine(pen, cx, cy - 8f * s, cx, cy + 3f * s);
                g.DrawLines(pen, new PointF[]
                {
                    new PointF(cx - 4.6f * s, cy - 1.2f * s),
                    new PointF(cx, cy + 3.4f * s),
                    new PointF(cx + 4.6f * s, cy - 1.2f * s)
                });
                g.DrawLine(pen, cx - 6.5f * s, cy + 7.4f * s, cx + 6.5f * s, cy + 7.4f * s);
            }
        }

        private static void DrawDownloadGlyphSmall(Graphics g, float cx, float cy, float s, Color color)
        {
            using (Pen pen = new Pen(color, 1.5f * s))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                g.DrawLine(pen, cx, cy - 5f * s, cx, cy + 2.4f * s);
                g.DrawLines(pen, new PointF[]
                {
                    new PointF(cx - 2.9f * s, cy - 0.2f * s),
                    new PointF(cx, cy + 2.7f * s),
                    new PointF(cx + 2.9f * s, cy - 0.2f * s)
                });
                g.DrawLine(pen, cx - 4.2f * s, cy + 5.2f * s, cx + 4.2f * s, cy + 5.2f * s);
            }
        }
    }
}
