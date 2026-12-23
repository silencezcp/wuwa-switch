using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Srv = WuWaSwitch.Region;

namespace WuWaSwitch
{
    /// <summary>
    /// "Delete resource tier" manager: lists both servers' UHD / HD / SD tiers with the space
    /// each removal would reclaim and deletes one tier at a time after explicit confirmation.
    /// </summary>
    internal sealed class TierCleanupForm : Form
    {
        private const float BaseW = 1280f;
        private const float BaseH = 760f;
        private static readonly string[] TierNames = { "uhd", "hd", "sd" };
        private static readonly string[] TierUpper = { "UHD", "HD", "SD" };

        private static readonly Color Success = Color.FromArgb(102, 230, 174);
        private static readonly Color Danger = Color.FromArgb(245, 122, 122);
        private static readonly Font TitleFont = Make("Microsoft YaHei UI", 23f, FontStyle.Bold);
        private static readonly Font CardTitle = Make("Microsoft YaHei UI", 18f, FontStyle.Bold);
        private static readonly Font TierFont = Make("Microsoft YaHei UI", 13f, FontStyle.Bold);
        private static readonly Font RowTitle = Make("Microsoft YaHei UI", 14f, FontStyle.Bold);
        private static readonly Font SmallFont = Make("Microsoft YaHei UI", 12f, FontStyle.Regular);
        private static readonly Font TinyFont = Make("Microsoft YaHei UI", 10.8f, FontStyle.Regular);
        private static readonly Font ButtonFont = Make("Microsoft YaHei UI", 13.5f, FontStyle.Bold);

        private sealed class Slot
        {
            public Srv Region;
            public string Name = "";
            public string Key = "";
            public string Code = "";
            public Color A;
            public Color B;
            public TierRemovalPlan[] Plans = new TierRemovalPlan[3];
        }

        private readonly Manager _manager;
        private readonly Slot[] _slots = new Slot[2];
        private readonly List<string> _deletedKeys = new List<string>();
        private readonly bool _preview;
        private float _scale;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;
        private float _appear;
        private bool _busy;
        private string _busyKey = "";
        private string _statusMessage = "";
        private bool _statusError;
        private bool _statusSuccess;
        private string _hoverAction = "";
        private float _closeHover, _refreshHover, _bottomCloseHover;
        private readonly float[,] _deleteHover = new float[2, 3];

        private static Font Make(string family, float size, FontStyle style)
        {
            try { return new Font(family, size, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Pixel); }
        }

        public IList<string> RemovedKeys { get { return _deletedKeys.AsReadOnly(); } }

        public TierCleanupForm(Manager manager) : this(manager, false) { }

        private TierCleanupForm(Manager manager, bool preview)
        {
            _manager = manager;
            _preview = preview;
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero))
                _scale = Math.Max(1f, screen.DpiX / 96f);

            _slots[0] = new Slot
            {
                Region = Srv.China, Name = "国服", Key = "cn", Code = "CN",
                A = Palette.CnA, B = Palette.CnB
            };
            _slots[1] = new Slot
            {
                Region = Srv.Global, Name = "国际服", Key = "global", Code = "GLOBAL",
                A = Palette.GlA, B = Palette.GlB
            };

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size((int)Math.Round(BaseW * _scale), (int)Math.Round(BaseH * _scale));
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Palette.BgBottom;
            Text = "鸣潮 · 删除画质资源";
            KeyPreview = true;
            ShowInTaskbar = false;
            Opacity = 0.05;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 40;
            _timer.Tick += OnTick;
            _timer.Start();
            _lastFrame = _clock.Elapsed.TotalSeconds;

