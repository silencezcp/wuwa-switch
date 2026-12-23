using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Srv = WuWaSwitch.Region;

namespace WuWaSwitch
{
    /// <summary>
    /// The in-place game update reached from the primary "launch game" button. Unlike the
    /// predownload center this window only reports the current update: it first reuses a
    /// complete local launcherDownload cache, and otherwise downloads the official pack.
    /// Drawn as the same borderless rounded card as the predownload window, with a live
    /// percentage, smoothed speed, estimated remaining time, log panel and a close button
    /// that always works (the update keeps running in the background).
    /// </summary>
    internal sealed class GameUpdateForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        private const float DesignW = 1280f;
        private const float DesignH = 760f;
        private const long PreviewTotal = (long)(61.21d * 1073741824d);

        private struct SpeedSample
        {
            public DateTime Time;
            public long Bytes;
        }

        private readonly ManagerOptions _options;
        private readonly Srv _region;
        private readonly string _tier;
        private readonly Action<bool, string> _completed;
        private readonly float _scale;
        private readonly float _w;
        private readonly float _h;
        private readonly Font _fontState;
        private readonly Font _fontPercent;
        private readonly Font _fontMeta;
        private readonly Font _fontSmall;
        private readonly Font _fontButton;
        private readonly Font _fontLog;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;

        // Update state (worker writes through UI callbacks only).
        private volatile bool _working;
        private volatile bool _finished;
        private bool _previewMode;
        private bool _success;
        private bool _resultShown;
        private int _finishDelivered;
        private string _stage = "正在准备更新…";
        private string _sourceText;
        private string _footerText = "正在读取官方版本信息…";
        private string _resultMessage = "";

        private bool _hasProgress;
        private long _totalBytes;
        private long _doneBytes;
        private int _itemsDone;
        private int _itemsAll;
        private double _speedBytesPerSec;
        private double _targetFraction;
        private double _displayFraction;
        private DateTime _lastUiProgressUtc = DateTime.MinValue;

        // Speed sampling (guarded by _sync): a sliding window + monotonic total produces a
        // steady throughput and ETA instead of jumping per file chunk.
        private readonly object _sync = new object();
        private readonly Queue<SpeedSample> _speedSamples = new Queue<SpeedSample>();
        private DateTime _lastSpeedSampleUtc = DateTime.MinValue;
        private long _monotonicDone;
        private double _smoothedBytesPerSec;
        private DateTime _lastProgressPaintUtc = DateTime.MinValue;

        // Log lines and wrapped render cache.
        private readonly List<string> _logLines = new List<string>();
        private int _logVersion;
        private int _logBuiltVersion = -1;
        private readonly List<string> _wrappedLines = new List<string>();
        private float _wrappedWidth = -1f;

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
        private static readonly Color Panel = Color.FromArgb(12, 18, 33);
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

