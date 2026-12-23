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
        // Keep these exactly aligned with the main selector window (1280 × 760 design pixels, DPI-scaled).
        private const float BaseW = 1280f;
        private const float BaseH = 760f;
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
        private static readonly Font SubTitle = Make("Microsoft YaHei UI", 17f, FontStyle.Bold);
        private static readonly Font BigNumber = Make("Microsoft YaHei UI", 22f, FontStyle.Bold);
        private static readonly Font RankFont = Make("Microsoft YaHei UI", 25f, FontStyle.Bold);
        private static readonly Font SmallBold = Make("Microsoft YaHei UI", 13f, FontStyle.Bold);
        private static readonly Font Micro = Make("Microsoft YaHei UI", 10f, FontStyle.Regular);
        private static readonly Font MicroBold = Make("Microsoft YaHei UI", 10f, FontStyle.Bold);

        private readonly GachaService _service;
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
        private int _galleryFilter;
        private int _historyFilter;
        private int _galleryPage;
        private int _historyPage;
        private int _hoverGalleryChip = -1;
        private int _hoverHistoryTab = -1;
        private const int GalleryColumns = 5;
        private const int GalleryRows = 2;
        private const int HistoryRows = 3;
        private static readonly RectangleF HeroRect = new RectangleF(40f, 148f, 500f, 168f);
        private static readonly RectangleF SummaryStatsRect = new RectangleF(552f, 148f, 350f, 168f);
        private static readonly RectangleF PoolRect = new RectangleF(914f, 148f, 326f, 168f);
        private static readonly RectangleF GalleryRect = new RectangleF(40f, 328f, 630f, 294f);
        private static readonly RectangleF HistoryRect = new RectangleF(684f, 328f, 556f, 294f);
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
            int[] widths = { 200, 175, 132, 152, 132, 102, 235 };
            _actionRects = new RectangleF[widths.Length];
            float x = 40f;
            for (int i = 0; i < widths.Length; i++)
            {
                _actionRects[i] = new RectangleF(x, 642f, widths[i], 54f);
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
                _galleryPage = 0;
                _historyPage = 0;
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
                _tabRects.Add(new RectangleF(x, 98f, width, 36f));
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
            Draw.FillGlow(g, 1180f, 70f, 430f, Gold, 29);
            Draw.FillGlow(g, 80f, 690f, 450f, Palette.GlA, 19);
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
            using (LinearGradientBrush line = new LinearGradientBrush(new RectangleF(40f, 86f, 1200f, 1f), Color.FromArgb(64, 116, 126, 159), Color.FromArgb(8, 116, 126, 159), 0f))
                g.FillRectangle(line, 40f, 86f, 1200f, 1f);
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
            RectangleF card = new RectangleF(40f, 100f, 1200f, 522f);
            Draw.FillRounded(g, card, 25f, Color.FromArgb(25, 24, 35));
            Draw.StrokeRounded(g, card, 25f, Palette.Alpha(Palette.Danger, 120), 1.3f);
            Draw.Text(g, "抽卡档案需要处理", CardTitle, Palette.Danger, 82f, 150f);
            Draw.Text(g, _archiveError, Body, Palette.TextSoft, 84f, 215f);
            Draw.Text(g, "已有档案不会被覆盖。请先打开「档案目录」，备份 gacha-data.json 与 backups 文件夹。", Body, Palette.TextSoft, 84f, 265f);
            Draw.Text(g, "可从 backups 中挑选最近的正常备份改名为 gacha-data.json 后重开本窗口；如需协助请保留原文件。", Small, Palette.Muted, 84f, 305f);
        }

        private void DrawEmpty(Graphics g)
        {
            RectangleF card = new RectangleF(40f, 100f, 1200f, 522f);
            using (GraphicsPath path = Draw.RoundRect(card, 25f))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(card, Color.FromArgb(23, 30, 49), Color.FromArgb(14, 20, 36), 100f))
                    g.FillPath(fill, path);
                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                Draw.FillGlow(g, 1090f, 340f, 250f, Gold, 32);
                Draw.FillGlow(g, 1180f, 470f, 190f, Palette.GlA, 18);
                DrawArchiveEmblem(g, 1082f, 352f);
                g.Restore(state);
                using (LinearGradientBrush border = new LinearGradientBrush(card, Palette.Alpha(Gold, 108), Palette.Alpha(Palette.GlA, 72), 20f))
                using (Pen pen = new Pen(border, 1.25f)) g.DrawPath(pen, path);
            }
            Draw.Text(g, "L O C A L   ·   P E R M A N E N T   ·   P R I V A T E", Tiny, Gold, 84f, 138f);
            Draw.Text(g, "把每一次唤取，留在本机。", CardTitle, Palette.Text, 82f, 178f);
            Draw.Text(g, "官方记录会滚动过期；保存到这里的记录由你掌握。", Body, Palette.TextSoft, 84f, 234f);
            DrawStep(g, 84f, 306f, "01", "在游戏内打开「唤取 → 唤取记录」，让日志写入最新链接。");
            DrawStep(g, 84f, 360f, "02", "回到这里点击「扫描日志并同步」，13 个卡池的结果自动去重归档。");
            DrawStep(g, 84f, 414f, "03", "随时导出 JSON 备份；重装、换电脑或迁移后导入即可恢复。");
            using (LinearGradientBrush line = new LinearGradientBrush(new RectangleF(84f, 472f, 700f, 1f), Color.FromArgb(70, Gold), Color.FromArgb(0, Gold), 0f))
                g.FillRectangle(line, 84f, 472f, 700f, 1f);
            Draw.Text(g, "官方接口通常只保留近期约 6 个月；同步到本机后，旧记录会一直保留。", Small, Palette.TextSoft, 84f, 492f);
            Draw.Text(g, "档案只保存 UID、卡池与抽卡结果，不保存抽卡链接、临时令牌或账号密码。", Small, Palette.Muted, 84f, 522f);
            Draw.Text(g, "已使用 ww-manager / wuwa-gacha-tool / WaveTools？点「导入 JSON」即可合并历史。", Small, Palette.Muted, 84f, 552f);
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
            Draw.TextRight(g, "多账号按 UID 分库保存，互不混合", Tiny, Palette.Muted, BaseW - 40f, 112f);
            GachaAccount account = _archive.Find(_selectedUid ?? "");
            if (account == null) return;
            GachaInsights insights = GachaInsights.Compute(account);
            DrawHero(g, HeroRect, account, insights);
            DrawSummaryStats(g, SummaryStatsRect, insights);
            DrawPoolPanel(g, PoolRect, insights.Basic);
            DrawGallery(g, GalleryRect, insights);
            DrawHistory(g, HistoryRect, insights);
        }

        private static float TextWidth(Graphics g, string text, Font font)
        {
            if (String.IsNullOrEmpty(text)) return 0f;
            return g.MeasureString(text, font, 10000, StringFormat.GenericTypographic).Width;
        }

        private static string FitText(Graphics g, string text, Font font, float maxWidth)
        {
            if (String.IsNullOrEmpty(text) || maxWidth <= 0f) return "";
            if (TextWidth(g, text, font) <= maxWidth) return text;
            string value = text;
            while (value.Length > 1 && TextWidth(g, value + "…", font) > maxWidth)
                value = value.Substring(0, value.Length - 1);
            return value + "…";
        }

        private static RectangleF FitRect(RectangleF bounds, float aspect)
        {
            if (aspect <= 0f) return bounds;
            float w = bounds.Width, h = bounds.Height;
            if (w / h > aspect) w = h * aspect; else h = w / aspect;
            return new RectangleF(bounds.X + (bounds.Width - w) / 2f, bounds.Y + (bounds.Height - h) / 2f, w, h);
        }

        private void DrawCardBase(Graphics g, RectangleF r, Color accent, int glowAlpha)
        {
            using (GraphicsPath path = Draw.RoundRect(r, 21f))
            using (LinearGradientBrush fill = new LinearGradientBrush(r, Color.FromArgb(22, 30, 50), Color.FromArgb(12, 18, 34), 118f))
                g.FillPath(fill, path);
            GraphicsState state = g.Save();
            using (GraphicsPath clip = Draw.RoundRect(r, 21f)) g.SetClip(clip, CombineMode.Intersect);
            Draw.FillGlow(g, r.Right - 70f, r.Y + 20f, 160f, accent, glowAlpha);
            Draw.FillGlow(g, r.X + 30f, r.Bottom - 10f, 150f, accent, Math.Max(6, glowAlpha / 2));
            g.Restore(state);
            Draw.StrokeRounded(g, r, 21f, Color.FromArgb(38, 49, 75), 1.05f);
        }

        private float DrawTag(Graphics g, float x, float y, string text, Color color)
        {
            float w = TextWidth(g, text, Tiny) + 18f;
            RectangleF r = new RectangleF(x, y, w, 23f);
            Draw.FillRounded(g, r, 11.5f, Palette.Alpha(color, 24));
            Draw.StrokeRounded(g, r, 11.5f, Palette.Alpha(color, 95), 1f);
            Draw.TextCenter(g, text, Tiny, color, new RectangleF(x, y - 0.5f, w, 23f));
            return x + w + 6f;
        }

        private void DrawArtworkTile(Graphics g, RectangleF tile, string name, string resourceType, float radius, bool weapon, float inset)
        {
            using (GraphicsPath path = Draw.RoundRect(tile, radius))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(tile, Color.FromArgb(76, 43, 45), Color.FromArgb(24, 23, 39), 118f))
                    g.FillPath(fill, path);
                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                Draw.FillGlow(g, tile.X + tile.Width * 0.5f, tile.Y + tile.Height * 0.78f, tile.Width * 0.85f, weapon ? Palette.GlA : Gold, 26);
                Bitmap art = GachaIcons.Get(name, resourceType);
                if (art != null)
                {
                    float pad = Math.Min(inset, Math.Min(tile.Width, tile.Height) * 0.2f);
                    RectangleF bounds = new RectangleF(tile.X + pad, tile.Y + pad, Math.Max(1f, tile.Width - pad * 2f), Math.Max(1f, tile.Height - pad * 2f));
                    float aspect = art.Width / (float)art.Height;
                    RectangleF dest = FitRect(bounds, aspect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(art, dest);
                }
                else
                {
                    Draw.TextCenter(g, "?", BigNumber, Palette.Alpha(Palette.TextSoft, 155), tile);
                }
                g.Restore(state);
            }
            Draw.StrokeRounded(g, tile, radius, weapon ? Palette.Alpha(Palette.GlA, 105) : Palette.Alpha(Gold, 140), 1.1f);
        }

        private void DrawHero(Graphics g, RectangleF r, GachaAccount account, GachaInsights ins)
        {
            DrawCardBase(g, r, Gold, 18);
            Draw.FillRounded(g, new RectangleF(r.X + 22f, r.Y + 17f, 3.5f, 15f), 1.7f, Gold);
            Draw.Text(g, "抽卡总结", SubTitle, Palette.Text, r.X + 33f, r.Y + 13f);
            Draw.Text(g, GachaRules.RegionName(account.Region) + " · UID " + GachaRules.MaskUid(account.Uid), Micro, Palette.Muted, r.X + 112f, r.Y + 20f);
            Draw.Text(g, FitText(g, ins.RankTitle, RankFont, 300f), RankFont, GoldBright, r.X + 22f, r.Y + 39f);
            string basic = "总抽数 " + ins.Basic.TotalPulls.ToString("N0") + "  ·  五星 " + ins.Basic.FiveStars + "  ·  出率 " +
                (ins.Basic.TotalPulls == 0 ? "—" : ins.Basic.FiveStarPercent.ToString("0.00") + "%");
            Draw.Text(g, FitText(g, basic, Tiny, 304f), Tiny, Palette.TextSoft, r.X + 23f, r.Y + 75f);
            if (ins.FiveStarPulls.Count > 0)
            {
                float px = r.X + 22f, py = r.Y + 98f;
                px = DrawTag(g, px, py, "最欧 " + ins.MinPity + " 抽", GoldBright);
                px = DrawTag(g, px, py, "最非 " + ins.MaxPity + " 抽", Palette.Amber);
                string rateLabel = ins.UpRatePercent >= 0 ? "小保底不歪 " + Math.Round(ins.UpRatePercent).ToString("0") + "%" : "小保底不歪 —";
                DrawTag(g, px, py, rateLabel, Teal);
            }
            else Draw.Text(g, "还没有五星记录，出金后展示欧皇评价。", Tiny, Palette.Muted, r.X + 22f, r.Y + 101f);
            string avg = ins.FiveStarPulls.Count == 0 ? "—" : ins.AveragePity.ToString("0.0") + " 抽";
            Draw.Text(g, "平均出金 " + avg + "  ·  四星 " + ins.Basic.FourStars, Tiny, Palette.Muted, r.X + 22f, r.Y + 138f);

            RectangleF tile = new RectangleF(r.Right - 22f - 86f, r.Y + 13f, 86f, 104f);
            string latestName = ins.Latest != null ? ins.Latest.Record.Name : "";
            string latestType = ins.Latest != null ? ins.Latest.Record.ResourceType : "";
            bool weapon = ins.Latest != null && ins.Latest.IsWeapon;
            DrawArtworkTile(g, tile, latestName, latestType, 16f, weapon, weapon ? 3f : 4f);
            if (ins.Latest != null)
                Draw.TextCenter(g, FitText(g, latestName, SmallBold, tile.Width + 12f), SmallBold, GoldBright, new RectangleF(tile.X - 10f, tile.Bottom + 4f, tile.Width + 20f, 18f));
            else
                Draw.TextCenter(g, "暂无五星", Tiny, Palette.Muted, new RectangleF(tile.X, tile.Bottom + 4f, tile.Width, 18f));
            if (ins.LatestPoolId > 0)
            {
                string poolLabel = GachaPools.DisplayName(ins.LatestPoolId).Replace("唤取", "");
                string padText = poolLabel + " 已垫 " + ins.LatestPity + " 抽";
                Color padColor = ins.LatestPity >= 65 ? Palette.Danger : (ins.LatestPity >= 50 ? Palette.Amber : GoldBright);
                RectangleF padRect = new RectangleF(tile.X - 16f, tile.Bottom + 23f, tile.Width + 32f, 15f);
                Draw.TextCenter(g, FitText(g, padText, Tiny, padRect.Width), Tiny, padColor, padRect);
            }
        }

        private void DrawSummaryStats(Graphics g, RectangleF r, GachaInsights ins)
        {
            DrawCardBase(g, r, Teal, 14);
            float pad = 16f, gap = 10f;
            float tw = (r.Width - pad * 2f - gap) / 2f;
            float th = (r.Height - pad * 2f - gap) / 2f;
            string upRate = ins.UpRatePercent >= 0 ? Math.Round(ins.UpRatePercent).ToString("0") + "%" : "—";
            DrawMetricTile(g, new RectangleF(r.X + pad, r.Y + pad, tw, th), "小保底不歪", upRate, Teal, "50/50 胜率");
            DrawMetricTile(g, new RectangleF(r.X + pad + tw + gap, r.Y + pad, tw, th), "五星数", ins.Basic.FiveStars.ToString("N0"), GoldBright, "角色 " + ins.OwnedCharacters + " · 武器 " + ins.OwnedWeapons + " 种");
            DrawMetricTile(g, new RectangleF(r.X + pad, r.Y + pad + th + gap, tw, th), "每UP角色需", ins.AverageUpCharacterPulls >= 0 ? ins.AverageUpCharacterPulls.ToString("0.0") + " 抽" : "—", GoldBright, "活动角色 UP");
            DrawMetricTile(g, new RectangleF(r.X + pad + tw + gap, r.Y + pad + th + gap, tw, th), "每UP武器需", ins.AverageUpWeaponPulls >= 0 ? ins.AverageUpWeaponPulls.ToString("0.0") + " 抽" : "—", Violet, "活动武器 UP");
        }

        private void DrawMetricTile(Graphics g, RectangleF r, string label, string value, Color color, string sub)
        {
            Draw.FillRounded(g, r, 14f, Color.FromArgb(20, 28, 47));
            Draw.StrokeRounded(g, r, 14f, Color.FromArgb(37, 48, 72), 1f);
            Draw.FillRounded(g, new RectangleF(r.X + 11f, r.Y + 10f, 3f, 12f), 1.5f, Palette.Alpha(color, 220));
            Draw.Text(g, label, Tiny, Palette.Muted, r.X + 19f, r.Y + 7f);
            Draw.Text(g, FitText(g, value, BigNumber, r.Width - 22f), BigNumber, color, r.X + 12f, r.Y + 20f);
            Draw.Text(g, FitText(g, sub, Micro, r.Width - 24f), Micro, Palette.Muted, r.X + 12f, r.Y + 47f);
        }

        private void DrawPoolPanel(Graphics g, RectangleF r, GachaAccountStats stats)
        {
            DrawCardBase(g, r, Palette.GlA, 14);
            Draw.Text(g, "卡池分布", SubTitle, Palette.Text, r.X + 22f, r.Y + 12f);
            Draw.TextRight(g, stats.TotalPulls.ToString("N0") + " 抽", Tiny, Palette.Muted, r.Right - 22f, r.Y + 19f);
            List<KeyValuePair<int, int>> pools = stats.ByPool.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(6).ToList();
            if (pools.Count == 0)
            {
                Draw.Text(g, "还没有抽卡记录", Small, Palette.Muted, r.X + 22f, r.Y + 68f);
                return;
            }
            int max = pools.Max(p => p.Value);
            for (int i = 0; i < pools.Count; i++)
            {
                float y = r.Y + 40f + i * 19f;
                Color tint = i == 0 ? Gold : (i == 1 ? Palette.GlA : (i == 2 ? Violet : Color.FromArgb(129, 163, 222)));
                Draw.Text(g, FitText(g, GachaPools.DisplayName(pools[i].Key), Micro, 82f), Micro, Palette.TextSoft, r.X + 22f, y + 1f);
                RectangleF back = new RectangleF(r.X + 112f, y + 6f, 136f, 6f);
                Draw.FillRounded(g, back, 3f, Color.FromArgb(30, 41, 63));
                float w = Math.Max(5f, 136f * pools[i].Value / (float)Math.Max(1, max));
                Draw.FillRounded(g, new RectangleF(back.X, back.Y, w, 6f), 3f, Palette.Alpha(tint, 230));
                Draw.TextRight(g, pools[i].Value.ToString("N0"), Micro, Palette.Text, r.Right - 22f, y - 1f);
            }
        }

        private static List<GachaOwnedFiveStar> GalleryItems(GachaInsights ins, int filter)
        {
            if (filter == 1) return ins.Owned.Where(o => !o.IsWeapon).ToList();
            if (filter == 2) return ins.Owned.Where(o => o.IsWeapon).ToList();
            return ins.Owned.ToList();
        }

        private static List<GachaFiveStarPull> HistoryItems(GachaInsights ins, int filter)
        {
            IEnumerable<GachaFiveStarPull> query = ins.FiveStarPulls;
            if (filter != GachaInsights.CategoryAll) query = query.Where(p => p.Category == filter);
            return query.OrderByDescending(p => p.Record.Time, StringComparer.Ordinal)
                .ThenByDescending(p => p.PoolId).ThenByDescending(p => p.Record.ResourceId)
                .ThenByDescending(p => p.Record.Occurrence).ToList();
        }

        private RectangleF[] GalleryChipRects()
        {
            float[] widths = { 48f, 48f, 48f };
            float gap = 6f, total = 48f * 3f + gap * 2f;
            float x = GalleryRect.Right - 22f - total;
            float y = GalleryRect.Y + 14f;
            RectangleF[] rects = new RectangleF[3];
            for (int i = 0; i < 3; i++) { rects[i] = new RectangleF(x, y, widths[i], 25f); x += widths[i] + gap; }
            return rects;
        }

        private RectangleF[] HistoryTabRects()
        {
            string[] labels = { "全部", "角色活动", "武器活动", "常驻", "其他" };
            float[] widths = { 46f, 78f, 78f, 46f, 46f };
            float gap = 6f, x = HistoryRect.X + 22f, y = HistoryRect.Y + 39f;
            RectangleF[] rects = new RectangleF[labels.Length];
            for (int i = 0; i < labels.Length; i++) { rects[i] = new RectangleF(x, y, widths[i], 26f); x += widths[i] + gap; }
            return rects;
        }

        private void DrawFilterChip(Graphics g, RectangleF r, string text, bool selected, bool hover)
        {
            Color fill = selected ? Palette.Alpha(Gold, 40) : (hover ? Color.FromArgb(27, 37, 59) : Color.FromArgb(19, 26, 44));
            Draw.FillRounded(g, r, r.Height / 2f, fill);
            Draw.StrokeRounded(g, r, r.Height / 2f, selected ? Palette.Alpha(Gold, 175) : (hover ? Palette.Alpha(Gold, 100) : Color.FromArgb(43, 55, 81)), 1f);
            Draw.TextCenter(g, text, Chip, selected ? GoldBright : (hover ? Palette.Text : Palette.TextSoft), r);
        }

        private void DrawGallery(Graphics g, RectangleF r, GachaInsights ins)
        {
            DrawCardBase(g, r, Gold, 16);
            Draw.Text(g, "五星收获", SubTitle, Palette.Text, r.X + 22f, r.Y + 12f);
            Draw.Text(g, "角色 " + ins.OwnedCharacters + " 种 · 武器 " + ins.OwnedWeapons + " 种", Tiny, Palette.Muted, r.X + 112f, r.Y + 19f);
            string[] chipLabels = { "全部", "角色", "武器" };
            RectangleF[] chips = GalleryChipRects();
            for (int i = 0; i < chips.Length; i++)
                DrawFilterChip(g, chips[i], chipLabels[i], _galleryFilter == i, _hoverGalleryChip == i);

            List<GachaOwnedFiveStar> items = GalleryItems(ins, _galleryFilter);
            int perPage = GalleryColumns * GalleryRows;
            int pages = Math.Max(1, (items.Count + perPage - 1) / perPage);
            if (_galleryPage >= pages) _galleryPage = pages - 1;
            if (items.Count == 0)
            {
                Draw.TextCenter(g, "该分类还没有五星记录", Body, Palette.Muted, new RectangleF(r.X + 22f, r.Y + 100f, r.Width - 44f, 60f));
                return;
            }
            float left = r.X + 22f, top = r.Y + 48f, gapX = 9f, gapY = 8f;
            float cellW = (r.Width - 44f - gapX * (GalleryColumns - 1)) / GalleryColumns;
            float cellH = (r.Height - 48f - 14f - gapY * (GalleryRows - 1)) / GalleryRows;
            int start = _galleryPage * perPage;
            for (int slot = 0; slot < perPage; slot++)
            {
                int index = start + slot;
                if (index >= items.Count) break;
                GachaOwnedFiveStar item = items[index];
                int col = slot % GalleryColumns, row = slot / GalleryColumns;
                RectangleF cell = new RectangleF(left + col * (cellW + gapX), top + row * (cellH + gapY), cellW, cellH);
                RectangleF tile = new RectangleF(cell.X + (cell.Width - 70f) / 2f, cell.Y + 3f, 70f, 84f);
                DrawArtworkTile(g, tile, item.Name, item.ResourceType, 14f, item.IsWeapon, item.IsWeapon ? 3f : 4f);
                string badge = "×" + item.Count;
                float bw = Math.Max(24f, TextWidth(g, badge, MicroBold) + 14f);
                RectangleF br = new RectangleF(tile.Right - bw + 5f, tile.Y + 4f, bw, 17f);
                Draw.FillRounded(g, br, 8.5f, Color.FromArgb(205, 9, 13, 24));
                Draw.StrokeRounded(g, br, 8.5f, Palette.Alpha(Gold, 120), 1f);
                Draw.TextCenter(g, badge, MicroBold, GoldBright, new RectangleF(br.X, br.Y - 0.5f, br.Width, br.Height));
                Draw.TextCenter(g, FitText(g, item.Name, Small, cell.Width), Small, Palette.Text, new RectangleF(cell.X, tile.Bottom + 5f, cell.Width, 17f));
            }
            if (pages > 1)
                Draw.TextRight(g, "第 " + (_galleryPage + 1) + " / " + pages + " 页 · 滚轮翻页", Micro, Palette.Muted, r.Right - 22f, r.Bottom - 17f);
        }

        private void DrawHistory(Graphics g, RectangleF r, GachaInsights ins)
        {
            DrawCardBase(g, r, Palette.GlA, 14);
            Draw.Text(g, "出金记录", SubTitle, Palette.Text, r.X + 22f, r.Y + 12f);
            Draw.Text(g, "按卡池独立计算垫抽", Tiny, Palette.Muted, r.X + 112f, r.Y + 19f);
            string[] labels = { "全部", "角色活动", "武器活动", "常驻", "其他" };
            RectangleF[] tabs = HistoryTabRects();
            for (int i = 0; i < tabs.Length; i++)
                DrawFilterChip(g, tabs[i], labels[i], _historyFilter == i, _hoverHistoryTab == i);
            float top = r.Y + 76f, rowH = 50f;
            GachaPoolPad pad = ins.PadForCategory(_historyFilter);
            if (pad != null)
            {
                DrawPadRow(g, r, r.Y + 74f, pad);
                using (Pen sep = new Pen(Color.FromArgb(24, 62, 75, 102), 1f))
                    g.DrawLine(sep, r.X + 22f, r.Y + 120f, r.Right - 22f, r.Y + 120f);
                top = r.Y + 122f;
            }
            List<GachaFiveStarPull> pulls = HistoryItems(ins, _historyFilter);
            int pages = Math.Max(1, (pulls.Count + HistoryRows - 1) / HistoryRows);
            if (_historyPage >= pages) _historyPage = pages - 1;
            if (pulls.Count == 0)
            {
                Draw.TextCenter(g, "该分类还没有五星出金记录", Body, Palette.Muted, new RectangleF(r.X + 22f, top + 18f, r.Width - 44f, 60f));
                return;
            }
            int start = _historyPage * HistoryRows;
            for (int row = 0; row < HistoryRows; row++)
            {
                int index = start + row;
                if (index >= pulls.Count) break;
                float y = top + row * rowH;
                DrawHistoryRow(g, r, y, pulls[index]);
                if (row < HistoryRows - 1 && index + 1 < pulls.Count)
                    using (Pen sep = new Pen(Color.FromArgb(24, 62, 75, 102), 1f))
                        g.DrawLine(sep, r.X + 22f, y + rowH - 3f, r.Right - 22f, y + rowH - 3f);
            }
            if (pages > 1)
                Draw.TextRight(g, "第 " + (_historyPage + 1) + " / " + pages + " 页 · 滚轮翻页", Micro, Palette.Muted, r.Right - 22f, r.Bottom - 17f);
        }

        private void DrawPadRow(Graphics g, RectangleF card, float y, GachaPoolPad pad)
        {
            RectangleF tile = new RectangleF(card.X + 22f, y + 2f, 40f, 40f);
            using (GraphicsPath path = Draw.RoundRect(tile, 10f))
            using (LinearGradientBrush fill = new LinearGradientBrush(tile, Color.FromArgb(141, 101, 74), Color.FromArgb(84, 60, 50), 118f))
                g.FillPath(fill, path);
            Draw.StrokeRounded(g, tile, 10f, Palette.Alpha(Gold, 130), 1.1f);
            Draw.TextCenter(g, "?", BodyBold, Color.FromArgb(235, 215, 196), new RectangleF(tile.X, tile.Y - 1f, tile.Width, tile.Height));

            float nameX = card.X + 70f;
            float rightLimit = card.Right - 22f;
            string poolName = GachaPools.DisplayName(pad.PoolId).Replace("唤取", "");
            float nameW = Math.Max(42f, TextWidth(g, poolName, Micro));
            float barMax = Math.Max(120f, rightLimit - nameX - nameW - 12f);
            string label = "已垫 " + pad.Pulls + " 抽";
            float textW = TextWidth(g, label, SmallBold);
            float barW = Math.Min(barMax, Math.Max(textW + 30f, barMax * Math.Min(80, pad.Pulls) / 80f));
            RectangleF bar = new RectangleF(nameX, y + 9f, barW, 26f);
            using (GraphicsPath path = Draw.RoundRect(bar, 8f))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(bar, Color.FromArgb(89, 220, 122), Color.FromArgb(47, 175, 84), 90f))
                    g.FillPath(fill, path);
                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                using (Pen stripe = new Pen(Color.FromArgb(26, 255, 255, 255), 7f))
                {
                    for (float sx = bar.X - bar.Height; sx < bar.Right + bar.Height; sx += 16f)
                        g.DrawLine(stripe, sx, bar.Bottom, sx + bar.Height, bar.Y);
                }
                g.Restore(state);
                using (Pen border = new Pen(Palette.Alpha(Color.FromArgb(190, 255, 220), 95), 1f))
                    g.DrawPath(border, path);
            }
            Draw.TextCenter(g, label, SmallBold, Color.FromArgb(10, 38, 20), bar);
            Draw.Text(g, poolName, Micro, Palette.Muted, bar.Right + 10f, y + 15f);
        }

        private void DrawHistoryRow(Graphics g, RectangleF card, float y, GachaFiveStarPull pull)
        {
            Color pityColor = pull.Pity <= 50 ? Palette.Success : (pull.Pity <= 68 ? GoldBright : Palette.Danger);
            RectangleF tile = new RectangleF(card.X + 22f, y + 2f, 40f, 40f);
            DrawArtworkTile(g, tile, pull.Record.Name, pull.Record.ResourceType, 10f, pull.IsWeapon, pull.IsWeapon ? 2.5f : 1.5f);
            float nameX = card.X + 70f;
            float rightLimit = card.Right - 22f;
            float nameMax = rightLimit - 64f - nameX - (pull.IsLoss || pull.IsUp ? 32f : 0f);
            string name = FitText(g, pull.Record.Name, SmallBold, Math.Max(40f, nameMax));
            Draw.Text(g, name, SmallBold, Palette.Text, nameX, y);
            if (pull.IsLoss || pull.IsUp)
            {
                string tag = pull.IsLoss ? "歪" : "UP";
                Color tagColor = pull.IsLoss ? Palette.Danger : GoldBright;
                float tw = Math.Max(22f, TextWidth(g, tag, MicroBold) + 12f);
                RectangleF tr = new RectangleF(nameX + TextWidth(g, name, SmallBold) + 6f, y + 2f, tw, 16f);
                Draw.FillRounded(g, tr, 8f, Palette.Alpha(tagColor, 32));
                Draw.StrokeRounded(g, tr, 8f, Palette.Alpha(tagColor, 120), 1f);
                Draw.TextCenter(g, tag, MicroBold, tagColor, new RectangleF(tr.X, tr.Y - 0.5f, tr.Width, tr.Height));
            }
            string date = pull.Record.Time.Length >= 10 ? pull.Record.Time.Substring(0, 10) : pull.Record.Time;
            string sub = GachaPools.DisplayName(pull.PoolId) + " · " + date;
            Draw.Text(g, FitText(g, sub, Micro, rightLimit - 62f - nameX), Micro, Palette.Muted, nameX, y + 19f);
            Draw.TextRight(g, pull.Pity + " 抽", SmallBold, pityColor, rightLimit, y + 1f);
            RectangleF track = new RectangleF(nameX, y + 37f, rightLimit - nameX, 5f);
            Draw.FillRounded(g, track, 2.5f, Color.FromArgb(29, 39, 60));
            float ratio = Math.Max(0.03f, Math.Min(1f, pull.Pity / 80f));
            Draw.FillRounded(g, new RectangleF(track.X, track.Y, track.Width * ratio, track.Height), 2.5f, Palette.Alpha(pityColor, 230));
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
            while (shown.Length > 4 && g.MeasureString(shown, Small, 2000, StringFormat.GenericTypographic).Width > 840f)
                shown = shown.Substring(0, shown.Length - 2);
            if (shown != _statusMessage) shown += "…";
            Draw.Text(g, shown, Small, c, 42f, 718f);
            Draw.TextRight(g, "仅本机保存  ·  不保存链接或令牌  ·  自动备份最近 15 份", Tiny, Palette.Muted, BaseW - 40f, 720f);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = DesignPoint(e.Location);
            _hoverClose = _closeRect.Contains(p);
            int oldAction = _hoverAction, oldTab = _hoverTab, oldGallery = _hoverGalleryChip, oldHistory = _hoverHistoryTab;
            _hoverAction = -1;
            _hoverTab = -1;
            _hoverGalleryChip = -1;
            _hoverHistoryTab = -1;
            for (int i = 0; i < _actionRects.Length; i++)
                if (_actionRects[i].Contains(p) && ActionEnabled(_actions[i])) { _hoverAction = i; break; }
            bool hasDashboard = _archiveError == null && _archive.Accounts.Count > 0;
            if (_hoverAction < 0 && hasDashboard && !_hoverClose)
            {
                RectangleF[] chips = GalleryChipRects();
                for (int i = 0; i < chips.Length; i++) if (chips[i].Contains(p)) { _hoverGalleryChip = i; break; }
                if (_hoverGalleryChip < 0)
                {
                    RectangleF[] historyTabs = HistoryTabRects();
                    for (int i = 0; i < historyTabs.Length; i++) if (historyTabs[i].Contains(p)) { _hoverHistoryTab = i; break; }
                }
            }
            if (_hoverAction < 0 && _hoverGalleryChip < 0 && _hoverHistoryTab < 0)
            {
                RectangleF[] tabs = TabRects();
                for (int i = 0; i < tabs.Length; i++) if (tabs[i].Contains(p)) { _hoverTab = i; break; }
            }
            bool hoverClickable = _hoverClose || _hoverAction >= 0 || _hoverTab >= 0 || _hoverGalleryChip >= 0 || _hoverHistoryTab >= 0;
            if (oldAction != _hoverAction || oldTab != _hoverTab || oldGallery != _hoverGalleryChip || oldHistory != _hoverHistoryTab)
                Invalidate();
            if (hoverClickable) Cursor = Cursors.Hand;
            else if (p.Y < 84f) Cursor = Cursors.SizeAll;
            else Cursor = Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverAction = -1; _hoverTab = -1; _hoverClose = false; _hoverGalleryChip = -1; _hoverHistoryTab = -1;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_busy || _archiveError != null || _archive.Accounts.Count == 0) return;
            GachaAccount account = _archive.Find(_selectedUid ?? "");
            if (account == null) return;
            PointF p = DesignPoint(e.Location);
            int direction = e.Delta > 0 ? -1 : 1;
            GachaInsights insights = GachaInsights.Compute(account);
            if (GalleryRect.Contains(p))
            {
                int count = GalleryItems(insights, _galleryFilter).Count;
                int pages = Math.Max(1, (count + GalleryColumns * GalleryRows - 1) / (GalleryColumns * GalleryRows));
                int next = Math.Max(0, Math.Min(pages - 1, _galleryPage + direction));
                if (next != _galleryPage) { _galleryPage = next; Invalidate(); }
            }
            else if (HistoryRect.Contains(p))
            {
                int count = HistoryItems(insights, _historyFilter).Count;
                int pages = Math.Max(1, (count + HistoryRows - 1) / HistoryRows);
                int next = Math.Max(0, Math.Min(pages - 1, _historyPage + direction));
                if (next != _historyPage) { _historyPage = next; Invalidate(); }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _busy) return;
            PointF p = DesignPoint(e.Location);
            if (_closeRect.Contains(p)) { Close(); return; }
            if (_archiveError == null && _archive.Accounts.Count > 0)
            {
                RectangleF[] chips = GalleryChipRects();
                for (int i = 0; i < chips.Length; i++)
                    if (chips[i].Contains(p)) { _galleryFilter = i; _galleryPage = 0; Invalidate(); return; }
                RectangleF[] historyTabs = HistoryTabRects();
                for (int i = 0; i < historyTabs.Length; i++)
                    if (historyTabs[i].Contains(p)) { _historyFilter = i; _historyPage = 0; Invalidate(); return; }
            }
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
            if (index >= 0 && index < accounts.Length)
            {
                _selectedUid = accounts[index].Uid;
                _galleryPage = 0;
                _historyPage = 0;
                Invalidate();
            }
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

        public static void PreviewMock(string path, string archivePath, int historyFilter = 0, string uid = null)
        {
            using (GachaForm form = new GachaForm())
            {
                GachaArchiveStore store = new GachaArchiveStore(archivePath);
                form._archive = store.Load();
                form._selectedUid = !String.IsNullOrEmpty(uid) && form._archive.Find(uid) != null
                    ? uid
                    : form._archive.Accounts.OrderByDescending(a => a.Records.Count).First().Uid;
                form._historyFilter = Math.Max(0, Math.Min(4, historyFilter));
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