            if (!_preview)
            {
                Rescan();
                _statusMessage = "选择要删除的服务器与画质档位；删除前会再次确认并检查进程。";
            }
        }

        public static void Preview(string path)
        {
            using (TierCleanupForm form = new TierCleanupForm(null, true))
            {
                form._timer.Stop();
                form._previewFill();
                form._appear = 1f;
                form.RenderToFile(path);
            }
        }

        private void _previewFill()
        {
            TierRemovalPlan cnUhd = FakePlan(Srv.China, 0, 47.07, 38.4, 18.01, 5421, 2140, true, true);
            TierRemovalPlan cnHd = FakePlan(Srv.China, 1, 0, 0, 0, 0, 0, false, false);
            TierRemovalPlan cnSd = FakePlan(Srv.China, 2, 13.24, 5.92, 0.02, 1863, 38, true, true);
            TierRemovalPlan glUhd = FakePlan(Srv.Global, 0, 47.07, 38.4, 3.98, 5418, 620, true, true);
            TierRemovalPlan glHd = FakePlan(Srv.Global, 1, 0, 0, 0.04, 0, 8, false, true);
            TierRemovalPlan glSd = FakePlan(Srv.Global, 2, 13.24, 5.92, 4.16, 1860, 582, true, true);
            _slots[0].Plans[0] = cnUhd; _slots[0].Plans[1] = cnHd; _slots[0].Plans[2] = cnSd;
            _slots[1].Plans[0] = glUhd; _slots[1].Plans[1] = glHd; _slots[1].Plans[2] = glSd;
            _statusMessage = "选择要删除的服务器与画质档位；删除前会再次确认并检查进程。";
        }

        private static TierRemovalPlan FakePlan(Srv region, int tierIndex, double gameGiB, double optionalGiB, double cacheGiB,
            int gameFiles, int cacheFiles, bool installed, bool registered)
        {
            TierRemovalPlan plan = new TierRemovalPlan();
            plan.Region = region;
            plan.Tier = TierNames[tierIndex];
            plan.Scanned = true;
            plan.ClientDir = @"E:\…\Wuthering Waves Game";
            plan.GameBytes = (long)((gameGiB + optionalGiB) * 1024 * 1024 * 1024);
            plan.CacheBytes = (long)(cacheGiB * 1024 * 1024 * 1024);
            plan.GameFiles = gameFiles;
            plan.CacheFiles = cacheFiles;
            plan.HasGameContent = installed;
            plan.HasRegistration = registered;
            return plan;
        }

        private void RenderToFile(string path)
        {
            int w = (int)Math.Round(BaseW), h = (int)Math.Round(BaseH);
            using (Bitmap bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Palette.BgBottom);
                    Render(g);
                }
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        private void Rescan()
        {
            for (int s = 0; s < 2; s++)
                for (int t = 0; t < 3; t++)
                    _slots[s].Plans[t] = TierResourceRemover.Plan(_manager.Options, _slots[s].Region, TierNames[t]);
        }

        private void Ui(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); } catch { }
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
                Opacity = 0.1 + 0.9 * _appear;
                dirty = true;
            }
            float ct = _hoverAction == "closeX" ? 1f : 0f;
            if (Math.Abs(ct - _closeHover) > 0.003f) { _closeHover += (ct - _closeHover) * ease; dirty = true; }
            float rt = _hoverAction == "refresh" ? 1f : 0f;
            if (Math.Abs(rt - _refreshHover) > 0.003f) { _refreshHover += (rt - _refreshHover) * ease; dirty = true; }
            float bt = _hoverAction == "closeBtn" ? 1f : 0f;
            if (Math.Abs(bt - _bottomCloseHover) > 0.003f) { _bottomCloseHover += (bt - _bottomCloseHover) * ease; dirty = true; }
            for (int s = 0; s < 2; s++)
            {
                for (int t = 0; t < 3; t++)
                {
                    float target = _hoverAction == "del:" + s + ":" + t ? 1f : 0f;
                    if (Math.Abs(_deleteHover[s, t] - target) > 0.003f)
                    {
                        _deleteHover[s, t] += (target - _deleteHover[s, t]) * ease;
                        dirty = true;
                    }
                }
            }
            if (_busy) dirty = true;
            if (dirty) Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.ScaleTransform(_scale, _scale);
            Render(g);
        }

        private PointF DesignPoint(Point p) { return new PointF(p.X / _scale, p.Y / _scale); }

        private static RectangleF CardRect(int slot)
        {
            return new RectangleF(40f + slot * 608f, 108f, 592f, 430f);
        }

        private static RectangleF RowRect(int slot, int tier)
        {
            RectangleF card = CardRect(slot);
            return new RectangleF(card.X + 14f, card.Y + 64f + tier * 118f, card.Width - 28f, 110f);
        }

        private static RectangleF DeleteRect(int slot, int tier)
        {
            RectangleF row = RowRect(slot, tier);
            return new RectangleF(row.Right - 14f - 86f, row.Y + 37f, 86f, 36f);
        }

        private static RectangleF CloseRect() { return new RectangleF(BaseW - 58f, 24f, 38f, 38f); }
        private static RectangleF RefreshRect() { return new RectangleF(BaseW - 40f - 92f * 2f - 10f, 634f, 92f, 40f); }
        private static RectangleF BottomCloseRect() { return new RectangleF(BaseW - 40f - 92f, 634f, 92f, 40f); }

        private static Color TierColor(int tier)
        {
            if (tier == 0) return Color.FromArgb(255, 186, 118);
            if (tier == 1) return Color.FromArgb(118, 186, 255);
            return Color.FromArgb(102, 230, 174);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = DesignPoint(e.Location);
            string action = "";
            if (CloseRect().Contains(p)) action = "closeX";
            else if (!_busy && RefreshRect().Contains(p)) action = "refresh";
            else if (!_busy && BottomCloseRect().Contains(p)) action = "closeBtn";
            else if (!_busy)
            {
                for (int s = 0; s < 2 && action.Length == 0; s++)
                {
                    for (int t = 0; t < 3; t++)
                    {
                        TierRemovalPlan plan = _slots[s].Plans[t];
                        if (plan == null) continue;
                        if (DeleteRect(s, t).Contains(p) && plan.AnythingToRemove)
                        {
                            action = "del:" + s + ":" + t;
                            break;
                        }
                    }
                }
            }
            if (action != _hoverAction) _hoverAction = action;
            Cursor = action.Length > 0 ? Cursors.Hand : (p.Y < 86f ? Cursors.SizeAll : Cursors.Default);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverAction = "";
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            PointF p = DesignPoint(e.Location);
            if (CloseRect().Contains(p) && !_busy) { Close(); return; }
            if (_busy) return;
            if (BottomCloseRect().Contains(p)) { Close(); return; }
            if (RefreshRect().Contains(p))
            {
                Rescan();
                _statusMessage = "已重新扫描两服 UHD / HD / SD 资源占用。";
                _statusError = false;
                _statusSuccess = false;
                Invalidate();
                return;
            }
            for (int s = 0; s < 2; s++)
            {
                for (int t = 0; t < 3; t++)
                {
                    if (!DeleteRect(s, t).Contains(p)) continue;
                    DeleteTier(s, t);
                    return;
                }
            }
            if (p.Y < 86f)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && !_busy) { Close(); e.Handled = true; }
            else if (e.KeyCode == Keys.F5 && !_busy)
            {
                Rescan();
                _statusMessage = "已重新扫描两服 UHD / HD / SD 资源占用。";
                _statusError = false;
                _statusSuccess = false;
                Invalidate();
                e.Handled = true;
            }
        }

        private void DeleteTier(int slotIndex, int tierIndex)
        {
            if (_busy) return;
            Slot slot = _slots[slotIndex];
            TierRemovalPlan plan = slot.Plans[tierIndex];
            if (plan == null || !String.IsNullOrEmpty(plan.Error) || !plan.AnythingToRemove) return;
            _statusError = false;
            _statusSuccess = false;

            try
            {
                ManagerStatus status = _manager.Inspect(false);
                int running = status.GameProcesses.Count + status.LauncherProcesses.Count + status.UpdaterProcesses.Count;
                if (running > 0)
                {
                    _statusError = true;
                    _statusMessage = "检测到游戏 / 官方启动器 / 更新器仍在运行，已阻止删除。";
                    Invalidate();
                    ModernMessageBox.Show(this,
                        "检测到游戏 / 官方启动器 / 更新器仍在运行，无法删除画质资源。\n\n" +
                        "请先完全退出游戏与官方启动器后再试。",
                        "无法删除 " + plan.TierUpper + " 资源", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            catch (Exception ex)
            {
                _statusError = true;
                _statusMessage = "进程检查失败：" + ex.Message;
                Invalidate();
                ModernMessageBox.Show(this, "进程检查失败，已取消删除：\n\n" + ex.Message,
                    "无法删除 " + plan.TierUpper + " 资源", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            bool lastTier = plan.HasGameContent;
            if (lastTier)
            {
                for (int i = 0; i < 3; i++)
                {
                    if (i == tierIndex) continue;
                    TierRemovalPlan other = slot.Plans[i];
                    if (other != null && other.HasGameContent) lastTier = false;
                }
            }

            string detail = "确认永久删除 " + slot.Name + " 的 " + plan.TierUpper + " 画质资源？\n\n" +
                TierResourceRemover.DescribePlan(plan) + "\n\n" +
                "将删除：\n" +
                "· Client\\Content\\" + plan.TierUpper + "（该画质主体资源包）\n" +
                "· Client\\Saved\\Resources 中 " + plan.TierUpper + " 专属的可选资源 / 视频 / 挂载清单\n" +
                "· launcherDownload\\" + plan.Tier + " 预下载缓存" +
                (plan.HasRegistration ? "\n· 清除 launcherDownloadConfig 中的 " + plan.TierUpper + " 版本登记" : "") +
                "\n\n此操作不可恢复，需要该档位时必须重新下载。";
            if (lastTier)
                detail += "\n\n注意：" + plan.TierUpper + " 是" + slot.Name + "当前唯一已安装的档位，删除后将无法启动游戏，直到重新下载任一档位。";

            DialogResult answer = ModernMessageBox.Show(this, detail, "删除 " + slot.Name + " " + plan.TierUpper + " 资源",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            _busy = true;
            _busyKey = slot.Key + ":" + plan.Tier;
            _statusError = false;
            _statusSuccess = false;
            _statusMessage = "正在删除 " + slot.Name + " " + plan.TierUpper + "…";
            Invalidate();
            TierRemovalPlan target = plan;
            Thread worker = new Thread(delegate() { RunDelete(slotIndex, target); });
            worker.IsBackground = true;
            worker.Name = "WuWaSwitch.TierCleanup";
            worker.Start();
        }

        private void RunDelete(int slotIndex, TierRemovalPlan plan)
        {
            Slot slot = _slots[slotIndex];
            TierRemovalResult result = null;
            Exception failure = null;
            try
            {
                result = TierResourceRemover.Execute(_manager.Options, slot.Region, plan.Tier, plan, false,
                    delegate(string line)
                    {
                        Ui(delegate
                        {
                            _statusMessage = line;
                            _statusError = false;
                            Invalidate();
                        });
                    });
            }
            catch (Exception ex) { failure = ex; }
            Ui(delegate
            {
                if (IsDisposed) return;
                _busy = false;
                _busyKey = "";
                TierRemovalPlan fresh = TierResourceRemover.Plan(_manager.Options, slot.Region, plan.Tier);
                for (int i = 0; i < 3; i++)
                    if (TierNames[i] == plan.Tier) slot.Plans[i] = fresh;
                if (failure == null && result != null && result.Errors.Count == 0)
                {
                    string key = slot.Key + ":" + plan.Tier;
                    if (!_deletedKeys.Contains(key)) _deletedKeys.Add(key);
                    _statusSuccess = true;
                    _statusError = false;
                    _statusMessage = "已删除 " + slot.Name + " " + plan.TierUpper + "：释放 " +
                        ResourcePackDownloader.FormatBytes(result.RemovedBytes) + "（" + result.RemovedFiles + " 个文件）" +
                        (result.ConfigUpdated ? "，已清除版本登记" : "") + "。";
                    try
                    {
                        _manager.Log("UI TIER delete " + key + " entries=" + result.RemovedEntries +
                            " files=" + result.RemovedFiles + " bytes=" + result.RemovedBytes +
                            " config=" + result.ConfigUpdated);
                    }
                    catch { }
                    Invalidate();
                    ModernMessageBox.Show(this,
                        "已删除 " + slot.Name + " 的 " + plan.TierUpper + " 资源，释放 " +
                        ResourcePackDownloader.FormatBytes(result.RemovedBytes) + "（" + result.RemovedFiles + " 个文件）。" +
                        (result.ConfigUpdated ? "\n\n已同步清除版本登记；" : "\n\n") +
                        "该档位现在不可用于启动，需要时可在主页点击该档位重新下载。",
                        "删除完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    _statusSuccess = false;
                    _statusError = true;
                    string message = failure != null ? failure.Message
                        : (result != null ? String.Join("\n", result.Errors.ToArray()) : "未知错误");
                    _statusMessage = "删除 " + slot.Name + " " + plan.TierUpper + " 未完全成功。";
                    Invalidate();
                    ModernMessageBox.Show(this, "删除未完全成功：\n\n" + message + "\n\n未删除的部分保留原样，可排除占用后重试。",
                        "删除未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            });
        }

        // ---- rendering ---------------------------------------------------------------

        private void Render(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            RectangleF full = new RectangleF(0f, 0f, BaseW, BaseH);
            using (LinearGradientBrush bg = new LinearGradientBrush(full,
                Color.FromArgb(10, 15, 29), Color.FromArgb(6, 10, 20), 112f))
                g.FillRectangle(bg, full);
            Draw.FillGlow(g, 120f, 160f, 440f, Palette.CnA, 22);
            Draw.FillGlow(g, 1160f, 170f, 470f, Palette.GlA, 22);
            Draw.FillGlow(g, 640f, 720f, 480f, Palette.Amber, 11);

            DrawHeader(g);
            for (int s = 0; s < 2; s++) DrawSlotCard(g, s);
            DrawFooter(g);

            using (GraphicsPath outline = Draw.RoundRect(0.8f, 0.8f, BaseW - 1.6f, BaseH - 1.6f, 24.5f))
            using (LinearGradientBrush brush = new LinearGradientBrush(full,
                Color.FromArgb(165, 124, 112, 146), Color.FromArgb(55, 35, 47, 76), 125f))
            using (Pen pen = new Pen(brush, 1.2f)) g.DrawPath(pen, outline);
        }

        private void DrawHeader(Graphics g)
        {
            RectangleF icon = new RectangleF(38f, 25f, 42f, 42f);
            Draw.FillRounded(g, icon, 12f, Color.FromArgb(27, 36, 55));
            Draw.StrokeRounded(g, icon, 12f, Palette.Alpha(Palette.Amber, 120), 1.1f);
            Color glyph = Palette.Mix(Palette.Amber, Color.White, 0.25f);
            using (Pen pen = new Pen(glyph, 1.8f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                float cx = 59f, cy = 47f;
                g.DrawLine(pen, cx - 8f, cy - 5f, cx + 8f, cy - 5f);
                g.DrawLine(pen, cx - 3f, cy - 5f, cx - 2.6f, cy - 8.5f);
                g.DrawLine(pen, cx + 3f, cy - 5f, cx + 2.6f, cy - 8.5f);
                g.DrawLine(pen, cx - 2.6f, cy - 8.5f, cx + 2.6f, cy - 8.5f);
                g.DrawLine(pen, cx - 6f, cy - 5f, cx - 5f, cy + 8.5f);
                g.DrawLine(pen, cx + 6f, cy - 5f, cx + 5f, cy + 8.5f);
                g.DrawLine(pen, cx - 5f, cy + 8.5f, cx + 5f, cy + 8.5f);
                g.DrawLine(pen, cx - 2f, cy - 1.5f, cx - 2f, cy + 5f);
                g.DrawLine(pen, cx + 2f, cy - 1.5f, cx + 2f, cy + 5f);
            }
            Draw.Text(g, "删除画质资源", TitleFont, Palette.Text, 94f, 20f);
            Draw.Spaced(g, "DELETE RESOURCE TIERS  /  UHD · HD · SD", Fonts.Micro, Palette.Muted, 95f, 56f, 1f);

            RectangleF close = CloseRect();
            float cx2 = close.X + close.Width / 2f, cy2 = close.Y + close.Height / 2f;
            if (_closeHover > 0.01f) Draw.FillRounded(g, close, 11f, Palette.Alpha(Palette.Danger, (int)(_closeHover * 220f)));
            using (Pen pen = new Pen(Palette.Mix(Palette.Muted, Color.White, _closeHover), 1.55f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx2 - 5f, cy2 - 5f, cx2 + 5f, cy2 + 5f);
                g.DrawLine(pen, cx2 + 5f, cy2 - 5f, cx2 - 5f, cy2 + 5f);
            }
            using (LinearGradientBrush line = new LinearGradientBrush(new RectangleF(38f, 86f, BaseW - 76f, 1f),
                Color.FromArgb(64, 116, 126, 159), Color.FromArgb(8, 116, 126, 159), 0f))
                g.FillRectangle(line, 38f, 86f, BaseW - 76f, 1f);
        }

        private void DrawSlotCard(Graphics g, int slotIndex)
        {
            Slot slot = _slots[slotIndex];
            RectangleF r = CardRect(slotIndex);
            using (GraphicsPath path = Draw.RoundRect(r, 23f))
            {
                Color top = Palette.Mix(Color.FromArgb(22, 30, 49), slot.A, 0.045f);
                using (LinearGradientBrush fill = new LinearGradientBrush(r, top, Color.FromArgb(14, 21, 37), 100f))
                    g.FillPath(fill, path);
                GraphicsState st = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                Draw.FillGlow(g, r.X + 70f, r.Y + 10f, 170f, slot.A, 21);
                Draw.FillGlow(g, r.Right - 80f, r.Y + 20f, 220f, slot.B, 13);
                g.Restore(st);
                using (LinearGradientBrush border = new LinearGradientBrush(r, Palette.Alpha(slot.A, 93), Color.FromArgb(39, 51, 77), 20f))
                using (Pen pen = new Pen(border, 1.15f)) g.DrawPath(pen, path);
            }
            using (SolidBrush dot = new SolidBrush(slot.A)) g.FillEllipse(dot, r.X + 24f, r.Y + 21f, 8f, 8f);
            Draw.Text(g, slot.Name, CardTitle, Palette.Text, r.X + 40f, r.Y + 13f);
            Draw.TextRight(g, slot.Code + "  ·  档位资源与缓存", TinyFont, Palette.Muted, r.Right - 22f, r.Y + 21f);

            for (int t = 0; t < 3; t++) DrawRow(g, slot, slotIndex, t);
        }

        private void DrawRow(Graphics g, Slot slot, int slotIndex, int tierIndex)
        {
            RectangleF row = RowRect(slotIndex, tierIndex);
            TierRemovalPlan plan = slot.Plans[tierIndex];
            Color tierColor = TierColor(tierIndex);
            bool hasError = plan != null && !String.IsNullOrEmpty(plan.Error);
            bool removable = plan != null && !hasError && plan.AnythingToRemove;
            bool busyHere = _busy && _busyKey == slot.Key + ":" + TierNames[tierIndex];

            using (GraphicsPath path = Draw.RoundRect(row, 15f))
            {
                Color top = removable ? Palette.Mix(Color.FromArgb(26, 35, 55), tierColor, 0.035f) : Color.FromArgb(20, 27, 44);
                Color bottom = removable ? Color.FromArgb(16, 23, 40) : Color.FromArgb(15, 21, 36);
                using (LinearGradientBrush fill = new LinearGradientBrush(row, top, bottom, 92f)) g.FillPath(fill, path);
                using (Pen border = new Pen(removable ? Palette.Alpha(tierColor, 68) : Color.FromArgb(38, 49, 73), 1f))
                    g.DrawPath(border, path);
            }

            RectangleF badge = new RectangleF(row.X + 16f, row.Y + 16f, 44f, 44f);
            Draw.FillRounded(g, badge, 12f, Palette.Alpha(tierColor, removable ? 32 : 16));
            Draw.StrokeRounded(g, badge, 12f, Palette.Alpha(tierColor, removable ? 150 : 70), 1.05f);
            Draw.TextCenter(g, TierUpper[tierIndex], TierFont,
                removable ? Palette.Mix(tierColor, Color.White, 0.24f) : Palette.Muted, badge);

            float tx = row.X + 72f;
            float maxTextW = row.Right - 14f - 86f - 8f - tx;
            string status;
            Color statusColor;
            if (hasError) { status = "扫描失败"; statusColor = Danger; }
            else if (plan == null) { status = "未扫描"; statusColor = Palette.Muted; }
            else if (plan.HasGameContent) { status = "已安装"; statusColor = Success; }
            else if (removable) { status = "仅缓存 / 登记"; statusColor = Palette.Amber; }
            else { status = "未安装"; statusColor = Palette.Muted; }
            string title = TierUpper[tierIndex] + " · " + status;
            using (SolidBrush titleBrush = new SolidBrush(removable ? Palette.Text : Palette.TextSoft))
                g.DrawString(title, RowTitle, titleBrush, tx, row.Y + 12f, StringFormat.GenericTypographic);
            if (hasError)
            {
                using (SolidBrush errBrush = new SolidBrush(Danger))
                    g.DrawString("无法读取目录", SmallFont, errBrush, tx, row.Y + 37f, StringFormat.GenericTypographic);
                using (SolidBrush errBrush = new SolidBrush(Palette.Muted))
                    g.DrawString(plan.Error.Length > 22 ? plan.Error.Substring(0, 22) + "…" : plan.Error, TinyFont, errBrush, tx, row.Y + 59f, StringFormat.GenericTypographic);
            }
            else if (plan != null && removable)
            {
                using (SolidBrush sum = new SolidBrush(Palette.TextSoft))
                    g.DrawString("游戏 " + ResourcePackDownloader.FormatBytes(plan.GameBytes) +
                        " · 缓存 " + ResourcePackDownloader.FormatBytes(plan.CacheBytes), SmallFont, sum, tx, row.Y + 35f,
                        StringFormat.GenericTypographic);
                string total = "可释放 " + ResourcePackDownloader.FormatBytes(plan.TotalBytes);
                if (plan.TotalFiles > 0) total += " · " + plan.TotalFiles.ToString("N0") + " 文件";
                else if (plan.HasRegistration) total += " · 含版本登记";
                using (SolidBrush acc = new SolidBrush(Palette.Mix(tierColor, Color.White, 0.25f)))
                    g.DrawString(total, TinyFont, acc, tx, row.Y + 59f, StringFormat.GenericTypographic);
            }
            else
            {
                using (SolidBrush sum = new SolidBrush(Palette.Muted))
                    g.DrawString(hasError ? "" : "没有该档位的游戏资源或下载缓存", SmallFont, sum, tx, row.Y + 38f,
                        StringFormat.GenericTypographic);
                using (SolidBrush hint = new SolidBrush(Palette.Faint))
                    g.DrawString("无需清理", TinyFont, hint, tx, row.Y + 59f, StringFormat.GenericTypographic);
            }

            RectangleF button = DeleteRect(slotIndex, tierIndex);
            bool enabled = removable && !_busy && !_preview;
            float hover = enabled ? _deleteHover[slotIndex, tierIndex] : 0f;
            using (GraphicsPath bp = Draw.RoundRect(button, 17f))
            {
                if (enabled)
                {
                    Color top = Palette.Mix(Color.FromArgb(44, 30, 40), Danger, 0.08f + hover * 0.28f);
                    Color bottom = Palette.Mix(Color.FromArgb(30, 23, 38), Danger, 0.04f + hover * 0.18f);
                    using (LinearGradientBrush fill = new LinearGradientBrush(button, top, bottom, 90f)) g.FillPath(fill, bp);
                    using (Pen border = new Pen(Palette.Alpha(Danger, (int)(108f + hover * 105f)), 1.1f)) g.DrawPath(border, bp);
                    Draw.TextCenter(g, busyHere ? "删除中…" : "删除", ButtonFont,
                        Palette.Mix(Danger, Color.White, 0.35f + hover * 0.35f), button);
                }
                else
                {
                    using (LinearGradientBrush fill = new LinearGradientBrush(button, Color.FromArgb(24, 31, 49), Color.FromArgb(19, 25, 42), 90f))
                        g.FillPath(fill, bp);
                    using (Pen border = new Pen(Color.FromArgb(45, 56, 82), 1.05f)) g.DrawPath(border, bp);
                    Draw.TextCenter(g, busyHere ? "删除中…" : (removable ? "删除" : "无资源"), ButtonFont,
                        Color.FromArgb(104, 119, 146), button);
                }
            }
            if (busyHere)
            {
                using (Pen spin = new Pen(Palette.Alpha(Palette.Amber, 200), 1.6f))
                {
                    spin.StartCap = LineCap.Round; spin.EndCap = LineCap.Round;
                    float a = (float)((_clock.Elapsed.TotalSeconds * 220.0) % 360.0);
                    RectangleF sr = new RectangleF(badge.X + 34f, badge.Y - 5f, 16f, 16f);
                    g.DrawArc(spin, sr, a, 100f);
                }
            }
        }

        private void DrawFooter(Graphics g)
        {
            string status = _statusMessage ?? "";
            Color statusColor = _statusError ? Danger : (_statusSuccess ? Success : Palette.Muted);
            float maxWidth = 900f;
            using (StringFormat typo = new StringFormat(StringFormat.GenericTypographic))
            {
                while (status.Length > 6 && g.MeasureString(status, SmallFont, 2000, typo).Width > maxWidth)
                    status = status.Substring(0, status.Length - 2);
            }
            if (status != _statusMessage) status += "…";
            Draw.Text(g, status, SmallFont, statusColor, 40f, 638f);
            Draw.Text(g, "删除不可恢复，需重新下载  ·  必须先退出游戏 / 官方启动器 / 更新器  ·  F5 刷新", TinyFont, Palette.Muted, 40f, 666f);

            RectangleF refresh = RefreshRect();
            float rh = _busy ? 0f : _refreshHover;
            using (GraphicsPath path = Draw.RoundRect(refresh, 16f))
            {
                Color top = Palette.Mix(Color.FromArgb(24, 33, 53), Palette.GlA, 0.05f + rh * 0.1f);
                using (LinearGradientBrush fill = new LinearGradientBrush(refresh, top, Color.FromArgb(17, 25, 43), 90f))
                    g.FillPath(fill, path);
                using (Pen border = new Pen(Palette.Alpha(Palette.GlA, (int)(82 + rh * 105)), 1.1f)) g.DrawPath(border, path);
                Draw.TextCenter(g, "刷新", ButtonFont, _busy ? Color.FromArgb(104, 119, 146) : Palette.Mix(Palette.TextSoft, Color.White, rh * 0.5f), refresh);
            }
            RectangleF close = BottomCloseRect();
            float bh = _busy ? 0f : _bottomCloseHover;
            using (GraphicsPath path = Draw.RoundRect(close, 16f))
            {
                Color c1 = Palette.Mix(Color.FromArgb(88, 227, 210), Color.White, bh * 0.16f);
                Color c2 = Palette.Mix(Color.FromArgb(81, 163, 242), Color.White, bh * 0.11f);
                using (LinearGradientBrush fill = new LinearGradientBrush(close,
                    _busy ? Color.FromArgb(40, 60, 78) : c1, _busy ? Color.FromArgb(31, 48, 66) : c2, 15f))
                    g.FillPath(fill, path);
                Draw.TextCenter(g, "关闭", ButtonFont, _busy ? Color.FromArgb(135, 157, 172) : Color.FromArgb(12, 25, 37), close);
            }
        }
    }
}
