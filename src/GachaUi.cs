using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WuWaSwitch
{
    internal sealed class GachaForm : Form
    {
        // Keep these exactly aligned with the main selector window (1160 × 840 design pixels, DPI-scaled).
        private const float BaseW = 1160f;
        private const float BaseH = 840f;
        private static readonly Color Gold = Color.FromArgb(245, 196, 116);
        private static readonly Color GoldBright = Color.FromArgb(255, 220, 150);
        private static readonly Color Violet = Color.FromArgb(172, 154, 255);
        private static readonly Color Teal = Color.FromArgb(82, 220, 206);
        private static readonly Font TitleFont = Make("Microsoft YaHei UI", 25f, FontStyle.Bold);
        private static readonly Font CardTitle = Make("Microsoft YaHei UI", 30f, FontStyle.Bold);
        private static readonly Font PanelTitle = Make("Microsoft YaHei UI", 18f, FontStyle.Bold);
        private static readonly Font Body = Make("Microsoft YaHei UI", 15f, FontStyle.Regular);
        private static readonly Font BodyBold = Make("Microsoft YaHei UI", 15f, FontStyle.Bold);
        private static readonly Font Small = Make("Microsoft YaHei UI", 12.5f, FontStyle.Regular);
        private static readonly Font Tiny = Make("Microsoft YaHei UI", 11f, FontStyle.Regular);
        private static readonly Font StatNumber = Make("Microsoft YaHei UI", 34f, FontStyle.Bold);
        private static readonly Font Chip = Make("Microsoft YaHei UI", 13f, FontStyle.Bold);
        private static readonly Font ButtonFont = Make("Microsoft YaHei UI", 13.5f, FontStyle.Bold);
        private static readonly Font StarFont = Make("Microsoft YaHei UI", 12f, FontStyle.Bold);

        private readonly GachaService _service;
        public bool DockRequested { get; private set; }
        private float _scale;
        private GachaArchive _archive = new GachaArchive();
        private string _archiveError;
        private string _selectedUid;
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;
        private bool _busy;
        private string _statusMessage = "抽卡档案仅保存在本机，可随时导出 JSON 备份。";
        private bool _statusError;
        private int _hoverAction = -1;
        private int _pressAction = -1;
        private int _hoverTab = -1;
        private bool _hoverClose;
        private readonly float[] _hoverAnim = new float[7];
        private float _closeHoverAnim;
        private readonly RectangleF _closeRect = new RectangleF(BaseW - 55f, 24f, 36f, 36f);
        private readonly string[] _actions = { "scan-log", "sync-link", "import", "export-one", "export-all", "open-dir", "webdav" };
        private readonly RectangleF[] _actionRects;
        private readonly List<RectangleF> _tabRects = new List<RectangleF>();

        private static Font Make(string family, float size, FontStyle style)
        {
            try { return new Font(family, size, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Pixel); }
        }

        public GachaForm()
        {
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero)) _scale = Math.Max(1f, screen.DpiX / 96f);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size((int)Math.Round(BaseW * _scale), (int)Math.Round(BaseH * _scale));
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Palette.BgBottom;
            Text = "鸣潮 · 抽卡档案";
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            int[] widths = { 175, 150, 115, 130, 115, 90, 195 };
            _actionRects = new RectangleF[widths.Length];
            float x = 40f;
            for (int i = 0; i < widths.Length; i++)
            {
                _actionRects[i] = new RectangleF(x, 708f, widths[i], 58f);
                x += widths[i] + 12f;
            }
            ManagerOptions options = ManagerOptions.Defaults();
            GachaArchiveStore store = new GachaArchiveStore(Path.Combine(options.AppRoot, "gacha"));
            _service = new GachaService(store, new HttpGachaTransport(), delegate(string line) { new Manager(options).Log(line); });
            ReloadArchive();
            _timer.Interval = 40;
            _timer.Tick += OnTick;
            _timer.Start();
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
        }

        private void ReloadArchive()
        {
            try
            {
                _archive = _service.LoadArchive();
                _archiveError = null;
                if (_archive.Accounts.Count == 0) _selectedUid = null;
                else if (_selectedUid == null || _archive.Find(_selectedUid) == null)
                {
                    GachaAccount newest = _archive.Accounts.OrderByDescending(a => a.LastAttemptAt ?? "").ThenBy(a => a.Uid).First();
                    _selectedUid = newest.Uid;
                }
            }
            catch (Exception ex)
            {
                _archive = new GachaArchive();
                _archiveError = ex.Message;
                _statusError = true;
                _statusMessage = ex.Message;
            }
            Invalidate();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            using (GraphicsPath path = Draw.RoundRect(0f, 0f, ClientSize.Width, ClientSize.Height, 25f * _scale))
                this.Region = new System.Drawing.Region(path);
            _lastFrame = _clock.Elapsed.TotalSeconds;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _timer.Dispose();
            base.OnFormClosed(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                _statusMessage = "正在与官方接口同步，请等待本次同步完成。";
                Invalidate();
                return;
            }
            base.OnFormClosing(e);
        }

        private RectangleF[] TabRects()
        {
            _tabRects.Clear();
            float x = 40f;
            foreach (GachaAccount account in OrderedAccounts())
            {
                float width = 190f;
                _tabRects.Add(new RectangleF(x, 102f, width, 38f));
                x += width + 10f;
            }
            return _tabRects.ToArray();
        }

        private IEnumerable<GachaAccount> OrderedAccounts()
        {
            return _archive.Accounts.OrderByDescending(a => a.LastAttemptAt ?? "").ThenBy(a => a.Uid, StringComparer.Ordinal);
        }

        private bool ActionEnabled(string id)
        {
            if (_busy) return false;
            if (id == "open-dir" || id == "webdav") return true;
            if (_archiveError != null) return false;
            if (id == "scan-log" || id == "sync-link" || id == "import") return true;
            if (id == "export-one") return _archive.Find(_selectedUid ?? "") != null;
            if (id == "export-all") return _archive.Accounts.Count > 0;
            return false;
        }

        private void OnTick(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.06, Math.Max(0.001, now - _lastFrame));
            _lastFrame = now;
            bool moving = false;
            for (int i = 0; i < _actions.Length; i++)
            {
                float target = (_hoverAction == i && ActionEnabled(_actions[i])) ? 1f : 0f;
                if (Math.Abs(_hoverAnim[i] - target) > 0.004f) moving = true;
                _hoverAnim[i] += (target - _hoverAnim[i]) * Math.Min(1f, dt * 16f);
            }
            float ct = _hoverClose ? 1f : 0f;
            if (Math.Abs(_closeHoverAnim - ct) > 0.004f) moving = true;
            _closeHoverAnim += (ct - _closeHoverAnim) * Math.Min(1f, dt * 16f);
            if (moving || _busy) Invalidate();
            else if (now - _lastFrame > 0.5 && _busy) Invalidate();
        }

        private PointF DesignPoint(Point p) { return new PointF(p.X / _scale, p.Y / _scale); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.ScaleTransform(_scale, _scale);
            Render(g);
        }

        private void Render(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            RectangleF full = new RectangleF(0f, 0f, BaseW, BaseH);
            using (LinearGradientBrush bg = new LinearGradientBrush(full, Color.FromArgb(11, 15, 29), Color.FromArgb(6, 9, 19), 112f))
                g.FillRectangle(bg, full);
            Draw.FillGlow(g, 1060f, 70f, 430f, Gold, 29);
            Draw.FillGlow(g, 80f, 760f, 450f, Palette.GlA, 19);
            DrawHeader(g);
            if (_archiveError != null) DrawArchiveError(g);
            else if (_archive.Accounts.Count == 0) DrawEmpty(g);
            else DrawDashboard(g);
            DrawActions(g);
            DrawFooter(g);
            using (GraphicsPath outline = Draw.RoundRect(0.8f, 0.8f, BaseW - 1.6f, BaseH - 1.6f, 24.5f))
            using (LinearGradientBrush brush = new LinearGradientBrush(full, Color.FromArgb(165, 124, 102, 133), Color.FromArgb(55, 35, 47, 76), 125f))
            using (Pen pen = new Pen(brush, 1.2f)) g.DrawPath(pen, outline);
        }

        private void DrawHeader(Graphics g)
        {
            RectangleF icon = new RectangleF(40f, 27f, 40f, 40f);
            Draw.FillRounded(g, icon, 12f, Color.FromArgb(38, 42, 54));
            Draw.StrokeRounded(g, icon, 12f, Palette.Alpha(Gold, 145), 1.1f);
            DrawStar(g, 60f, 47f, 9.5f, 3.7f, GoldBright);
            Draw.Text(g, "抽卡档案", TitleFont, Palette.Text, 94f, 22f);
            Draw.Spaced(g, "CONVENE ARCHIVE  /  LOCAL · PERMANENT", Fonts.Micro, Palette.Muted, 95f, 57f, 1f);
            Color glyph = Palette.Mix(Palette.Muted, Palette.Text, _closeHoverAnim);
            if (_closeHoverAnim > 0.01f) Draw.FillRounded(g, _closeRect, 11f, Palette.Alpha(Palette.Danger, (int)(_closeHoverAnim * 220f)));
            using (Pen pen = new Pen(glyph, 1.55f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                float cx = _closeRect.X + 18f, cy = _closeRect.Y + 18f;
                g.DrawLine(pen, cx - 5f, cy - 5f, cx + 5f, cy + 5f);
                g.DrawLine(pen, cx + 5f, cy - 5f, cx - 5f, cy + 5f);
            }
            using (LinearGradientBrush line = new LinearGradientBrush(new RectangleF(40f, 86f, 1080f, 1f), Color.FromArgb(64, 116, 126, 159), Color.FromArgb(8, 116, 126, 159), 0f))
                g.FillRectangle(line, 40f, 86f, 1080f, 1f);
            if (_busy)
            {
                string label = "正在同步 · 请稍候";
                float tw = g.MeasureString(label, Small, 500).Width;
                RectangleF pill = new RectangleF(BaseW - 70f - tw - 30f, 31f, tw + 30f, 32f);
                Draw.FillRounded(g, pill, 16f, Palette.Alpha(Gold, 23));
                Draw.StrokeRounded(g, pill, 16f, Palette.Alpha(Gold, 92), 1f);
                using (SolidBrush dot = new SolidBrush(Gold)) g.FillEllipse(dot, pill.X + 13f, pill.Y + 12f, 7f, 7f);
                Draw.Text(g, label, Small, GoldBright, pill.X + 26f, pill.Y + 7.2f);
            }
        }

        private void DrawStar(Graphics g, float cx, float cy, float outer, float inner, Color color)
        {
            PointF[] pts = new PointF[8];
            for (int i = 0; i < 8; i++)
            {
                double a = -Math.PI / 2 + i * Math.PI / 4;
                float r = i % 2 == 0 ? outer : inner;
                pts[i] = new PointF(cx + (float)Math.Cos(a) * r, cy + (float)Math.Sin(a) * r);
            }
            using (SolidBrush b = new SolidBrush(color)) g.FillPolygon(b, pts);
        }

        private void DrawArchiveError(Graphics g)
        {
            RectangleF card = new RectangleF(40f, 110f, 1080f, 526f);
            Draw.FillRounded(g, card, 25f, Color.FromArgb(25, 24, 35));
            Draw.StrokeRounded(g, card, 25f, Palette.Alpha(Palette.Danger, 120), 1.3f);
            Draw.Text(g, "抽卡档案需要处理", CardTitle, Palette.Danger, 82f, 160f);
            Draw.Text(g, _archiveError, Body, Palette.TextSoft, 84f, 230f);
            Draw.Text(g, "已有档案不会被覆盖。请先打开「档案目录」，备份 gacha-data.json 与 backups 文件夹。", Body, Palette.TextSoft, 84f, 280f);
            Draw.Text(g, "可从 backups 中挑选最近的正常备份改名为 gacha-data.json 后重开本窗口；如需协助请保留原文件。", Small, Palette.Muted, 84f, 326f);
        }

        private void DrawEmpty(Graphics g)
        {
            RectangleF card = new RectangleF(40f, 104f, 1080f, 544f);
            using (GraphicsPath path = Draw.RoundRect(card, 25f))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(card, Color.FromArgb(23, 30, 49), Color.FromArgb(14, 20, 36), 100f))
                    g.FillPath(fill, path);
                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                Draw.FillGlow(g, 974f, 360f, 250f, Gold, 32);
                Draw.FillGlow(g, 1064f, 500f, 190f, Palette.GlA, 18);
                DrawArchiveEmblem(g, 962f, 374f);
                g.Restore(state);
                using (LinearGradientBrush border = new LinearGradientBrush(card, Palette.Alpha(Gold, 108), Palette.Alpha(Palette.GlA, 72), 20f))
                using (Pen pen = new Pen(border, 1.25f)) g.DrawPath(pen, path);
            }
            Draw.Text(g, "L O C A L   ·   P E R M A N E N T   ·   P R I V A T E", Tiny, Gold, 84f, 146f);
            Draw.Text(g, "把每一次唤取，留在本机。", CardTitle, Palette.Text, 82f, 188f);
            Draw.Text(g, "官方记录会滚动过期；保存到这里的记录由你掌握。", Body, Palette.TextSoft, 84f, 247f);
            DrawStep(g, 84f, 326f, "01", "在游戏内打开「唤取 → 唤取记录」，让日志写入最新链接。");
            DrawStep(g, 84f, 384f, "02", "回到这里点击「扫描日志并同步」，13 个卡池的结果自动去重归档。");
            DrawStep(g, 84f, 442f, "03", "随时导出 JSON 备份；重装、换电脑或迁移后导入即可恢复。");
            using (LinearGradientBrush line = new LinearGradientBrush(new RectangleF(84f, 504f, 640f, 1f), Color.FromArgb(70, Gold), Color.FromArgb(0, Gold), 0f))
                g.FillRectangle(line, 84f, 504f, 640f, 1f);
            Draw.Text(g, "官方接口通常只保留近期约 6 个月；同步到本机后，旧记录会一直保留。", Small, Palette.TextSoft, 84f, 526f);
            Draw.Text(g, "档案只保存 UID、卡池与抽卡结果，不保存抽卡链接、临时令牌或账号密码。", Small, Palette.Muted, 84f, 558f);
            Draw.Text(g, "已使用 ww-manager / wuwa-gacha-tool / WaveTools？点「导入 JSON」即可合并历史。", Small, Palette.Muted, 84f, 590f);
        }

        private void DrawStep(Graphics g, float x, float y, string number, string text)
        {
            Draw.FillRounded(g, new RectangleF(x, y, 39f, 27f), 9f, Palette.Alpha(Gold, 25));
            Draw.TextCenter(g, number, StarFont, GoldBright, new RectangleF(x, y + 0.5f, 39f, 26f));
            Draw.Text(g, text, Body, Palette.TextSoft, x + 52f, y);
        }

        private void DrawArchiveEmblem(Graphics g, float cx, float cy)
        {
            using (Pen outer = new Pen(Palette.Alpha(Gold, 68), 1.2f)) g.DrawEllipse(outer, cx - 111f, cy - 111f, 222f, 222f);
            using (Pen outer2 = new Pen(Palette.Alpha(Palette.GlA, 45), 1f)) g.DrawEllipse(outer2, cx - 88f, cy - 88f, 176f, 176f);
            using (SolidBrush glow = new SolidBrush(Palette.Alpha(Gold, 22))) g.FillEllipse(glow, cx - 66f, cy - 66f, 132f, 132f);
            DrawStar(g, cx, cy, 52f, 17f, Palette.Alpha(GoldBright, 222));
            DrawStar(g, cx + 83f, cy - 64f, 9f, 3.3f, Palette.Alpha(Palette.GlA, 190));
            DrawStar(g, cx - 89f, cy + 60f, 7f, 2.5f, Palette.Alpha(Gold, 185));
            using (SolidBrush dot = new SolidBrush(Palette.Alpha(Palette.Text, 160))) g.FillEllipse(dot, cx + 76f, cy + 86f, 5f, 5f);
        }

        private void DrawDashboard(Graphics g)
        {
            GachaAccount[] accounts = OrderedAccounts().Take(5).ToArray();
            RectangleF[] tabs = TabRects();
            for (int i = 0; i < accounts.Length && i < tabs.Length; i++)
            {
                bool sel = accounts[i].Uid == _selectedUid;
                RectangleF r = tabs[i];
                Color tint = sel ? Gold : Color.FromArgb(125, 141, 168);
                Draw.FillRounded(g, r, 13f, sel ? Palette.Alpha(Gold, 27) : Color.FromArgb(17, 24, 41));
                Draw.StrokeRounded(g, r, 13f, sel ? Palette.Alpha(Gold, 170) : Color.FromArgb(43, 55, 81), sel ? 1.25f : 1f);
                using (SolidBrush dot = new SolidBrush(tint)) g.FillEllipse(dot, r.X + 15f, r.Y + 15f, 8f, 8f);
                Draw.Text(g, GachaRules.RegionName(accounts[i].Region) + " · UID " + GachaRules.MaskUid(accounts[i].Uid), Chip, sel ? GoldBright : Palette.TextSoft, r.X + 32f, r.Y + 9.2f);
            }
            Draw.TextRight(g, "多账号按 UID 分库保存，互不混合", Tiny, Palette.Muted, 1120f, 115f);
            GachaAccount account = _archive.Find(_selectedUid ?? "");
            if (account == null) return;
            GachaAccountStats stats = GachaAccountStats.Compute(account);
            float gap = 14f, w = (1080f - gap * 3f) / 4f;
            DrawStatCard(g, new RectangleF(40f, 162f, w, 110f), "总抽数", stats.TotalPulls.ToString("N0"), Palette.Text, Palette.GlA);
            DrawStatCard(g, new RectangleF(40f + (w + gap), 162f, w, 110f), "五星", stats.FiveStars.ToString("N0"), GoldBright, Gold);
            DrawStatCard(g, new RectangleF(40f + (w + gap) * 2f, 162f, w, 110f), "四星", stats.FourStars.ToString("N0"), Palette.Mix(Violet, Color.White, 0.2f), Violet);
            string rate = stats.TotalPulls == 0 ? "—" : stats.FiveStarPercent.ToString("0.00") + "%";
            DrawStatCard(g, new RectangleF(40f + (w + gap) * 3f, 162f, w, 110f), "五星出率", rate, Palette.Text, Teal);
            DrawPoolPanel(g, new RectangleF(40f, 290f, 638f, 386f), stats);
            DrawRecentPanel(g, new RectangleF(694f, 290f, 426f, 386f), account, stats);
        }

        private void DrawStatCard(Graphics g, RectangleF r, string label, string value, Color valueColor, Color accent)
        {
            Draw.FillRounded(g, r, 19f, Color.FromArgb(18, 26, 44));
            Draw.StrokeRounded(g, r, 19f, Color.FromArgb(38, 49, 75), 1.05f);
            Draw.FillRounded(g, new RectangleF(r.X + 18f, r.Y + 19f, 4f, 16f), 2f, accent);
            Draw.Text(g, label, Small, Palette.Muted, r.X + 31f, r.Y + 18f);
            Draw.Text(g, value, StatNumber, valueColor, r.X + 28f, r.Y + 40f);
        }

        private void DrawPoolPanel(Graphics g, RectangleF r, GachaAccountStats stats)
        {
            Draw.FillRounded(g, r, 21f, Color.FromArgb(16, 23, 40));
            Draw.StrokeRounded(g, r, 21f, Color.FromArgb(38, 49, 75), 1.05f);
            Draw.Text(g, "卡池分布", PanelTitle, Palette.Text, r.X + 24f, r.Y + 20f);
            if (stats.Earliest != null)
                Draw.TextRight(g, stats.Earliest.Substring(0, Math.Min(10, stats.Earliest.Length)) + "  →  " + stats.Latest.Substring(0, Math.Min(10, stats.Latest.Length)), Tiny, Palette.Muted, r.Right - 24f, r.Y + 27f);
            List<KeyValuePair<int, int>> pools = stats.ByPool.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(7).ToList();
            if (pools.Count == 0)
            {
                Draw.Text(g, "还没有抽卡记录，先扫描日志或导入备份。", Body, Palette.Muted, r.X + 24f, r.Y + 86f);
                return;
            }
            int max = pools.Max(p => p.Value);
            for (int i = 0; i < pools.Count; i++)
            {
                float y = r.Y + 72f + i * 38f;
                Color tint = i == 0 ? Gold : (i == 1 ? Palette.GlA : (i == 2 ? Violet : Color.FromArgb(129, 163, 222)));
                Draw.Text(g, GachaPools.DisplayName(pools[i].Key), Small, Palette.TextSoft, r.X + 24f, y + 1f);
                RectangleF back = new RectangleF(r.X + 176f, y + 8f, 360f, 7f);
                Draw.FillRounded(g, back, 3.5f, Color.FromArgb(30, 41, 63));
                float w = Math.Max(7f, 360f * pools[i].Value / (float)Math.Max(1, max));
                Draw.FillRounded(g, new RectangleF(back.X, back.Y, w, 7f), 3.5f, Palette.Alpha(tint, 225));
                Draw.TextRight(g, pools[i].Value.ToString("N0"), Small, Palette.Text, r.Right - 24f, y);
            }
            Draw.Text(g, "共 " + stats.ByPool.Count + " 个卡池 · " + stats.TotalPulls.ToString("N0") + " 抽", Tiny, Palette.Muted, r.X + 24f, r.Bottom - 28f);
        }

        private void DrawRecentPanel(Graphics g, RectangleF r, GachaAccount account, GachaAccountStats stats)
        {
            Draw.FillRounded(g, r, 21f, Color.FromArgb(16, 23, 40));
            Draw.StrokeRounded(g, r, 21f, Color.FromArgb(38, 49, 75), 1.05f);
            Draw.Text(g, "最近五星", PanelTitle, Palette.Text, r.X + 24f, r.Y + 20f);
            Draw.TextRight(g, "按获得时间倒序", Tiny, Palette.Muted, r.Right - 24f, r.Y + 27f);
            if (stats.RecentFiveStars.Count == 0)
                Draw.Text(g, "还没有五星记录。", Body, Palette.Muted, r.X + 24f, r.Y + 83f);
            for (int i = 0; i < stats.RecentFiveStars.Count && i < 5; i++)
            {
                GachaRecord rec = stats.RecentFiveStars[i];
                float y = r.Y + 70f + i * 50f;
                Draw.FillRounded(g, new RectangleF(r.X + 23f, y + 2f, 34f, 23f), 8f, Palette.Alpha(Gold, 30));
                Draw.TextCenter(g, "★5", StarFont, GoldBright, new RectangleF(r.X + 23f, y + 2.5f, 34f, 22f));
                Draw.Text(g, rec.Name, BodyBold, Palette.Text, r.X + 68f, y - 1f);
                string sub = GachaPools.DisplayNameForRecord(rec) + (rec.ResourceType.Length > 0 ? " · " + rec.ResourceType : "");
                Draw.TextRight(g, rec.Time.Length >= 10 ? rec.Time.Substring(0, 10) : rec.Time, Tiny, Palette.Muted, r.Right - 24f, y + 4f);
                if (i < 4) using (Pen sep = new Pen(Color.FromArgb(24, 77, 91, 117), 1f)) g.DrawLine(sep, r.X + 24f, y + 34f, r.Right - 24f, y + 34f);
            }
            string sync;
            if (String.IsNullOrEmpty(account.LastSyncAt)) sync = "来源：导入档案 · 尚未完成官方同步";
            else sync = "上次完整同步：" + account.LastSyncAt + (account.LastSyncStatus == "partial" ? "（之后有一次部分失败）" : "");
            if (sync.Length > 38) sync = sync.Substring(0, 38) + "…";
            Draw.Text(g, sync, Tiny, account.LastSyncStatus == "partial" ? Palette.Amber : Palette.Muted, r.X + 24f, r.Bottom - 28f);
        }

        private void DrawActions(Graphics g)
        {
            string[] labels = { "扫描日志并同步", "粘贴链接同步", "导入 JSON", "导出当前账号", "导出全部", "档案目录", "云同步 WebDAV" };
            for (int i = 0; i < _actions.Length; i++)
            {
                bool enabled = ActionEnabled(_actions[i]);
                RectangleF r = _actionRects[i];
                float hover = enabled ? _hoverAnim[i] : 0f;
                bool primary = i == 0;
                using (GraphicsPath path = Draw.RoundRect(r, 17f))
                {
                    if (enabled && primary)
                    {
                        Color c1 = Palette.Mix(Color.FromArgb(255, 209, 132), Color.White, hover * 0.17f);
                        Color c2 = Palette.Mix(Color.FromArgb(245, 167, 104), Color.White, hover * 0.11f);
                        using (LinearGradientBrush fill = new LinearGradientBrush(r, c1, c2, 15f)) g.FillPath(fill, path);
                        Draw.TextCenter(g, labels[i], ButtonFont, Color.FromArgb(37, 28, 20), r);
                    }
                    else if (enabled)
                    {
                        Color top = Palette.Mix(Color.FromArgb(24, 32, 53), Gold, 0.07f + hover * 0.11f);
                        Color bottom = Palette.Mix(Color.FromArgb(17, 24, 42), Palette.GlA, 0.035f + hover * 0.05f);
                        using (LinearGradientBrush fill = new LinearGradientBrush(r, top, bottom, 90f)) g.FillPath(fill, path);
                        using (Pen border = new Pen(Palette.Alpha(Palette.Mix(Gold, Color.White, hover * 0.2f), (int)(90f + hover * 110f)), 1.1f)) g.DrawPath(border, path);
                        Draw.TextCenter(g, labels[i], ButtonFont, Palette.Mix(Palette.TextSoft, Color.White, hover * 0.5f), r);
                    }
                    else
                    {
                        using (LinearGradientBrush fill = new LinearGradientBrush(r, Color.FromArgb(23, 31, 50), Color.FromArgb(17, 24, 41), 90f)) g.FillPath(fill, path);
                        using (Pen border = new Pen(Color.FromArgb(38, 49, 75), 1.05f)) g.DrawPath(border, path);
                        Draw.TextCenter(g, labels[i], ButtonFont, Color.FromArgb(93, 106, 132), r);
                    }
                }
                if (_pressAction == i && enabled)
                {
                    // The small eased press is indicated by brightening the label/hover; no layout shift.
                }
            }
        }

        private void DrawFooter(Graphics g)
        {
            Color c = _archiveError != null || _statusError ? Palette.Danger : (_busy ? GoldBright : Palette.Muted);
            if (!_busy && !_statusError) c = Palette.TextSoft;
            string shown = (_statusMessage ?? "").Replace("\r", " ").Replace("\n", " ");
            while (shown.Length > 4 && g.MeasureString(shown, Small, 2000, StringFormat.GenericTypographic).Width > 720f)
                shown = shown.Substring(0, shown.Length - 2);
            if (shown != _statusMessage) shown += "…";
            Draw.Text(g, shown, Small, c, 42f, 794f);
            Draw.TextRight(g, "仅本机保存  ·  不保存链接或令牌  ·  自动备份最近 15 份", Tiny, Palette.Muted, 1120f, 796f);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = DesignPoint(e.Location);
            _hoverClose = _closeRect.Contains(p);
            int old = _hoverAction;
            _hoverAction = -1;
            _hoverTab = -1;
            for (int i = 0; i < _actionRects.Length; i++)
                if (_actionRects[i].Contains(p) && ActionEnabled(_actions[i])) { _hoverAction = i; break; }
            if (_hoverAction < 0)
            {
                RectangleF[] tabs = TabRects();
                for (int i = 0; i < tabs.Length; i++) if (tabs[i].Contains(p)) { _hoverTab = i; break; }
            }
            if (old != _hoverAction || _hoverClose || _hoverTab >= 0) Cursor = Cursors.Hand;
            else if (p.Y < 84f) Cursor = Cursors.SizeAll;
            else Cursor = Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverAction = -1; _hoverTab = -1; _hoverClose = false;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _busy) return;
            PointF p = DesignPoint(e.Location);
            if (_closeRect.Contains(p)) { DockRequested = true; Close(); return; }
            if (_hoverAction >= 0 && _actionRects[_hoverAction].Contains(p)) { _pressAction = _hoverAction; return; }
            RectangleF[] tabs = TabRects();
            for (int i = 0; i < tabs.Length; i++)
                if (tabs[i].Contains(p)) { SelectAccount(i); return; }
            if (p.Y < 84f)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int pressed = _pressAction;
            _pressAction = -1;
            if (pressed < 0 || _busy) return;
            PointF p = DesignPoint(e.Location);
            if (_actionRects[pressed].Contains(p) && ActionEnabled(_actions[pressed])) ExecuteAction(_actions[pressed]);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_busy) return;
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
            else if (e.KeyCode == Keys.F5) { ReloadArchive(); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter && ActionEnabled("scan-log")) { ExecuteAction("scan-log"); e.Handled = true; }
        }

        private void SelectAccount(int index)
        {
            GachaAccount[] accounts = OrderedAccounts().Take(5).ToArray();
            if (index >= 0 && index < accounts.Length) { _selectedUid = accounts[index].Uid; Invalidate(); }
        }

        private void ExecuteAction(string id)
        {
            if (_busy || !ActionEnabled(id)) return;
            if (id == "scan-log") { StartBackgroundSync(true, null); return; }
            if (id == "sync-link")
            {
                string clip = "";
                try { clip = Clipboard.GetText(); } catch { }
                if (String.IsNullOrWhiteSpace(clip))
                {
                    ModernMessageBox.Show(this, "剪贴板中没有文字。\n\n请先从游戏日志、ww-manager（ww log）或其他工具复制完整的官方唤取记录链接。", "粘贴链接同步", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                StartBackgroundSync(false, clip);
                return;
            }
            if (id == "import") { ImportDialog(); return; }
            if (id == "export-one") { ExportOneDialog(); return; }
            if (id == "export-all") { ExportAllDialog(); return; }
            if (id == "open-dir")
            {
                try
                {
                    Directory.CreateDirectory(_service.Store.RootDir);
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _service.Store.RootDir + "\"") { UseShellExecute = true });
                }
                catch (Exception ex) { ModernMessageBox.Show(this, ex.Message, "无法打开档案目录", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
            if (id == "webdav")
            {
                using (WebDavForm form = new WebDavForm(_service, _service.Store.RootDir))
                    form.ShowDialog(this);
                ReloadArchive();
                Invalidate();
            }
        }

        private void ImportDialog()
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "导入抽卡档案（本机工具 / wuwa-gacha-tool / WaveTools JSON）";
                dialog.Filter = "抽卡档案 (*.json)|*.json|所有文件 (*.*)|*.*";
                dialog.CheckFileExists = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string json = File.ReadAllText(dialog.FileName, Encoding.UTF8);
                    GachaImportResult result = _service.ImportJson(json);
                    _statusError = false;
                    _statusMessage = "导入完成：读取 " + result.Received + " 条，新增 " + result.Added + " 条；已在原有档案上合并。";
                    ReloadArchive();
                    if (result.Accounts.Count > 0) _selectedUid = result.Accounts[0];
                    Invalidate();
                    ModernMessageBox.Show(this, "导入完成，原有记录未被覆盖或删除。\n\n" + String.Join("\n", result.Details.ToArray()), "抽卡档案", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    _statusError = true; _statusMessage = "导入失败：" + ex.Message; Invalidate();
                    ModernMessageBox.Show(this, ex.Message + "\n\n原档案没有改动。", "导入失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void ExportOneDialog()
        {
            GachaAccount account = _archive.Find(_selectedUid ?? "");
            if (account == null) return;
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "导出当前账号抽卡记录";
                dialog.Filter = "抽卡记录 JSON (*.json)|*.json";
                dialog.FileName = "wuwa-gacha-" + account.Uid + "-" + DateTime.Now.ToString("yyyyMMdd") + ".json";
                dialog.OverwritePrompt = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    int count = _service.ExportAccount(account.Uid, dialog.FileName);
                    _statusError = false; _statusMessage = "已导出 " + GachaRules.MaskUid(account.Uid) + " 的 " + count + " 条记录（不含链接或令牌）。";
                    Invalidate();
                }
                catch (Exception ex) { ModernMessageBox.Show(this, ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        private void ExportAllDialog()
        {
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "导出全部账号抽卡档案";
                dialog.Filter = "抽卡档案 JSON (*.json)|*.json";
                dialog.FileName = "wuwa-gacha-all-" + DateTime.Now.ToString("yyyyMMdd") + ".json";
                dialog.OverwritePrompt = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    int count = _service.ExportAll(dialog.FileName);
                    _statusError = false; _statusMessage = "已导出全部账号，共 " + count + " 条记录。请妥善保管备份文件（其中含 UID）。";
                    Invalidate();
                }
                catch (Exception ex) { ModernMessageBox.Show(this, ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        private void SetWorkerStatus(string text)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(delegate { _statusMessage = text; _statusError = false; Invalidate(); })); } catch { }
        }

        private void StartBackgroundSync(bool fromLogs, string link)
        {
            if (_busy) return;
            _busy = true;
            _statusError = false;
            _statusMessage = fromLogs ? "正在读取并解密游戏日志…" : "正在准备同步链接…";
            Cursor = Cursors.WaitCursor;
            Invalidate();
            Thread worker = new Thread(delegate()
            {
                try
                {
                    GachaSyncResult result = fromLogs
                        ? _service.SyncLatestFromGameLogs(SetWorkerStatus, delegate(int pool, int total) { SetWorkerStatus("正在同步 " + GachaPoolProgress(pool) + " · " + pool + " / " + total); })
                        : _service.SyncFromUrl(link, delegate(int pool, int total) { SetWorkerStatus("正在从官方接口同步 " + GachaPools.DisplayName(pool) + " · " + pool + " / " + total); });
                    if (IsDisposed) return;
                    BeginInvoke(new Action(delegate { OnSyncSuccess(result); }));
                }
                catch (Exception ex)
                {
                    if (IsDisposed) return;
                    try { BeginInvoke(new Action(delegate { OnSyncFailed(ex); })); } catch { }
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private static string GachaPoolProgress(int pool) { return GachaPools.DisplayName(pool); }

        private void OnSyncSuccess(GachaSyncResult result)
        {
            _busy = false;
            _selectedUid = result.Uid;
            Cursor = Cursors.Default;
            _statusError = result.Partial;
            _statusMessage = (_selectedUid == null ? "" : GachaRules.MaskUid(result.Uid) + "：") + "官方返回 " + result.Received + " 条，新增 " + result.Added + " 条，档案共 " + result.Total + " 条" + (result.Partial ? "（部分卡池失败）" : "。");
            ReloadArchive();
            _statusMessage = GachaRules.MaskUid(result.Uid) + "：官方返回 " + result.Received + " 条，新增 " + result.Added + " 条，档案共 " + result.Total + " 条" + (result.Partial ? "（部分卡池失败）" : "。");
            Invalidate();
            string text = "同步完成\n\n账号：" + GachaRules.RegionName(result.Region) + " " + GachaRules.MaskUid(result.Uid) +
                "\n官方本次返回：" + result.Received + " 条\n新增：" + result.Added + " 条\n档案现有：" + result.Total + " 条" +
                (result.Partial ? "\n\n部分卡池未成功（已保留成功获取的数据）：\n" + String.Join("\n", result.Warnings.Take(4).ToArray()) : "\n\n全部 13 个卡池请求成功，已更新完整同步时间。");
            ModernMessageBox.Show(this, text, "抽卡同步完成", MessageBoxButtons.OK, result.Partial ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            TryAutoSyncWebDav(result.Added);
        }

        /// <summary>
        /// When the user enabled auto-sync in the WebDAV panel, push the freshly
        /// updated archive to the cloud in the background. Runs on a worker thread
        /// and only touches UI via BeginInvoke; failures never disturb the local
        /// sync result the user just saw.
        /// </summary>
        private void TryAutoSyncWebDav(int newRecords)
        {
            WebDavSettings settings;
            try { settings = WebDavSettingsStore.Load(_service.Store.RootDir); }
            catch { return; }
            if (settings == null || !settings.ShouldAutoSync(newRecords)) return;

            Thread worker = new Thread(delegate()
            {
                WebDavSyncResult syncResult;
                try
                {
                    WebDavGachaSync sync = new WebDavGachaSync(settings, new HttpWebDavTransport(), _service, null, 0);
                    syncResult = sync.Sync();
                    if (syncResult.Success)
                    {
                        WebDavSettings latest = WebDavSettingsStore.Load(_service.Store.RootDir);
                        latest.LastSyncAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
                        WebDavSettingsStore.Save(_service.Store.RootDir, latest);
                    }
                }
                catch (Exception ex)
                {
                    syncResult = new WebDavSyncResult();
                    syncResult.Message = ex.Message;
                }
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        if (syncResult.Success)
                        {
                            _statusError = false;
                            _statusMessage = "已自动同步到 WebDAV（" + syncResult.AccountsPushed + " 个账号）。";
                        }
                        else
                        {
                            _statusError = true;
                            _statusMessage = "自动同步 WebDAV 失败：" + syncResult.Message;
                        }
                        Invalidate();
                    }));
                }
                catch { }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void OnSyncFailed(Exception ex)
        {
            _busy = false;
            Cursor = Cursors.Default;
            _statusError = true;
            _statusMessage = "同步失败：" + ex.Message.Replace("\r", " ").Replace("\n", " ");
            Invalidate();
            ModernMessageBox.Show(this, ex.Message + "\n\n本地已有抽卡档案未被改动。", "抽卡同步未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public static void PreviewEmpty(string path)
        {
            using (GachaForm form = new GachaForm())
            {
                form._archive = new GachaArchive();
                form._archiveError = null;
                form._statusMessage = "抽卡档案仅保存在本机，可随时导出 JSON 备份。";
                form._scale = 1f;
                form.SaveBitmap(path);
            }
        }

        public static void PreviewMock(string path, string archivePath)
        {
            using (GachaForm form = new GachaForm())
            {
                GachaArchiveStore store = new GachaArchiveStore(archivePath);
                form._archive = store.Load();
                form._selectedUid = form._archive.Accounts.OrderByDescending(a => a.Records.Count).First().Uid;
                form._scale = 1f;
                form._statusMessage = "示例数据预览 · 未写入本机真实抽卡档案";
                form.SaveBitmap(path);
            }
        }

        private void SaveBitmap(string path)
        {
            using (Bitmap bitmap = new Bitmap((int)BaseW, (int)BaseH, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Palette.BgBottom);
                    Render(g);
                }
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
}
