using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace WuWaSwitch
{
    internal sealed class AccountForm : Form
    {
        private const float BaseW = 1280f;
        private const float BaseH = 760f;
        private static readonly Color Gold = Color.FromArgb(255, 215, 151);
        private static readonly Color GoldSoft = Color.FromArgb(246, 193, 117);
        private static readonly Color Teal = Color.FromArgb(75, 226, 211);
        private static readonly Color TealSoft = Color.FromArgb(93, 184, 255);
        private static readonly Color Violet = Color.FromArgb(173, 155, 255);
        private static readonly Color Success = Color.FromArgb(102, 230, 174);
        private static readonly Font TitleFont = Make("Microsoft YaHei UI", 25f, FontStyle.Bold);
        private static readonly Font NameFont = Make("Microsoft YaHei UI", 32f, FontStyle.Bold);
        private static readonly Font NumberBig = Make("Microsoft YaHei UI", 36f, FontStyle.Bold);
        private static readonly Font NumberMid = Make("Microsoft YaHei UI", 24f, FontStyle.Bold);
        private static readonly Font CardLabel = Make("Microsoft YaHei UI", 13f, FontStyle.Regular);
        private static readonly Font CardValue = Make("Microsoft YaHei UI", 33f, FontStyle.Bold);
        private static readonly Font UnitFont = Make("Microsoft YaHei UI", 15f, FontStyle.Bold);
        private static readonly Font SubFont = Make("Microsoft YaHei UI", 12.5f, FontStyle.Regular);
        private static readonly Font TinyFont = Make("Microsoft YaHei UI", 11.5f, FontStyle.Regular);
        private static readonly Font ChipFont = Make("Microsoft YaHei UI", 13f, FontStyle.Bold);
        private static readonly Font ButtonFont = Make("Microsoft YaHei UI", 14f, FontStyle.Bold);
        private static readonly Font InfoValue = Make("Microsoft YaHei UI", 18f, FontStyle.Bold);

        private float _scale;
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;
        private List<LauncherAccountSession> _sessions = new List<LauncherAccountSession>();
        private readonly Dictionary<string, LiveAccountSnapshot> _snapshots = new Dictionary<string, LiveAccountSnapshot>();
        private readonly Dictionary<string, string> _errors = new Dictionary<string, string>();
        private LauncherAccountSession _selected;
        private bool _busy;
        private string _statusMessage = "正在读取官方启动器会话…";
        private bool _statusError;
        private DateTime _lastAttemptUtc = DateTime.MinValue;
        private DateTime _lastSuccessUtc = DateTime.MinValue;
        private bool _hoverClose, _hoverRefresh, _hoverCopy;
        private int _hoverTab = -1;
        private float _closeHoverAnim, _refreshHoverAnim, _copyHoverAnim;
        private const double AutoRefreshSeconds = 30.0;
        private readonly RectangleF _closeRect = new RectangleF(BaseW - 55f, 24f, 36f, 36f);
        private readonly RectangleF _refreshRect = new RectangleF(40f, 630f, 220f, 54f);
        private readonly RectangleF _copyRect = new RectangleF(272f, 630f, 190f, 54f);
        private readonly List<RectangleF> _tabRects = new List<RectangleF>();

        private static Font Make(string family, float size, FontStyle style)
        {
            try { return new Font(family, size, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Pixel); }
        }

        public AccountForm()
        {
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero)) _scale = Math.Max(1f, screen.DpiX / 96f);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size((int)Math.Round(BaseW * _scale), (int)Math.Round(BaseH * _scale));
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Palette.BgBottom;
            Text = "鸣潮 · 实时账号面板";
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            try
            {
                _sessions = AccountSessionReader.ReadCandidates();
                SeedCachedSnapshots(_sessions);
                if (_sessions.Count > 0) _selected = _sessions[0];
            }
            catch { }
            _timer.Interval = 40;
            _timer.Tick += OnTick;
            _timer.Start();
        }

        private void SeedCachedSnapshots(List<LauncherAccountSession> sessions)
        {
            foreach (LauncherAccountSession s in sessions)
            {
                if (s.CachedSnapshot == null) continue;
                string key = SnapshotKey(s);
                if (_snapshots.ContainsKey(key)) continue;
                LiveAccountSnapshot cached = new LiveAccountSnapshot();
                cached.Data = s.CachedSnapshot;
                cached.AppId = s.AppId; cached.PlayerId = s.PlayerId; cached.Region = s.Region;
                cached.IsLive = false;
                cached.SnapshotAt = DateTimeOffset.FromUnixTimeMilliseconds(s.CachedSnapshot.AsOfUnixMs).ToLocalTime();
                cached.RefreshedAt = cached.SnapshotAt.Value;
                cached.Note = "官方启动器缓存快照";
                _snapshots[key] = cached;
            }
        }

        private static string SnapshotKey(LauncherAccountSession s) { return s.AppId + "|" + s.PlayerId; }
        private static string SnapshotKey(LiveAccountSnapshot s) { return s.AppId + "|" + s.PlayerId; }
        private string SelectedKey { get { return _selected == null ? "" : SnapshotKey(_selected); } }
        private LiveAccountSnapshot SelectedSnapshot { get { LiveAccountSnapshot s; return _selected != null && _snapshots.TryGetValue(SelectedKey, out s) ? s : null; } }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            using (GraphicsPath path = Draw.RoundRect(0f, 0f, ClientSize.Width, ClientSize.Height, 25f * _scale))
                this.Region = new System.Drawing.Region(path);
            _lastFrame = _clock.Elapsed.TotalSeconds;
            StartRefresh();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _timer.Dispose();
            base.OnFormClosed(e);
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
        }

        private bool IsRegionChina(LauncherAccountSession s) { return s != null && s.AppId == "10003"; }
        private Color AccentFor(LauncherAccountSession s) { return IsRegionChina(s) ? GoldSoft : Teal; }

        private RectangleF[] TabRects()
        {
            _tabRects.Clear();
            float x = 40f;
            foreach (LauncherAccountSession s in _sessions)
            {
                _tabRects.Add(new RectangleF(x, 101f, 192f, 38f));
                x += 202f;
            }
            return _tabRects.ToArray();
        }

        private void StartRefresh()
        {
            if (_busy) return;
            _busy = true;
            _lastAttemptUtc = DateTime.UtcNow;
            _statusError = false;
            _statusMessage = _sessions.Count == 0 ? "正在查找官方启动器账号会话…" : "正在向官方接口获取实时数据…";
            Cursor = Cursors.WaitCursor;
            Invalidate();
            string wanted = SelectedKey;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    List<LauncherAccountSession> fresh = AccountSessionReader.ReadCandidates();
                    if (fresh.Count == 0) throw new AccountException("未找到官方启动器账号会话。请先打开并登录官方启动器，进入首页看到账号卡片后重试。");
                    LauncherAccountSession chosen = fresh.FirstOrDefault(s => SnapshotKey(s) == wanted) ?? fresh[0];
                    LiveAccountSnapshot live = AccountLiveClient.Refresh(chosen);
                    if (!IsDisposed) BeginInvoke(new Action(delegate { OnRefreshSuccess(fresh, chosen, live); }));
                }
                catch (Exception ex)
                {
                    if (!IsDisposed)
                    {
                        try { BeginInvoke(new Action(delegate { OnRefreshFailed(ex); })); } catch { }
                    }
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void OnRefreshSuccess(List<LauncherAccountSession> fresh, LauncherAccountSession chosen, LiveAccountSnapshot live)
        {
            _busy = false;
            Cursor = Cursors.Default;
            _sessions = fresh;
            SeedCachedSnapshots(fresh);
            _selected = chosen;
            string key = SnapshotKey(live);
            _snapshots[key] = live;
            _errors.Remove(key);
            _lastSuccessUtc = DateTime.UtcNow;
            _statusError = false;
            AccountGameData d = live.Data;
            _statusMessage = "实时数据已更新 · " + live.RefreshedAt.ToString("HH:mm:ss") + " · 每 " + ((int)AutoRefreshSeconds) + " 秒自动刷新";
            try
            {
                Manager m = new Manager(ManagerOptions.Defaults());
                m.Log("ACCOUNT live refresh app=" + live.AppId + " uid=" + GachaRules.MaskUid(live.PlayerId) + " energy=" + d.Energy + "/" + d.MaxEnergy + " level=" + d.Level);
            }
            catch { }
            Invalidate();
        }

        private void OnRefreshFailed(Exception ex)
        {
            _busy = false;
            Cursor = Cursors.Default;
            string message = ex.Message;
            string key = SelectedKey;
            if (!String.IsNullOrEmpty(key)) _errors[key] = message;
            _statusError = true;
            _statusMessage = "实时刷新失败：" + message + (SelectedSnapshot != null ? " 当前显示启动器缓存快照。" : "");
            Invalidate();
        }

        private void OnTick(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.06, Math.Max(0.001, now - _lastFrame));
            _lastFrame = now;
            bool moving = false;
            float tr = _hoverRefresh ? 1f : 0f, tc = _hoverCopy ? 1f : 0f, tx = _hoverClose ? 1f : 0f;
            if (Math.Abs(_refreshHoverAnim - tr) > 0.004f) moving = true;
            if (Math.Abs(_copyHoverAnim - tc) > 0.004f) moving = true;
            if (Math.Abs(_closeHoverAnim - tx) > 0.004f) moving = true;
            _refreshHoverAnim += (tr - _refreshHoverAnim) * Math.Min(1f, dt * 16f);
            _copyHoverAnim += (tc - _copyHoverAnim) * Math.Min(1f, dt * 16f);
            _closeHoverAnim += (tx - _closeHoverAnim) * Math.Min(1f, dt * 16f);
            if (!_busy && (DateTime.UtcNow - _lastAttemptUtc).TotalSeconds >= AutoRefreshSeconds)
                StartRefresh();
            // Countdown and predicted stamina are time-based, so refresh the canvas about four times a second.
            if (moving) Invalidate();
            else if (!_lastPaintAt.HasValue || (DateTime.UtcNow - _lastPaintAt.Value).TotalMilliseconds >= 240)
            {
                _lastPaintAt = DateTime.UtcNow;
                Invalidate();
            }
        }
        private DateTime? _lastPaintAt;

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
            using (LinearGradientBrush bg = new LinearGradientBrush(full, Color.FromArgb(10, 16, 29), Color.FromArgb(6, 10, 20), 112f))
                g.FillRectangle(bg, full);
            Color accent = _selected == null ? Teal : AccentFor(_selected);
            Draw.FillGlow(g, 1180f, 92f, 460f, accent, 30);
            Draw.FillGlow(g, 1220f, 440f, 330f, TealSoft, 13);
            Draw.FillGlow(g, 60f, 690f, 430f, GoldSoft, 15);
            DrawHeader(g, accent);
            if (_sessions.Count == 0) DrawEmpty(g);
            else DrawDashboard(g, accent);
            DrawActions(g);
            DrawFooter(g, accent);
            using (GraphicsPath outline = Draw.RoundRect(0.8f, 0.8f, BaseW - 1.6f, BaseH - 1.6f, 24.5f))
            using (LinearGradientBrush brush = new LinearGradientBrush(full, Color.FromArgb(165, 112, 144, 156), Color.FromArgb(55, 35, 47, 76), 125f))
            using (Pen pen = new Pen(brush, 1.2f)) g.DrawPath(pen, outline);
        }

        private void DrawHeader(Graphics g, Color accent)
        {
            RectangleF icon = new RectangleF(40f, 27f, 40f, 40f);
            using (GraphicsPath ip = Draw.RoundRect(icon, 20f))
            using (LinearGradientBrush b = new LinearGradientBrush(icon, Color.FromArgb(65, 48, 55), Color.FromArgb(25, 36, 53), 70f))
                g.FillPath(b, ip);
            Draw.StrokeRounded(g, icon, 20f, Palette.Alpha(accent, 150), 1.2f);
            using (SolidBrush dot = new SolidBrush(accent)) g.FillEllipse(dot, 55f, 42f, 10f, 10f);
            using (Pen echo = new Pen(Palette.Alpha(accent, 130), 1.3f))
            {
                g.DrawArc(echo, 49f, 36f, 22f, 22f, -55f, 110f);
                g.DrawArc(echo, 45f, 32f, 30f, 30f, -52f, 104f);
            }
            Draw.Text(g, "实时账号面板", TitleFont, Palette.Text, 94f, 22f);
            Draw.Spaced(g, "LIVE ACCOUNT STATUS  /  OFFICIAL LAUNCHER SESSION", Fonts.Micro, Palette.Muted, 95f, 57f, 1f);
            if (_sessions.Count > 0)
            {
                LiveAccountSnapshot s = SelectedSnapshot;
                bool live = s != null && s.IsLive && !_busy;
                string label = _busy ? "正在刷新…" : (live ? "实时 · 每 30 秒自动刷新" : "缓存快照 · 非实时");
                Color pillAccent = _busy ? GoldSoft : (live ? Success : Palette.Amber);
                float tw = g.MeasureString(label, SubFont, 600).Width;
                RectangleF pill = new RectangleF(BaseW - 72f - tw - 34f, 31f, tw + 34f, 32f);
                Draw.FillRounded(g, pill, 16f, Palette.Alpha(pillAccent, 23));
                Draw.StrokeRounded(g, pill, 16f, Palette.Alpha(pillAccent, 92), 1f);
                using (SolidBrush dot = new SolidBrush(pillAccent)) g.FillEllipse(dot, pill.X + 14f, pill.Y + 12f, 7f, 7f);
                Draw.Text(g, label, SubFont, Palette.Mix(pillAccent, Palette.Text, 0.25f), pill.X + 28f, pill.Y + 6.8f);
            }
            if (_closeHoverAnim > 0.01f) Draw.FillRounded(g, _closeRect, 11f, Palette.Alpha(Palette.Danger, (int)(_closeHoverAnim * 220f)));
            using (Pen pen = new Pen(Palette.Mix(Palette.Muted, Color.White, _closeHoverAnim), 1.55f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                float cx = _closeRect.X + 18f, cy = _closeRect.Y + 18f;
                g.DrawLine(pen, cx - 5f, cy - 5f, cx + 5f, cy + 5f);
                g.DrawLine(pen, cx + 5f, cy - 5f, cx - 5f, cy + 5f);
            }
            using (LinearGradientBrush line = new LinearGradientBrush(new RectangleF(40f, 86f, 1200f, 1f), Color.FromArgb(64, 116, 126, 159), Color.FromArgb(8, 116, 126, 159), 0f))
                g.FillRectangle(line, 40f, 86f, 1200f, 1f);
        }

        private void DrawEmpty(Graphics g)
        {
            RectangleF card = new RectangleF(40f, 108f, 1200f, 482f);
            using (GraphicsPath path = Draw.RoundRect(card, 25f))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(card, Color.FromArgb(21, 31, 49), Color.FromArgb(13, 20, 36), 100f)) g.FillPath(fill, path);
                GraphicsState st = g.Save(); g.SetClip(path, CombineMode.Intersect);
                Draw.FillGlow(g, 1090f, 310f, 230f, Teal, 32);
                Draw.FillGlow(g, 1160f, 420f, 170f, Gold, 23);
                DrawStatusEmblem(g, 1084f, 305f);
                g.Restore(st);
                Draw.StrokeRounded(g, card, 25f, Palette.Alpha(Teal, 92), 1.2f);
            }
            Draw.Text(g, "L O C A L   S E S S I O N   ·   R E A D - O N L Y", TinyFont, Teal, 84f, 146f);
            Draw.Text(g, "尚未读取到官方启动器账号", NameFont, Palette.Text, 82f, 190f);
            Draw.Text(g, _statusError && _statusMessage.Length > 12 ? _statusMessage : "打开并登录官方启动器，进入首页看到账号卡片后，这里会自动出现实时数据。", SubFont, Palette.TextSoft, 84f, 246f);
            int y = 315;
            string[] steps =
            {
                "保持官方启动器登录状态，等首页显示昵称、联觉等级与波片数据。",
                "本面板只读取该启动器在本机的官方会话，并向官方 SDK 接口请求刷新。",
                "国际服与国服的官方启动器均支持；账号较多时可点击顶部标签切换。"
            };
            for (int i = 0; i < steps.Length; i++)
            {
                Draw.FillRounded(g, new RectangleF(84f, y + i * 54f, 38f, 27f), 9f, Palette.Alpha(Teal, 23));
                Draw.TextCenter(g, "0" + (i + 1), TinyFont, Teal, new RectangleF(84f, y + i * 54f + 0.5f, 38f, 26f));
                Draw.Text(g, steps[i], SubFont, Palette.TextSoft, 135f, y + i * 54f + 2f);
            }
            Draw.Text(g, "如果刚打开官方启动器，请等账号卡片加载完成，再点下方「立即刷新」。", SubFont, Palette.Muted, 84f, 508f);
            Draw.Text(g, "登录令牌只在内存中用于本次官方查询；不显示、不落盘、不写入日志。", SubFont, Palette.Muted, 84f, 538f);
        }

        private void DrawStatusEmblem(Graphics g, float cx, float cy)
        {
            using (Pen ring = new Pen(Palette.Alpha(Teal, 78), 1.3f)) g.DrawEllipse(ring, cx - 110f, cy - 110f, 220f, 220f);
            using (Pen ring2 = new Pen(Palette.Alpha(Gold, 64), 1f)) g.DrawEllipse(ring2, cx - 85f, cy - 85f, 170f, 170f);
            using (SolidBrush glow = new SolidBrush(Palette.Alpha(Teal, 20))) g.FillEllipse(glow, cx - 62f, cy - 62f, 124f, 124f);
            using (Pen line = new Pen(Palette.Alpha(Teal, 235), 5f))
            {
                line.StartCap = LineCap.Round; line.EndCap = LineCap.Round;
                PointF[] pts = new PointF[] { new PointF(cx - 38f, cy), new PointF(cx - 18f, cy), new PointF(cx - 8f, cy - 17f), new PointF(cx + 5f, cy + 20f), new PointF(cx + 18f, cy - 7f), new PointF(cx + 28f, cy), new PointF(cx + 41f, cy) };
                g.DrawLines(line, pts);
            }
            using (SolidBrush dot = new SolidBrush(Palette.Alpha(Gold, 210))) g.FillEllipse(dot, cx + 76f, cy - 65f, 8f, 8f);
            using (SolidBrush dot = new SolidBrush(Palette.Alpha(Teal, 180))) g.FillEllipse(dot, cx - 90f, cy + 60f, 6f, 6f);
        }

        private void DrawDashboard(Graphics g, Color accent)
        {
            LiveAccountSnapshot snapshot = SelectedSnapshot;
            RectangleF[] tabs = TabRects();
            for (int i = 0; i < _sessions.Count && i < tabs.Length; i++)
            {
                LauncherAccountSession s = _sessions[i];
                bool sel = s == _selected;
                Color tint = AccentFor(s);
                RectangleF r = tabs[i];
                Draw.FillRounded(g, r, 13f, sel ? Palette.Alpha(tint, 24) : Color.FromArgb(17, 24, 41));
                Draw.StrokeRounded(g, r, 13f, sel ? Palette.Alpha(tint, 170) : Color.FromArgb(43, 55, 81), sel ? 1.25f : 1f);
                using (SolidBrush dot = new SolidBrush(sel ? tint : Palette.Muted)) g.FillEllipse(dot, r.X + 15f, r.Y + 15f, 8f, 8f);
                string name = s.CachedSnapshot != null && !String.IsNullOrEmpty(s.CachedSnapshot.Name) ? s.CachedSnapshot.Name : GachaRules.RegionName(s.AppId == "10003" ? "cn" : "global");
                string label = (s.AppId == "10003" ? "国服" : "国际服") + " · " + name;
                if (label.Length > 13) label = label.Substring(0, 12) + "…";
                Draw.Text(g, label, ChipFont, sel ? Palette.Mix(tint, Color.White, 0.35f) : Palette.TextSoft, r.X + 32f, r.Y + 9.2f);
            }
            if (_sessions.Count > 1) Draw.TextRight(g, "点击标签切换官方启动器账号", TinyFont, Palette.Muted, BaseW - 40f, 114f);
            if (snapshot == null)
            {
                RectangleF waiting = new RectangleF(40f, 160f, 1200f, 300f);
                Draw.FillRounded(g, waiting, 22f, Color.FromArgb(17, 25, 42));
                Draw.TextCenter(g, _busy ? "正在读取官方实时数据…" : "等待官方账号数据", NumberMid, Palette.TextSoft, new RectangleF(40f, 260f, 1200f, 50f));
                return;
            }
            AccountGameData d = snapshot.Data;
            DrawHero(g, accent, snapshot, d);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            int energy = d.PredictedEnergy(nowMs);
            DrawEnergyCard(g, new RectangleF(40f, 306f, 289.5f, 166f), d, energy, nowMs, accent);
            DrawSimpleCard(g, new RectangleF(343.5f, 306f, 289.5f, 166f), "结晶波频", d.StoreEnergy.ToString("N0"), "/ " + d.MaxStoreEnergy.ToString("N0"),
                d.MaxStoreEnergy > 0 ? (double)d.StoreEnergy / d.MaxStoreEnergy : 0, Violet, d.StoreEnergy >= d.MaxStoreEnergy ? "储能已满" : "溢出波片存储", "◆");
            DrawSimpleCard(g, new RectangleF(647f, 306f, 289.5f, 166f), "活跃度", d.Liveness.ToString("N0"), "/ " + d.LivenessMaxCount.ToString("N0"),
                d.LivenessMaxCount > 0 ? (double)d.Liveness / d.LivenessMaxCount : 0, Gold, d.Liveness >= d.LivenessMaxCount ? "今日活跃度已满" : "完成每日活跃任务", "✦");
            DrawBattlePassCard(g, new RectangleF(950.5f, 306f, 289.5f, 166f), d);
            DrawInfoStrip(g, new RectangleF(40f, 492f, 1200f, 92f), snapshot, d);
        }

        private void DrawHero(Graphics g, Color accent, LiveAccountSnapshot snapshot, AccountGameData d)
        {
            RectangleF r = new RectangleF(40f, 150f, 1200f, 136f);
            using (GraphicsPath path = Draw.RoundRect(r, 23f))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(r, Color.FromArgb(24, 36, 56), Color.FromArgb(15, 24, 42), 100f)) g.FillPath(fill, path);
                GraphicsState st = g.Save(); g.SetClip(path, CombineMode.Intersect);
                Draw.FillGlow(g, 1100f, 210f, 260f, accent, 32 + (snapshot.IsLive ? 8 : 0));
                Draw.FillGlow(g, 80f, 215f, 210f, accent, 26);
                g.Restore(st);
                using (LinearGradientBrush border = new LinearGradientBrush(r, Palette.Alpha(accent, 135), Color.FromArgb(40, 49, 75), 15f))
                using (Pen pen = new Pen(border, 1.2f)) g.DrawPath(pen, path);
            }
            float cx = 102f, cy = 218f;
            using (GraphicsPath circle = new GraphicsPath())
            {
                circle.AddEllipse(cx - 41f, cy - 41f, 82f, 82f);
                using (LinearGradientBrush fill = new LinearGradientBrush(new RectangleF(cx - 41f, cy - 41f, 82f, 82f), Palette.Mix(accent, Color.FromArgb(27, 38, 58), 0.45f), Color.FromArgb(21, 32, 52), 60f)) g.FillPath(fill, circle);
                using (Pen ring = new Pen(Palette.Alpha(accent, 210), 1.8f)) g.DrawPath(ring, circle);
            }
            string initial = String.IsNullOrEmpty(d.Name) ? "?" : d.Name.Substring(0, 1).ToUpperInvariant();
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                using (SolidBrush b = new SolidBrush(Color.White)) g.DrawString(initial, NameFont, b, new RectangleF(cx - 40f, cy - 39f, 80f, 79f), sf);
            }
            Draw.Text(g, String.IsNullOrEmpty(d.Name) ? "未命名漂泊者" : d.Name, NameFont, Palette.Text, 165f, 174f);
            string uid = "特征码  " + d.Id.ToString(CultureInfo.InvariantCulture);
            float uw = g.MeasureString(uid, ChipFont, 500, StringFormat.GenericTypographic).Width;
            RectangleF uidPill = new RectangleF(167f, 226f, uw + 26f, 30f);
            Draw.FillRounded(g, uidPill, 10f, Palette.Alpha(accent, 23));
            Draw.StrokeRounded(g, uidPill, 10f, Palette.Alpha(accent, 80), 1f);
            Draw.Text(g, uid, ChipFont, Palette.Mix(accent, Palette.Text, 0.25f), uidPill.X + 13f, uidPill.Y + 7.1f);
            string region = AccountLiveClient.RegionName(snapshot.Region);
            string source = (snapshot.AppId == "10003" ? "国服" : "国际服") + " · " + region + " · 官方启动器";
            Draw.Text(g, source, SubFont, Palette.Muted, uidPill.Right + 16f, 233f);
            Draw.TextRight(g, "联觉等级", CardLabel, Palette.TextSoft, r.Right - 140f, 171f);
            Draw.TextRight(g, d.Level.ToString("N0"), NumberBig, Gold, r.Right - 140f, 189f);
            using (Pen sep = new Pen(Color.FromArgb(58, 93, 112, 141), 1f)) g.DrawLine(sep, r.Right - 110f, 174f, r.Right - 110f, 254f);
            Draw.Text(g, "索拉等级", CardLabel, Palette.TextSoft, r.Right - 82f, 171f);
            Draw.Text(g, d.WorldLevel.ToString("N0"), NumberBig, Palette.Text, r.Right - 83f, 189f);
        }

        private void DrawEnergyCard(Graphics g, RectangleF r, AccountGameData d, int energy, long nowMs, Color accent)
        {
            Draw.FillRounded(g, r, 20f, Color.FromArgb(17, 26, 44));
            Draw.StrokeRounded(g, r, 20f, Color.FromArgb(38, 49, 75), 1.05f);
            Draw.Text(g, "结晶波片", CardLabel, Palette.TextSoft, r.X + 20f, r.Y + 17f);
            Draw.Text(g, energy.ToString("N0"), CardValue, Palette.Text, r.X + 19f, r.Y + 43f);
            float nw = g.MeasureString(energy.ToString("N0"), CardValue, 300, StringFormat.GenericTypographic).Width;
            Draw.Text(g, "/ " + d.MaxEnergy.ToString("N0"), UnitFont, Palette.Muted, r.X + 25f + nw, r.Y + 63f);
            using (SolidBrush dot = new SolidBrush(Palette.Alpha(accent, 36))) g.FillEllipse(dot, r.Right - 54f, r.Y + 18f, 34f, 34f);
            using (Pen crystal = new Pen(Palette.Mix(accent, Color.White, 0.35f), 1.8f))
            {
                PointF c = new PointF(r.Right - 37f, r.Y + 35f);
                PointF[] p = new PointF[] { new PointF(c.X, c.Y - 9f), new PointF(c.X + 8f, c.Y), new PointF(c.X, c.Y + 9f), new PointF(c.X - 8f, c.Y) };
                g.DrawPolygon(crystal, p);
                g.DrawLine(crystal, c.X, c.Y - 9f, c.X, c.Y + 9f);
            }
            DrawProgress(g, new RectangleF(r.X + 20f, r.Y + 106f, r.Width - 40f, 8f), d.MaxEnergy > 0 ? (double)energy / d.MaxEnergy : 0, accent);
            string bottom;
            if (energy >= d.MaxEnergy) bottom = "波片已回满";
            else if (d.EnergyRecoverTime > nowMs) bottom = FormatDuration(d.EnergyRecoverTime - nowMs) + "后回满";
            else bottom = "每 6 分钟恢复 1 点";
            Draw.Text(g, bottom, TinyFont, Palette.Muted, r.X + 20f, r.Y + 130f);
        }

        private void DrawSimpleCard(Graphics g, RectangleF r, string label, string value, string max, double ratio, Color accent, string bottom, string glyph)
        {
            Draw.FillRounded(g, r, 20f, Color.FromArgb(17, 26, 44));
            Draw.StrokeRounded(g, r, 20f, Color.FromArgb(38, 49, 75), 1.05f);
            Draw.Text(g, label, CardLabel, Palette.TextSoft, r.X + 20f, r.Y + 17f);
            Draw.Text(g, value, CardValue, Palette.Text, r.X + 19f, r.Y + 43f);
            float nw = g.MeasureString(value, CardValue, 300, StringFormat.GenericTypographic).Width;
            Draw.Text(g, max, UnitFont, Palette.Muted, r.X + 25f + nw, r.Y + 63f);
            using (SolidBrush circ = new SolidBrush(Palette.Alpha(accent, 32))) g.FillEllipse(circ, r.Right - 54f, r.Y + 18f, 34f, 34f);
            Draw.TextCenter(g, glyph, UnitFont, Palette.Mix(accent, Color.White, 0.3f), new RectangleF(r.Right - 54f, r.Y + 19f, 34f, 31f));
            DrawProgress(g, new RectangleF(r.X + 20f, r.Y + 106f, r.Width - 40f, 8f), ratio, accent);
            Draw.Text(g, bottom, TinyFont, Palette.Muted, r.X + 20f, r.Y + 130f);
        }

        private void DrawBattlePassCard(Graphics g, RectangleF r, AccountGameData d)
        {
            Color accent = GoldSoft;
            Draw.FillRounded(g, r, 20f, Color.FromArgb(17, 26, 44));
            Draw.StrokeRounded(g, r, 20f, Color.FromArgb(38, 49, 75), 1.05f);
            Draw.Text(g, "先遣电台", CardLabel, Palette.TextSoft, r.X + 20f, r.Y + 17f);
            Draw.Text(g, "Lv." + d.BattlePass.Level, CardValue, Palette.Text, r.X + 19f, r.Y + 43f);
            using (SolidBrush circ = new SolidBrush(Palette.Alpha(accent, 32))) g.FillEllipse(circ, r.Right - 54f, r.Y + 18f, 34f, 34f);
            using (Pen p = new Pen(Palette.Mix(accent, Color.White, 0.3f), 1.8f))
            {
                float x = r.Right - 37f, y = r.Y + 35f;
                g.DrawArc(p, x - 7f, y - 7f, 14f, 14f, -55f, 290f);
                g.DrawLine(p, x - 1f, y - 2f, x + 5f, y);
                g.DrawLine(p, x - 1f, y - 2f, x - 6f, y + 2f);
            }
            double ratio = d.BattlePass.WeekMaxExp > 0 ? (double)d.BattlePass.WeekExp / d.BattlePass.WeekMaxExp : 0;
            DrawProgress(g, new RectangleF(r.X + 20f, r.Y + 106f, r.Width - 40f, 8f), ratio, accent);
            Draw.Text(g, "本周经验 " + d.BattlePass.WeekExp.ToString("N0") + " / " + d.BattlePass.WeekMaxExp.ToString("N0"), TinyFont, Palette.Muted, r.X + 20f, r.Y + 130f);
        }

        private void DrawProgress(Graphics g, RectangleF r, double ratio, Color accent)
        {
            if (ratio < 0) ratio = 0; if (ratio > 1) ratio = 1;
            Draw.FillRounded(g, r, r.Height / 2f, Color.FromArgb(31, 42, 64));
            if (ratio <= 0) return;
            float w = Math.Max(r.Height, (float)(r.Width * ratio));
            using (GraphicsPath p = Draw.RoundRect(r.X, r.Y, w, r.Height, r.Height / 2f))
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X, r.Y, Math.Max(w, 1f), r.Height), Palette.Mix(accent, Color.White, 0.08f), accent, 0f))
                g.FillPath(b, p);
        }

        private void DrawInfoStrip(Graphics g, RectangleF r, LiveAccountSnapshot snapshot, AccountGameData d)
        {
            Draw.FillRounded(g, r, 20f, Color.FromArgb(15, 23, 40));
            Draw.StrokeRounded(g, r, 20f, Color.FromArgb(35, 47, 72), 1.05f);
            float col = r.Width / 4f;
            string[] labels = { "拥有角色", "累计活跃", "周本奖励次数", "数据区服" };
            string[] values =
            {
                d.RoleNum.ToString("N0") + " 名",
                d.ActiveDays.ToString("N0") + " 天",
                d.WeeklyInstCount.ToString("N0") + " 次",
                AccountLiveClient.RegionName(snapshot.Region) + " · " + snapshot.Region
            };
            Color[] colors = { Palette.Text, Palette.Text, Palette.Text, AccentFor(_selected) };
            for (int i = 0; i < 4; i++)
            {
                float x = r.X + 24f + col * i;
                if (i > 0) using (Pen sep = new Pen(Color.FromArgb(45, 87, 106, 137), 1f)) g.DrawLine(sep, x - 14f, r.Y + 22f, x - 14f, r.Bottom - 22f);
                Draw.Text(g, labels[i], TinyFont, Palette.Muted, x, r.Y + 17f);
                Draw.Text(g, values[i], InfoValue, colors[i], x, r.Y + 43f);
            }
        }

        private void DrawActions(Graphics g)
        {
            // Refresh primary
            RectangleF r = _refreshRect;
            bool enabled = !_busy;
            using (GraphicsPath path = Draw.RoundRect(r, 17f))
            {
                if (enabled)
                {
                    Color c1 = Palette.Mix(Color.FromArgb(89, 228, 211), Color.White, _refreshHoverAnim * 0.16f);
                    Color c2 = Palette.Mix(Color.FromArgb(81, 163, 242), Color.White, _refreshHoverAnim * 0.12f);
                    using (LinearGradientBrush fill = new LinearGradientBrush(r, c1, c2, 15f)) g.FillPath(fill, path);
                    Draw.TextCenter(g, "立即刷新", ButtonFont, Color.FromArgb(12, 25, 37), r);
                }
                else
                {
                    using (LinearGradientBrush fill = new LinearGradientBrush(r, Color.FromArgb(25, 39, 55), Color.FromArgb(18, 30, 47), 90f)) g.FillPath(fill, path);
                    using (Pen b = new Pen(Color.FromArgb(46, 72, 91), 1.05f)) g.DrawPath(b, path);
                    Draw.TextCenter(g, "正在刷新…", ButtonFont, Color.FromArgb(115, 143, 164), r);
                }
            }
            // Copy feature code
            RectangleF c = _copyRect;
            bool copyEnabled = SelectedSnapshot != null;
            using (GraphicsPath path = Draw.RoundRect(c, 17f))
            {
                if (copyEnabled)
                {
                    Color top = Palette.Mix(Color.FromArgb(24, 33, 53), Teal, 0.06f + _copyHoverAnim * 0.1f);
                    using (LinearGradientBrush fill = new LinearGradientBrush(c, top, Color.FromArgb(17, 25, 43), 90f)) g.FillPath(fill, path);
                    using (Pen b = new Pen(Palette.Alpha(Teal, (int)(90 + _copyHoverAnim * 110)), 1.1f)) g.DrawPath(b, path);
                    Draw.TextCenter(g, "复制特征码", ButtonFont, Palette.Mix(Palette.TextSoft, Color.White, _copyHoverAnim * 0.5f), c);
                }
                else
                {
                    using (LinearGradientBrush fill = new LinearGradientBrush(c, Color.FromArgb(23, 31, 50), Color.FromArgb(17, 24, 41), 90f)) g.FillPath(fill, path);
                    using (Pen b = new Pen(Color.FromArgb(38, 49, 75), 1.05f)) g.DrawPath(b, path);
                    Draw.TextCenter(g, "复制特征码", ButtonFont, Color.FromArgb(93, 106, 132), c);
                }
            }
        }

        private void DrawFooter(Graphics g, Color accent)
        {
            Color color = _statusError ? Palette.Amber : Palette.TextSoft;
            string shown = (_statusMessage ?? "").Replace("\r", " ").Replace("\n", " ");
            while (shown.Length > 4 && g.MeasureString(shown, SubFont, 2000, StringFormat.GenericTypographic).Width > 840f) shown = shown.Substring(0, shown.Length - 2);
            if (shown != _statusMessage) shown += "…";
            Draw.Text(g, shown, SubFont, color, 42f, 703f);
            Draw.TextRight(g, "只读官方启动器会话  ·  令牌仅在内存  ·  不写入档案或日志", TinyFont, Palette.Muted, BaseW - 40f, 705f);
        }

        private static string FormatDuration(long milliseconds)
        {
            if (milliseconds <= 0) return "即将";
            TimeSpan t = TimeSpan.FromMilliseconds(milliseconds);
            if (t.TotalHours >= 1) return ((int)t.TotalHours) + "小时" + t.Minutes + "分";
            if (t.TotalMinutes >= 1) return t.Minutes + "分" + t.Seconds + "秒";
            return Math.Max(1, t.Seconds) + "秒";
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = DesignPoint(e.Location);
            _hoverClose = _closeRect.Contains(p);
            _hoverRefresh = _refreshRect.Contains(p) && !_busy;
            _hoverCopy = _copyRect.Contains(p) && SelectedSnapshot != null;
            _hoverTab = -1;
            RectangleF[] tabs = TabRects();
            for (int i = 0; i < tabs.Length; i++) if (tabs[i].Contains(p)) { _hoverTab = i; break; }
            if (_hoverClose || _hoverRefresh || _hoverCopy || _hoverTab >= 0) Cursor = Cursors.Hand;
            else if (p.Y < 84f) Cursor = Cursors.SizeAll;
            else Cursor = Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverClose = _hoverRefresh = _hoverCopy = false; _hoverTab = -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            PointF p = DesignPoint(e.Location);
            if (_closeRect.Contains(p)) { Close(); return; }
            RectangleF[] tabs = TabRects();
            for (int i = 0; i < tabs.Length && i < _sessions.Count; i++)
            {
                if (!tabs[i].Contains(p)) continue;
                if (_sessions[i] != _selected)
                {
                    _selected = _sessions[i];
                    _statusError = false;
                    _lastAttemptUtc = DateTime.MinValue;
                    LiveAccountSnapshot s = SelectedSnapshot;
                    if (s != null && s.IsLive) _statusMessage = "实时数据已更新 · " + s.RefreshedAt.ToString("HH:mm:ss") + " · 每 30 秒自动刷新";
                    else _statusMessage = "正在切换到 " + GachaRules.RegionName(_selected.AppId == "10003" ? "cn" : "global") + " 账号，准备刷新…";
                    Invalidate();
                }
                return;
            }
            if (_refreshRect.Contains(p) && !_busy) { StartRefresh(); return; }
            if (_copyRect.Contains(p) && SelectedSnapshot != null)
            {
                try
                {
                    Clipboard.SetText(SelectedSnapshot.Data.Id.ToString(CultureInfo.InvariantCulture));
                    _statusError = false;
                    _statusMessage = "特征码 " + SelectedSnapshot.Data.Id + " 已复制到剪贴板。";
                    Invalidate();
                }
                catch { }
                return;
            }
            if (p.Y < 84f)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
            else if (e.KeyCode == Keys.F5 && !_busy) { StartRefresh(); e.Handled = true; }
            else if (e.KeyCode == Keys.Left && _sessions.Count > 1 && _selected != null)
            {
                int i = _sessions.IndexOf(_selected);
                if (i > 0) { _selected = _sessions[i - 1]; _lastAttemptUtc = DateTime.MinValue; Invalidate(); }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right && _sessions.Count > 1 && _selected != null)
            {
                int i = _sessions.IndexOf(_selected);
                if (i + 1 < _sessions.Count) { _selected = _sessions[i + 1]; _lastAttemptUtc = DateTime.MinValue; Invalidate(); }
                e.Handled = true;
            }
        }

        public static void Preview(string path, string appId, bool live, bool fetched)
        {
            using (AccountForm form = new AccountForm())
            {
                form._scale = 1f;
                form._timer.Stop();
                List<LauncherAccountSession> sessions = new List<LauncherAccountSession>();
                LauncherAccountSession g = new LauncherAccountSession();
                g.AppId = "50004"; g.PlayerId = "802172336"; g.Region = "HMT";
                g.CachedSnapshot = BuildDemo("silence", 802172336L, 57, 6, 8, 240, 0, 480, 100, 100, 61, 0, 12000, 14, 30, 3);
                sessions.Add(g);
                if (appId == "10003")
                {
                    form._selected = sessions[0];
                    form._sessions = sessions;
                    form._snapshots[SnapshotKey(g)] = LiveSnap(g.CachedSnapshot, g, live);
                    LauncherAccountSession c = new LauncherAccountSession();
                    c.AppId = "10003"; c.PlayerId = "105047899"; c.Region = "China";
                    c.CachedSnapshot = BuildDemo("silence", 105047899L, 80, 8, fetched ? 137 : 132, 240, 11, 480, 100, 100, 66, 9850, 12000, 37, 931, 0);
                    sessions.Insert(0, c);
                    form._selected = c;
                    form._snapshots[SnapshotKey(c)] = LiveSnap(c.CachedSnapshot, c, live);
                }
                else
                {
                    form._selected = g;
                    form._snapshots[SnapshotKey(g)] = LiveSnap(g.CachedSnapshot, g, live);
                }
                form._sessions = sessions;
                form._statusMessage = live ? "实时数据已更新 · 03:16:24 · 每 30 秒自动刷新" : "已加载官方启动器缓存快照 · 预览";
                if (!live) form._statusError = true;
                form.SaveBitmap(path);
            }
        }

        private static LiveAccountSnapshot LiveSnap(AccountGameData d, LauncherAccountSession s, bool live)
        {
            LiveAccountSnapshot sn = new LiveAccountSnapshot();
            sn.Data = d; sn.AppId = s.AppId; sn.PlayerId = s.PlayerId; sn.Region = s.Region; sn.IsLive = live;
            sn.RefreshedAt = DateTimeOffset.Now; sn.SnapshotAt = DateTimeOffset.Now;
            return sn;
        }

        private static AccountGameData BuildDemo(string name, long id, int level, int world, int energy, int maxEnergy, int store, int maxStore, int liveness, int maxLive, int bpLevel, int weekExp, int weekMax, int roles, int days, int weekly)
        {
            AccountGameData d = new AccountGameData();
            d.Name = name; d.Id = id; d.Level = level; d.WorldLevel = world; d.Energy = energy; d.MaxEnergy = maxEnergy;
            d.StoreEnergy = store; d.MaxStoreEnergy = maxStore; d.Liveness = liveness; d.LivenessMaxCount = maxLive;
            d.RoleNum = roles; d.ActiveDays = days; d.WeeklyInstCount = weekly;
            d.BattlePass.Level = bpLevel; d.BattlePass.WeekExp = weekExp; d.BattlePass.WeekMaxExp = weekMax;
            d.AsOfUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); d.EnergyRecoverTime = d.AsOfUnixMs + (long)(maxEnergy - energy) * 359000L;
            return d;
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