        public GameUpdateForm(ManagerOptions options, Srv region, string tier, Action<bool, string> completed)
        {
            _options = options;
            _region = region;
            _tier = tier;
            _completed = completed;
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero))
                _scale = Math.Max(1f, screen.DpiX / 96f);
            _w = S(DesignW);
            _h = S(DesignH);

            _fontState = MakeFont(24f, FontStyle.Bold, _scale);
            _fontPercent = MakeFont(40f, FontStyle.Bold, _scale);
            _fontMeta = MakeFont(15f, FontStyle.Regular, _scale);
            _fontSmall = MakeFont(13f, FontStyle.Regular, _scale);
            _fontButton = MakeFont(14f, FontStyle.Bold, _scale);
            _fontLog = MakeFont(13.5f, FontStyle.Regular, _scale);

            _sourceText = SourceLine("正在检测本地预下载缓存…");
            _logLines.Add("正在核对官方 index.json 与本地版本…");

            Text = "更新游戏资源 · 官方通道";
            FormBorderStyle = FormBorderStyle.None;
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
                _working = true;
                Thread worker = new Thread(RunUpdate);
                worker.IsBackground = true;
                worker.Name = "WuWaSwitch.GameUpdate";
                worker.Start();
            };
            FormClosed += delegate
            {
                // Closing the window never interrupts the update: if the worker already
                // finished while the window was going away, report through the callback.
                if (_finished && !_resultShown)
                    DeliverClosed(_success, _resultMessage);
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            using (GraphicsPath path = Draw.RoundRect(0f, 0f, _w, _h, S(20f)))
                Region = new System.Drawing.Region(path);
            if (!_previewMode)
            {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                int x = area.Left + (area.Width - Width) / 2;
                int y = area.Top + (area.Height - Height) / 2;
                if (Owner != null)
                {
                    x = Owner.Left + (Owner.Width - Width) / 2;
                    y = Owner.Top + (Owner.Height - Height) / 2;
                }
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
                _fontLog.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---- geometry ------------------------------------------------------------------

        private RectangleF CloseRect()
        {
            return new RectangleF(_w - S(60f), S(24f), S(34f), S(34f));
        }

        private RectangleF ButtonRect()
        {
            return new RectangleF(_w - S(56f) - S(130f), _h - S(76f), S(130f), S(44f));
        }

        private string SourceLine(string detail)
        {
            return "游戏更新 · " + Regions.DisplayName(_region) + " / " + _tier.ToUpperInvariant() + "  ·  " + detail;
        }

        // ---- interaction ---------------------------------------------------------------

        private void RequestClose()
        {
            Close();
        }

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

        // ---- preview -------------------------------------------------------------------

        /// <summary>Renders a mock update card straight to PNG for preview screenshots.</summary>
        public static void Preview(string path, int percent)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            using (GameUpdateForm form = new GameUpdateForm(ManagerOptions.Defaults(), Srv.Global, "uhd", null))
            {
                form._previewMode = true;
                form._working = true;
                form._hasProgress = true;
                form._stage = "正在从官方拉取资源包…";
                form._sourceText = form.SourceLine("官方 CDN 资源包 · 正式版 3.8.0");
                form._footerText = "可关闭窗口让更新在后台继续，完成后会提示";
                form._totalBytes = PreviewTotal;
                form._doneBytes = (long)(PreviewTotal * (percent / 100d));
                form._itemsAll = 57;
                form._itemsDone = (int)Math.Round(57 * (percent / 100d));
                form._targetFraction = percent / 100d;
                form._displayFraction = form._targetFraction;
                form._speedBytesPerSec = 13.8d * 1048576d;
                form._logLines.Clear();
                form._logLines.Add("正在核对官方 index.json 与本地版本…无法确定增量起点版本，将直接使用官方资源包更新。");
                form._logLines.Add("官方资源包 3.8.0：清单 104 项，待下载 57 项 / 61.21 GiB。");
                form._logVersion++;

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

        // ---- worker bridge -------------------------------------------------------------

        private void Ui(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch { }
        }

        private void SetStage(string text)
        {
            Ui(delegate { _stage = text; Invalidate(); });
        }

        private void SetSource(string detail)
        {
            string line = SourceLine(detail);
            Ui(delegate { _sourceText = line; Invalidate(); });
        }

        private void SetFooter(string text)
        {
            Ui(delegate { _footerText = text; Invalidate(); });
        }

        private void Log(string text)
        {
            Ui(delegate
            {
                string[] parts = (text ?? "").Replace("\r", "").Split('\n');
                foreach (string part in parts)
                {
                    _logLines.Add(part);
                    if (_logLines.Count > 400) _logLines.RemoveAt(0);
                }
                _logVersion++;
                Invalidate();
            });
        }

        private void SetProgress(long done, long total, int items, int all)
        {
            DateTime now = DateTime.UtcNow;
            double speed;
            long paintDone;
            lock (_sync)
            {
                // Parallel file hand-offs can make the byte counter dip for a moment;
                // keep the sample monotonic so speed and ETA stay steady.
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
                _hasProgress = total > 0;
                _totalBytes = total;
                if (paintDone > _doneBytes) _doneBytes = paintDone;
                _itemsDone = items;
                _itemsAll = all;
                if (fraction > _targetFraction) _targetFraction = fraction;
                _speedBytesPerSec = speed;
                _lastUiProgressUtc = DateTime.UtcNow;
                Invalidate();
            });
        }

        private void DeliverClosed(bool success, string message)
        {
            if (Interlocked.Exchange(ref _finishDelivered, 1) != 0) return;
            Action<bool, string> callback = _completed;
            if (callback == null) return;
            try { callback(success, message ?? ""); }
            catch { }
        }

        private void Finish(bool success, string message)
        {
            _success = success;
            _resultMessage = message ?? "";
            _finished = true;
            _working = false;
            if (IsDisposed || !IsHandleCreated)
            {
                DeliverClosed(success, _resultMessage);
                return;
            }
            try { BeginInvoke(new Action(delegate { ShowResult(success, _resultMessage); })); }
            catch { DeliverClosed(success, _resultMessage); }
        }

        private void ShowResult(bool success, string message)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                DeliverClosed(success, message);
                return;
            }
            _resultShown = true;
            _stage = success ? "更新完成" : "更新未完成";
            _footerText = FirstLine(message);
            if (success)
            {
                _hasProgress = true;
                _targetFraction = 1d;
            }
            Invalidate();
            if (!success && Visible)
                ModernMessageBox.Show(this, message, "更新未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private static string FirstLine(string text)
        {
            if (String.IsNullOrEmpty(text)) return "";
            int cut = text.IndexOfAny(new char[] { '\r', '\n' });
            return cut < 0 ? text : text.Substring(0, cut);
        }

        private void RunUpdate()
        {
            try
            {
                List<string> blocked = IncrementalApplier.BlockingProcesses();
                if (blocked.Count > 0)
                    throw new SwitchException("请先完全退出游戏、官方启动器与更新程序（" + String.Join("、", blocked.ToArray()) +
                        "），避免更新时写入冲突。");

                SetStage("正在核对官方版本…");
                SetFooter("正在比对官方 index.json 与本地版本…");

                string clientDir = ResourcePackPlanner.ResolveClientDir(_options, _region);
                string appId = ResourcePackPlanner.LocalAppId(clientDir);
                if (String.IsNullOrEmpty(appId)) appId = _region == Srv.China ? "10003" : "50004";
                OfficialChannel channel = OfficialChannelReader.Read(_options.LauncherDir(_region), appId);
                OfficialIndex index = ResourcePackPlanner.FetchIndex(channel);
                PackInfo livePack = index.Pack(_tier);
                string target = livePack == null ? "" : livePack.Version;
                string local = ResourcePackPlanner.LocalBundleVersion(clientDir, _tier);
                if (String.IsNullOrEmpty(target))
                    throw new SwitchException("官方 index.json 中没有当前档位的目标版本。");
                if (String.Equals(local, target, StringComparison.OrdinalIgnoreCase))
                {
                    Finish(true, "本地版本已是官方正式版 " + target + "，无需更新。");
                    return;
                }

                List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, _tier);
                string from = local;
                if (String.IsNullOrEmpty(from))
                {
                    PackInfo pre;
                    if (index.PredownloadPacks.TryGetValue(_tier, out pre))
                        from = ResourcePackPlanner.InferPatchSourceVersion(clientDir, _tier, pre);
                }
                if (String.IsNullOrEmpty(from))
                    Log("无法确定增量起点版本，将直接使用官方资源包更新。");
                string hpatchz = IncrementalApplyPlanner.FindHpatchz(_options.LauncherDir(_region));

                // Packs already applied (and cleaned) by an interrupted update only need the
                // remaining packs; applying and deleting one pack at a time keeps disk usage low.
                HashSet<string> appliedPacks = IncrementalApplyPlanner.AppliedPacks(clientDir, _tier, target);
                List<string> pendingPacks = packs.Where(delegate(string name) { return !appliedPacks.Contains(name); }).ToList();
                if (appliedPacks.Count > 0 && pendingPacks.Count == 0)
                {
                    try
                    {
                        IncrementalApplier.RegisterBundleVersion(clientDir, _tier, target);
                        IncrementalApplyPlanner.ClearAppliedPacks(clientDir, _tier);
                        Finish(true, "本地预下载更新已完成。\r\n版本 " + from + " → " + target + " 的 " +
                            _tier.ToUpperInvariant() + " 资源已在之前更新完毕，无需重复处理。");
                    }
                    catch (Exception ex)
                    {
                        Finish(false, "本地预下载更新未完成。\r\n登记版本失败：" + ex.Message);
                    }
                    return;
                }

                // Path A: a complete local predownload cache wins. It can be applied even
                // after the official index drops its predownload section at maintenance end.
                List<ApplyPackPlan> plans = new List<ApplyPackPlan>();
                if (!String.IsNullOrEmpty(from) && pendingPacks.Count > 0)
                {
                    foreach (string pack in pendingPacks)
                    {
                        PackInfo pre;
                        ApplyPackPlan plan = null;
                        if (index.HasPredownload && index.PredownloadPacks.TryGetValue(pack, out pre) &&
                            String.Equals(pre.Version, target, StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                plan = IncrementalApplyPlanner.BuildPack(index, _region, pack, clientDir,
                                    null, from, hpatchz, null);
                            }
                            catch (Exception ex) { Log(pack + " 在线增量计划不可用：" + ex.Message); }
                        }
                        if (plan == null)
                            plan = IncrementalApplyPlanner.BuildLocalPack(clientDir, pack, target, from, hpatchz);
                        if (plan == null || plan.Missing.Count > 0)
                        {
                            if (plan != null) Log(pack + " 本地预下载不完整（" + plan.Missing.Count + " 项），改用官方资源包。");
                            plans.Clear();
                            break;
                        }
                        plans.Add(plan);
                    }
                }

                if (plans.Count == pendingPacks.Count && plans.Count > 0)
                {
                    SetSource("本地预下载缓存 · " + from + " → " + target);
                    SetStage("正在应用本地预下载…");
                    SetFooter("不重新下载官方包，直接应用到游戏目录");
                    long totalWork = 0;
                    int totalSteps = 0;
                    foreach (ApplyPackPlan plan in plans)
                    {
                        long planBytes = plan.ApplyWorkBytes();
                        totalWork += planBytes > 0 ? planBytes : Math.Max(1, plan.ApplyStepCount());
                        totalSteps += plan.ApplyStepCount();
                    }
                    int migrated = 0, deleted = 0, fallback = 0, failed = 0;
                    CacheCleanupResult cleanup = new CacheCleanupResult();
                    bool stopped = false;
                    long baseWork = 0;
                    int baseSteps = 0;
                    foreach (ApplyPackPlan plan in plans)
                    {
                        long planBytes = plan.ApplyWorkBytes();
                        int planSteps = plan.ApplyStepCount();
                        long planWork = planBytes > 0 ? planBytes : Math.Max(1, planSteps);
                        long localBase = baseWork;
                        int localSteps = baseSteps;
                        long capturedBytes = planBytes;
                        SetFooter("正在应用 " + plan.Name.ToUpperInvariant() + " 差分组与文件 · " + from + " → " + target);
                        SetProgress(localBase, totalWork, localSteps, totalSteps);
                        ApplyPackResult result = IncrementalApplier.Apply(plan, false, Log,
                            delegate(long done, long total, int items, int all)
                            {
                                long scaled = capturedBytes > 0
                                    ? Math.Min(planWork, Math.Max(0L, done))
                                    : Math.Min(planWork, Math.Max(0, items));
                                SetProgress(localBase + scaled, totalWork, localSteps + items, totalSteps);
                            }, false);
                        baseWork += planWork;
                        baseSteps += planSteps;
                        SetProgress(baseWork, totalWork, baseSteps, totalSteps);
                        migrated += result.Migrated;
                        deleted += result.Deleted;
                        fallback += result.FallbackFiles;
                        failed += result.Failed;
                        foreach (string error in result.Errors) Log("  失败：" + error);
                        if (result.Failed > 0) { stopped = true; break; }

                        // Apply one pack, delete one: free that pack's downloaded cache right
                        // away so the second pack's staging copy never stacks on top of it.
                        SetFooter("已应用 " + plan.Name.ToUpperInvariant() + "，正在删除其已下载缓存…");
                        CacheCleanupResult item = IncrementalApplier.CleanupDownloadedCache(plan, Log);
                        cleanup.DeletedFiles += item.DeletedFiles;
                        cleanup.FreedBytes += item.FreedBytes;
                        cleanup.FailedFiles += item.FailedFiles;
                        cleanup.Errors.AddRange(item.Errors);
                        foreach (string error in item.Errors.Take(4)) Log("  清理失败：" + error);
                        try { IncrementalApplyPlanner.RecordAppliedPack(clientDir, _tier, plan.Name, target); }
                        catch (Exception ex) { Log("  记录已应用分包失败：" + ex.Message); }
                    }
                    if (!stopped)
                    {
                        try
                        {
                            IncrementalApplier.RegisterBundleVersion(clientDir, _tier, target);
                            IncrementalApplyPlanner.ClearAppliedPacks(clientDir, _tier);
                        }
                        catch (Exception ex) { failed++; Log("  登记版本失败：" + ex.Message); }
                    }
                    string message = failed == 0 ? "本地预下载更新完成。" : "本地预下载更新部分未完成。";
                    message += "\r\n版本 " + from + " → " + target + "；迁移 " + migrated + " 个文件，删除 " + deleted +
                        " 个旧文件，回退下载 " + fallback + "，失败 " + failed + "。";
                    if (failed == 0)
                    {
                        message += "\r\n已逐个清理本次下载的缓存 " + cleanup.DeletedFiles + " 个文件，释放 " +
                            ResourcePackDownloader.FormatBytes(cleanup.FreedBytes) + "。";
                        if (cleanup.FailedFiles > 0)
                            message += "\r\n另有 " + cleanup.FailedFiles + " 个缓存文件未能删除（可能被占用），" +
                                "可关闭官方启动器后手动删除 launcherDownload 下的对应版本目录。";
                    }
                    else if (cleanup.DeletedFiles > 0 || cleanup.FreedBytes > 0)
                    {
                        message += "\r\n已成功应用的包缓存已清理 " + cleanup.DeletedFiles + " 个文件，释放 " +
                            ResourcePackDownloader.FormatBytes(cleanup.FreedBytes) + "；未完成包的缓存已保留，重试时只需应用剩余分包。";
                    }
                    Finish(failed == 0, message);
                    return;
                }

                // Path B: no usable local cache -> pull the official resource pack directly.
                SetSource("官方 CDN 资源包 · 正式版 " + target);
                SetStage("正在从官方拉取资源包…");
                SetFooter("本地预下载不完整，改为直接下载官方资源包");
                ResourcePlan installPlan = ResourcePackPlanner.BuildInstallPlan(index, _region, _tier, clientDir, true, true, null);
                Log("官方资源包 " + installPlan.Version + "：清单 " + installPlan.FileCount + " 项，待下载 " +
                    installPlan.Items.Count + " 项 / " + ResourcePackDownloader.FormatBytes(installPlan.TotalBytes) + "。");
                SetFooter("可关闭窗口让更新在后台继续，完成后会提示");
                ResourceDownloadResult downloadResult = ResourcePackDownloader.Execute(installPlan, false, null, SetProgress);
                if (downloadResult.Failed > 0)
                {
                    foreach (string error in downloadResult.Errors) Log("  失败：" + error);
                    Finish(false, "官方资源包拉取失败 " + downloadResult.Failed + " 项，游戏文件未改写完整。可再次点击「更新」续做。");
                    return;
                }
                IncrementalApplier.RegisterBundleVersion(clientDir, _tier, target);
                Finish(true, "已从官方资源包更新到 " + target + "：下载 " + downloadResult.Downloaded +
                    " 项 / " + ResourcePackDownloader.FormatBytes(downloadResult.Bytes) + "，版本已登记。");
            }
            catch (Exception ex)
            {
                Finish(false, ex.Message);
            }
        }

        // ---- drawing / animation -------------------------------------------------------

        private Color CurrentAccent()
        {
            if (_finished) return _success ? Palette.Success : Palette.Danger;
            return Accent;
        }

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
            float target = (float)Math.Max(0d, Math.Min(1d, _targetFraction));
            if (Math.Abs(_displayFraction - target) > 0.0004f)
            {
                _displayFraction += (target - _displayFraction) * Math.Min(1f, dt * 7f);
                dirty = true;
            }
            else _displayFraction = target;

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

        private void RebuildWrappedLines(Graphics g, float maxWidth)
        {
            _wrappedLines.Clear();
            int start = Math.Max(0, _logLines.Count - 60);
            using (StringFormat typo = new StringFormat(StringFormat.GenericTypographic))
            {
                for (int i = start; i < _logLines.Count; i++)
                {
                    string raw = _logLines[i] ?? "";
                    string[] parts = raw.Replace("\r", "").Split('\n');
                    foreach (string part in parts)
                    {
                        if (part.Length == 0) { _wrappedLines.Add(""); continue; }
                        int pos = 0;
                        while (pos < part.Length)
                        {
                            int len = 1;
                            while (pos + len < part.Length &&
                                g.MeasureString(part.Substring(pos, len + 1), _fontLog, 2000, typo).Width <= maxWidth)
                                len++;
                            _wrappedLines.Add(part.Substring(pos, len));
                            pos += len;
                        }
                    }
                }
            }
            _logBuiltVersion = _logVersion;
        }

        private void Render(Graphics g, double now)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Color accent = CurrentAccent();
            RectangleF frame = new RectangleF(0f, 0f, _w, _h);

            using (LinearGradientBrush bg = new LinearGradientBrush(frame, BgA, BgB, 102f))
                g.FillRectangle(bg, frame);
            Draw.FillGlow(g, _w * 0.72f, -_h * 0.14f, _w * 0.58f, accent, 44);
            Draw.FillGlow(g, _w * 0.06f, _h * 1.02f, _w * 0.42f, Accent2, 16);

            using (LinearGradientBrush top = new LinearGradientBrush(new RectangleF(0f, 0f, _w, S(3f)),
                Palette.Alpha(accent, 238), Palette.Alpha(Accent2, 46), 0f))
                g.FillRectangle(top, 0f, 0f, _w, S(3f));
            Draw.StrokeRounded(g, new RectangleF(0.6f, 0.6f, _w - 1.2f, _h - 1.2f), S(20f), Palette.Alpha(accent, 96), 1.1f);

            // Badge: spinning download glyph while working, green check when complete, red cross on failure.
            RectangleF badge = new RectangleF(S(56f), S(30f), S(48f), S(48f));
            float bx = badge.X + badge.Width / 2f, by = badge.Y + badge.Height / 2f;
            Draw.FillGlow(g, bx, by, S(42f), accent, 48);
            Draw.FillRounded(g, badge, S(24f), Palette.Alpha(accent, 30));
            Draw.StrokeRounded(g, badge, S(24f), Palette.Alpha(accent, 150), 1.15f);
            if (_working)
            {
                using (Pen spin = new Pen(Palette.Alpha(accent, 165), S(1.8f)))
                {
                    spin.StartCap = LineCap.Round; spin.EndCap = LineCap.Round;
                    RectangleF arcRect = RectangleF.Inflate(badge, S(4f), S(4f));
                    float start = (float)((now * 170.0) % 360.0);
                    g.DrawArc(spin, arcRect, start, 92f);
                }
                DrawDownloadGlyph(g, bx, by, S(1.25f), Palette.Mix(accent, Color.White, 0.35f));
            }
            else if (_success)
            {
                using (Pen check = new Pen(Palette.Success, S(3.0f)))
                {
                    check.StartCap = LineCap.Round; check.EndCap = LineCap.Round; check.LineJoin = LineJoin.Round;
                    g.DrawLines(check, new PointF[]
                    {
                        new PointF(bx - S(10f), by + S(1f)),
                        new PointF(bx - S(3f), by + S(8f)),
                        new PointF(bx + S(10.5f), by - S(7f))
                    });
                }
            }
            else
            {
                using (Pen cross = new Pen(Palette.Danger, S(2.8f)))
                {
                    cross.StartCap = LineCap.Round; cross.EndCap = LineCap.Round;
                    g.DrawLine(cross, bx - S(7.5f), by - S(7.5f), bx + S(7.5f), by + S(7.5f));
                    g.DrawLine(cross, bx + S(7.5f), by - S(7.5f), bx - S(7.5f), by + S(7.5f));
                }
            }

            // Stage title + big percentage.
            Color stageColor = _working ? TextColor : (_success ? Palette.Success : Palette.Danger);
            using (SolidBrush stateBrush = new SolidBrush(stageColor))
                g.DrawString(_stage, _fontState, stateBrush, S(120f), S(28f), StringFormat.GenericTypographic);
            string percentText = _hasProgress
                ? (_displayFraction * 100d).ToString("0.00", CultureInfo.InvariantCulture) + "%"
                : "--";
            using (SolidBrush percentBrush = new SolidBrush(accent))
            using (StringFormat far = new StringFormat(StringFormat.GenericTypographic))
            {
                far.Alignment = StringAlignment.Far;
                far.LineAlignment = StringAlignment.Center;
                g.DrawString(percentText, _fontPercent, percentBrush, new RectangleF(0f, S(20f), _w - S(68f), S(62f)), far);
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

            // Context + source line.
            using (SolidBrush srcBrush = new SolidBrush(Muted))
            using (StringFormat srcFmt = new StringFormat(StringFormat.GenericTypographic))
            {
                srcFmt.Trimming = StringTrimming.EllipsisCharacter;
                srcFmt.FormatFlags |= StringFormatFlags.NoWrap;
                g.DrawString(_sourceText ?? "", _fontSmall, srcBrush,
                    new RectangleF(S(120f), S(68f), _w - S(176f), S(24f)), srcFmt);
            }

            // Rounded progress track with gradient fill + moving sheen (or an indeterminate sweep).
            RectangleF track = new RectangleF(S(56f), S(120f), _w - S(112f), S(12f));
            Draw.FillRounded(g, track, S(6f), Track);
            float fraction = _hasProgress ? (float)Math.Max(0d, Math.Min(1d, _displayFraction)) : 0f;
            using (GraphicsPath clip = Draw.RoundRect(track, S(6f)))
            {
                GraphicsState saved = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
                if (_hasProgress && fraction > 0f)
                {
                    float fillW = track.Width * fraction;
                    if (fillW > 0.5f)
                    {
                        using (LinearGradientBrush fill = new LinearGradientBrush(
                            new RectangleF(track.X, track.Y, Math.Max(fillW, S(8f)), track.Height), accent, Accent2, 0f))
                            g.FillRectangle(fill, track.X, track.Y, fillW, track.Height);
                        using (LinearGradientBrush gloss = new LinearGradientBrush(track, Color.FromArgb(80, 255, 255, 255),
                            Color.FromArgb(0, 255, 255, 255), 90f))
                            g.FillRectangle(gloss, track.X, track.Y + track.Height * 0.45f, fillW, track.Height * 0.55f);
                    }
                    if (_working)
                    {
                        float sheenW = S(180f);
                        float travel = track.Width + sheenW;
                        float sx = track.X + (float)((now * 0.42) % 1.0) * travel - sheenW;
                        RectangleF band = new RectangleF(sx, track.Y, Math.Min(sheenW, fillW), track.Height);
                        if (band.Width > 0.5f)
                        {
                            using (LinearGradientBrush sheen = new LinearGradientBrush(
                                new RectangleF(band.X, band.Y, sheenW, band.Height),
                                Color.FromArgb(0, 255, 255, 255), Color.FromArgb(85, 255, 255, 255), 0f))
                            {
                                sheen.SetSigmaBellShape(0.5f);
                                g.FillRectangle(sheen, band.X, track.Y, band.Width, track.Height);
                            }
                        }
                    }
                }
                else if (_working)
                {
                    // No byte total yet (manifest / local apply): sweep a soft band across the track.
                    float bandW = track.Width * 0.32f;
                    float travel = track.Width + bandW;
                    float sx = track.X + (float)((now * 0.55) % 1.0) * travel - bandW;
                    Draw.FillRounded(g, new RectangleF(sx, track.Y, bandW, track.Height), S(6f), Palette.Alpha(accent, 150));
                }
                g.Restore(saved);
            }
            Draw.StrokeRounded(g, track, S(6f), Color.FromArgb(28, 36, 56), 1f);

            // ETA row + smoothed speed / transferred bytes.
            float rowY = S(164f);
            using (Pen cp = new Pen(Muted, S(1.7f)))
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
                    etaText = _success ? "预计剩余 00:00:00" : "更新未完成";
                else if (_hasProgress && _totalBytes > 0)
                    etaText = ResourcePackDownloader.FormatEta(Math.Max(0L, _totalBytes - _doneBytes), _speedBytesPerSec);
                else
                    etaText = "预计剩余 --:--:--";
                g.DrawString(etaText, _fontMeta, valueBrush, S(92f), rowY - S(3f), typo);

                float speedY = S(206f);
                DrawDownloadGlyphSmall(g, S(65f), speedY + S(10f), S(1.4f), accent);
                string speedText = _speedBytesPerSec > 0
                    ? ResourcePackDownloader.FormatSpeed(_speedBytesPerSec)
                    : "--";
                float sx = S(92f);
                g.DrawString(speedText, _fontMeta, valueBrush, sx, speedY, typo);
                float speedW = g.MeasureString(speedText, _fontMeta, 1000, typo).Width;
                string detail;
                if (_totalBytes > 0)
                {
                    detail = "(" + ResourcePackDownloader.FormatBytes(_doneBytes) + " / " +
                        ResourcePackDownloader.FormatBytes(_totalBytes) + ")";
                    if (_itemsAll > 0) detail += "  ·  " + _itemsDone + " / " + _itemsAll + " 项";
                }
                else if (_finished && _success) detail = "(本地预下载缓存已应用到游戏目录)";
                else detail = "";
                if (detail.Length > 0)
                    g.DrawString(detail, _fontMeta, metaBrush, sx + speedW + S(8f), speedY, typo);
            }

            // Log panel.
            float panelY = S(250f);
            float panelH = _h - panelY - S(104f);
            RectangleF panel = new RectangleF(S(56f), panelY, _w - S(112f), panelH);
            Draw.FillRounded(g, panel, S(16f), Panel);
            Draw.StrokeRounded(g, panel, S(16f), Palette.Alpha(Palette.Faint, 72), 1f);
            float pad = S(18f);
            float lineH = S(24f);
            float logW = panel.Width - pad * 2f;
            if (_logBuiltVersion != _logVersion || Math.Abs(_wrappedWidth - logW) > 0.5f)
            {
                RebuildWrappedLines(g, logW);
                _wrappedWidth = logW;
            }
            using (GraphicsPath logClip = Draw.RoundRect(panel, S(16f)))
            {
                GraphicsState saved = g.Save();
                g.SetClip(logClip, CombineMode.Intersect);
                using (StringFormat lineFmt = new StringFormat(StringFormat.GenericTypographic))
                {
                    lineFmt.Trimming = StringTrimming.EllipsisCharacter;
                    lineFmt.FormatFlags |= StringFormatFlags.NoWrap;
                    if (_wrappedLines.Count == 0)
                    {
                        using (SolidBrush empty = new SolidBrush(Palette.Faint))
                            g.DrawString("正在准备更新…", _fontLog, empty, panel.X + pad, panel.Y + pad,
                                StringFormat.GenericTypographic);
                    }
                    else
                    {
                        int maxLines = Math.Max(1, (int)Math.Floor((panel.Height - pad * 2f) / lineH));
                        int first = Math.Max(0, _wrappedLines.Count - maxLines);
                        using (SolidBrush logBrush = new SolidBrush(Palette.Mix(Muted, TextColor, 0.55f)))
                        {
                            for (int i = first; i < _wrappedLines.Count; i++)
                            {
                                float ty = panel.Y + pad + (i - first) * lineH;
                                g.DrawString(_wrappedLines[i], _fontLog, logBrush,
                                    new RectangleF(panel.X + pad, ty, logW, lineH), lineFmt);
                            }
                        }
                    }
                }
                g.Restore(saved);
            }

            // Footer status + divider.
            float dividerY = _h - S(86f);
            using (Pen line = new Pen(Palette.Alpha(Palette.Faint, 110), 1f))
                g.DrawLine(line, S(56f), dividerY, _w - S(56f), dividerY);
            using (SolidBrush footBrush = new SolidBrush(Palette.Mix(Muted, TextColor, 0.12f)))
            using (StringFormat footFmt = new StringFormat(StringFormat.GenericTypographic))
            {
                footFmt.Trimming = StringTrimming.EllipsisCharacter;
                footFmt.FormatFlags |= StringFormatFlags.NoWrap;
                RectangleF footRect = new RectangleF(S(56f), _h - S(72f), _w - S(56f + 240f), S(28f));
                g.DrawString(_footerText ?? "", _fontSmall, footBrush, footRect, footFmt);
            }

            // Modern pill close/done button.
            RectangleF button = ButtonRect();
            float pressOffset = _buttonPress * S(1.2f);
            RectangleF drawButton = new RectangleF(button.X, button.Y + pressOffset, button.Width, button.Height);
            Color btnAccent = _success && _finished ? Palette.Success : accent;
            using (GraphicsPath bp = Draw.RoundRect(drawButton, S(22f)))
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
