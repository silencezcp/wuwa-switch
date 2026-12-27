using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WuWaSwitch
{
    internal sealed class SettingsForm : Form
    {
        private const float BaseW = 1280f;
        private const float BaseH = 760f;
        private static readonly Color Gold = Color.FromArgb(255, 201, 131);
        private static readonly Color Teal = Color.FromArgb(83, 226, 210);
        private static readonly Color Success = Color.FromArgb(102, 230, 174);
        private static readonly Font TitleFont = Make("Microsoft YaHei UI", 25f, FontStyle.Bold);
        private static readonly Font CardTitle = Make("Microsoft YaHei UI", 19f, FontStyle.Bold);
        private static readonly Font LabelFont = Make("Microsoft YaHei UI", 12.5f, FontStyle.Regular);
        private static readonly Font ChipFont = Make("Microsoft YaHei UI", 12f, FontStyle.Bold);
        private static readonly Font SmallFont = Make("Microsoft YaHei UI", 12f, FontStyle.Regular);
        private static readonly Font TinyFont = Make("Microsoft YaHei UI", 11f, FontStyle.Regular);
        private static readonly Font ButtonFont = Make("Microsoft YaHei UI", 14f, FontStyle.Bold);
        private static readonly Font InputFontBase = Make("Microsoft YaHei UI", 13.5f, FontStyle.Regular);

        private float _scale;
        private readonly AppSettings _initial;
        private readonly TextBox _cnClient = new TextBox();
        private readonly TextBox _cnLauncher = new TextBox();
        private readonly TextBox _glClient = new TextBox();
        private readonly TextBox _glLauncher = new TextBox();
        private ResourceScanInfo _scanCn = new ResourceScanInfo();
        private ResourceScanInfo _scanGl = new ResourceScanInfo();
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;
        private bool _busy;
        private string _statusMessage = "先选启动器文件夹，客户端目录将自动识别并置灰；未识别时可手动添加。";
        private bool _statusError;
        private bool _hoverClose;
        private float _closeHoverAnim;
        private readonly float[] _hoverAnim = new float[7];
        private int _hoverButton = -1, _pressButton = -1;
        private int _hoverInput = -1;
        private readonly RectangleF _closeRect = new RectangleF(BaseW - 55f, 24f, 36f, 36f);
        private readonly RectangleF[] _buttonRects =
        {
            new RectangleF(40f, 632f, 170f, 54f),
            new RectangleF(888f, 632f, 118f, 54f),
            new RectangleF(1018f, 632f, 222f, 54f)
        };
        private readonly RectangleF[] _inputRects = new RectangleF[4];
        private readonly RectangleF[] _browseRects = new RectangleF[4];
        private readonly string[] _buttonNames = { "reset", "cancel", "save" };
        // Input order: 0 CN launcher, 1 CN client, 2 Global launcher, 3 Global client.
        private readonly bool[] _clientAuto = new bool[2];

        private static Font Make(string family, float size, FontStyle style)
        {
            try { return new Font(family, size, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Pixel); }
        }

        public SettingsForm()
        {
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero)) _scale = Math.Max(1f, screen.DpiX / 96f);
            _initial = AppSettings.FromOptions(ManagerOptions.Defaults());
            AppSettings persisted = AppSettingsStore.TryLoad(ManagerOptions.CreateUnconfiguredDefaults());
            if (persisted != null)
            {
                _initial.ChinaLaunchTier = persisted.ChinaLaunchTier;
                _initial.GlobalLaunchTier = persisted.GlobalLaunchTier;
            }
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size((int)Math.Round(BaseW * _scale), (int)Math.Round(BaseH * _scale));
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Palette.BgBottom;
            Text = "鸣潮 · 路径与资源设置";
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            for (int i = 0; i < 4; i++) ComputeInputRects(i);
            SetupTextBox(_cnLauncher, 0, _initial.ChinaLauncherDir, 0);
            SetupTextBox(_cnClient, 1, _initial.ChinaClientDir, 1);
            SetupTextBox(_glLauncher, 2, _initial.GlobalLauncherDir, 2);
            SetupTextBox(_glClient, 3, _initial.GlobalClientDir, 3);
            _cnLauncher.TextChanged += delegate { OnLauncherChanged(0); };
            _glLauncher.TextChanged += delegate { OnLauncherChanged(1); };
            _cnClient.TextChanged += OnPathChanged;
            _glClient.TextChanged += OnPathChanged;
            _timer.Interval = 40;
            _timer.Tick += OnTick;
            _timer.Start();
            SyncAutoClients();
            Rescan();
            _statusMessage = "先选启动器文件夹，客户端目录将自动识别并置灰；未识别时可手动添加。";
            _statusError = false;
        }

        private void ComputeInputRects(int index)
        {
            float cardY = index < 2 ? 108f : 368f;
            bool client = index == 1 || index == 3;
            float y = cardY + (client ? 148f : 76f);
            _inputRects[index] = new RectangleF(66f, y, 1032f, 42f);
            _browseRects[index] = new RectangleF(1110f, y, 104f, 42f);
        }

        private void SetupTextBox(TextBox box, int index, string text, int tabIndex)
        {
            RectangleF r = _inputRects[index];
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Color.FromArgb(15, 24, 40);
            box.ForeColor = Palette.Text;
            box.Font = new Font(InputFontBase.FontFamily, InputFontBase.Size * _scale, InputFontBase.Style, GraphicsUnit.Pixel);
            box.AutoSize = false;
            box.Location = new Point((int)Math.Round((r.X + 14f) * _scale), (int)Math.Round((r.Y + 9f) * _scale));
            box.Size = new Size((int)Math.Round((r.Width - 28f) * _scale), (int)Math.Round(27f * _scale));
            box.TabIndex = tabIndex;
            box.Text = text ?? "";
            Controls.Add(box);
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
            _timer.Stop(); _timer.Dispose();
            base.OnFormClosed(e);
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
        }

        private void OnPathChanged(object sender, EventArgs e)
        {
            if (_busy) return;
            Rescan();
            _statusError = false;
            _statusMessage = "路径已更改；已重新扫描客户端资源档位，尚未保存。";
        }

        private static string CleanPath(string text)
        {
            string value = (text ?? "").Trim();
            if (value.Length >= 2 && value.StartsWith("\"") && value.EndsWith("\"")) value = value.Substring(1, value.Length - 2);
            return value;
        }

        private void Rescan()
        {
            _scanCn = ScanForRegion(_cnClient.Text);
            _scanGl = ScanForRegion(_glClient.Text);
            Invalidate();
        }

        private static ResourceScanInfo ScanForRegion(string clientText)
        {
            try { return ResourceTierScanner.Scan(SettingsPathResolver.CanonicalClient(clientText)); }
            catch { return ResourceTierScanner.Scan(CleanPath(clientText)); }
        }

        private static string DerivedClientPath(string launcherText)
        {
            try
            {
                string launcher = SettingsPathResolver.CanonicalLauncher(launcherText);
                return Path.GetFullPath(Path.Combine(launcher, "Wuthering Waves Game"));
            }
            catch { return ""; }
        }

        private static bool TryDetectClient(string launcherText, out string clientPath)
        {
            clientPath = null;
            string derived = DerivedClientPath(launcherText);
            if (String.IsNullOrEmpty(derived)) return false;
            try
            {
                string launcher = SettingsPathResolver.CanonicalLauncher(launcherText);
                if (!File.Exists(Path.Combine(launcher, "launcher.exe"))) return false;
                ResourceScanInfo scan = ResourceTierScanner.Scan(derived);
                if (!scan.LooksLikeGame || String.IsNullOrEmpty(scan.PreferredTier)) return false;
                clientPath = derived;
                return true;
            }
            catch { return false; }
        }

        private void SyncAutoClients()
        {
            for (int i = 0; i < 2; i++)
            {
                TextBox launcher = i == 0 ? _cnLauncher : _glLauncher;
                TextBox client = i == 0 ? _cnClient : _glClient;
                string detected;
                if (TryDetectClient(launcher.Text, out detected))
                {
                    _clientAuto[i] = true;
                    client.Text = detected;
                }
                else
                {
                    _clientAuto[i] = false;
                }
                ApplyClientAutoMode(i);
            }
        }

        private void OnLauncherChanged(int regionIndex)
        {
            TextBox launcher = regionIndex == 0 ? _cnLauncher : _glLauncher;
            TextBox client = regionIndex == 0 ? _cnClient : _glClient;
            string detected;
            _busy = true;
            try
            {
                if (TryDetectClient(launcher.Text, out detected))
                {
                    _clientAuto[regionIndex] = true;
                    if (!String.Equals(client.Text, detected, StringComparison.OrdinalIgnoreCase))
                        client.Text = detected;
                    ApplyClientAutoMode(regionIndex);
                    _statusMessage = "已根据启动器路径自动识别客户端目录（灰色只读）；更改启动器路径可重新识别。";
                }
                else
                {
                    bool wasAuto = _clientAuto[regionIndex];
                    _clientAuto[regionIndex] = false;
                    if (wasAuto) client.Text = DerivedClientPath(launcher.Text);
                    ApplyClientAutoMode(regionIndex);
                    _statusMessage = "未自动识别到客户端目录，已切换为手动添加，请浏览或输入客户端路径。";
                }
            }
            finally { _busy = false; }
            _statusError = false;
            Rescan();
            Invalidate();
        }

        private void ApplyClientAutoMode(int regionIndex)
        {
            bool auto = _clientAuto[regionIndex];
            TextBox client = regionIndex == 0 ? _cnClient : _glClient;
            client.ReadOnly = auto;
            client.TabStop = !auto;
            client.BackColor = auto ? Color.FromArgb(18, 24, 36) : Color.FromArgb(15, 24, 40);
            client.ForeColor = auto ? Palette.Faint : Palette.Text;
            client.Cursor = auto ? Cursors.Default : Cursors.IBeam;
        }

        private bool IsClientLocked(int inputIndex)
        {
            return (inputIndex == 1 || inputIndex == 3) && _clientAuto[inputIndex == 1 ? 0 : 1];
        }

        private void OnTick(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.06, Math.Max(0.001, now - _lastFrame));
            _lastFrame = now;
            bool moving = false;
            for (int i = 0; i < _hoverAnim.Length; i++)
            {
                float target = _hoverButton == i && !_busy ? 1f : 0f;
                if (Math.Abs(_hoverAnim[i] - target) > 0.004f) moving = true;
                _hoverAnim[i] += (target - _hoverAnim[i]) * Math.Min(1f, dt * 16f);
            }
            float ct = _hoverClose ? 1f : 0f;
            if (Math.Abs(_closeHoverAnim - ct) > 0.004f) moving = true;
            _closeHoverAnim += (ct - _closeHoverAnim) * Math.Min(1f, dt * 16f);
            if (moving) Invalidate();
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
            using (LinearGradientBrush bg = new LinearGradientBrush(full, Color.FromArgb(10, 15, 29), Color.FromArgb(6, 10, 20), 112f)) g.FillRectangle(bg, full);
            Draw.FillGlow(g, 112f, 150f, 400f, Palette.CnA, 23);
            Draw.FillGlow(g, 1165f, 155f, 430f, Teal, 23);
            Draw.FillGlow(g, 70f, 690f, 390f, Gold, 13);
            DrawHeader(g);
            DrawRegionCard(g, new RectangleF(40f, 108f, 1200f, 244f), "国服", "CN", Palette.CnA, Palette.CnB, _scanCn, 0);
            DrawRegionCard(g, new RectangleF(40f, 368f, 1200f, 244f), "国际服", "GLOBAL", Palette.GlA, Palette.GlB, _scanGl, 2);
            DrawButtons(g);
            Color statusColor = _statusError ? Palette.Danger : Palette.Muted;
            string shown = (_statusMessage ?? "").Replace("\r", " ").Replace("\n", " ");
            while (shown.Length > 4 && g.MeasureString(shown, SmallFont, 2000, StringFormat.GenericTypographic).Width > 880f) shown = shown.Substring(0, shown.Length - 2);
            if (shown != _statusMessage) shown += "…";
            Draw.Text(g, shown, SmallFont, statusColor, 42f, 706f);
            Draw.TextRight(g, "保存到 settings.json · 不移动或复制游戏文件", TinyFont, Palette.Muted, BaseW - 40f, 708f);
            using (GraphicsPath outline = Draw.RoundRect(0.8f, 0.8f, BaseW - 1.6f, BaseH - 1.6f, 24.5f))
            using (LinearGradientBrush brush = new LinearGradientBrush(full, Color.FromArgb(165, 124, 112, 146), Color.FromArgb(55, 35, 47, 76), 125f))
            using (Pen pen = new Pen(brush, 1.2f)) g.DrawPath(pen, outline);
        }

        private void DrawHeader(Graphics g)
        {
            RectangleF icon = new RectangleF(40f, 27f, 40f, 40f);
            using (GraphicsPath p = Draw.RoundRect(icon, 12f)) g.FillPath(new SolidBrush(Color.FromArgb(27, 36, 55)), p);
            Draw.StrokeRounded(g, icon, 12f, Palette.Alpha(Teal, 118), 1.1f);
            using (Pen gear = new Pen(Palette.Mix(Teal, Color.White, 0.2f), 1.9f))
            {
                float cx = 60f, cy = 47f;
                gear.StartCap = LineCap.Round; gear.EndCap = LineCap.Round;
                g.DrawEllipse(gear, cx - 8.2f, cy - 8.2f, 16.4f, 16.4f);
                g.DrawEllipse(gear, cx - 3f, cy - 3f, 6f, 6f);
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    g.DrawLine(gear, cx + (float)Math.Cos(a) * 8.5f, cy + (float)Math.Sin(a) * 8.5f, cx + (float)Math.Cos(a) * 11.7f, cy + (float)Math.Sin(a) * 11.7f);
                }
            }
            Draw.Text(g, "路径与资源设置", TitleFont, Palette.Text, 94f, 22f);
            Draw.Spaced(g, "PATHS & RESOURCE TIERS  /  UHD · HD · SD", Fonts.Micro, Palette.Muted, 95f, 57f, 1f);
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

        private void DrawRegionCard(Graphics g, RectangleF r, string name, string lang, Color accentA, Color accentB, ResourceScanInfo scan, int inputBase)
        {
            using (GraphicsPath path = Draw.RoundRect(r, 23f))
            {
                Color top = Palette.Mix(Color.FromArgb(22, 30, 49), accentA, 0.04f);
                using (LinearGradientBrush fill = new LinearGradientBrush(r, top, Color.FromArgb(14, 21, 37), 100f)) g.FillPath(fill, path);
                GraphicsState st = g.Save(); g.SetClip(path, CombineMode.Intersect);
                Draw.FillGlow(g, r.X + 70f, r.Y + 10f, 170f, accentA, 21);
                Draw.FillGlow(g, r.Right - 80f, r.Y + 20f, 220f, accentB, 13);
                g.Restore(st);
                using (LinearGradientBrush border = new LinearGradientBrush(r, Palette.Alpha(accentA, 93), Color.FromArgb(39, 51, 77), 20f))
                using (Pen pen = new Pen(border, 1.15f)) g.DrawPath(pen, path);
            }
            using (SolidBrush dot = new SolidBrush(accentA)) g.FillEllipse(dot, r.X + 25f, r.Y + 23f, 8f, 8f);
            Draw.Text(g, name + "  ·  启动器与客户端路径", CardTitle, Palette.Text, r.X + 42f, r.Y + 15f);
            Draw.Text(g, lang + "  /  " + (String.IsNullOrEmpty(scan.AppId) ? "AppID 未识别" : "AppID " + scan.AppId) + "  /  " + (String.IsNullOrEmpty(scan.Version) ? "版本未识别" : "版本 " + scan.Version), TinyFont, Palette.Muted, r.Right - 340f, r.Y + 23f);
            Draw.Text(g, "启动器文件夹", LabelFont, Palette.TextSoft, r.X + 27f, r.Y + 54f);
            bool clientAuto = IsClientLocked(inputBase + 1);
            Draw.Text(g, clientAuto ? "客户端文件夹（自动识别）" : "客户端文件夹（手动指定）", LabelFont,
                clientAuto ? Palette.Faint : Palette.TextSoft, r.X + 27f, r.Y + 126f);
            for (int i = 0; i < 2; i++)
            {
                int idx = inputBase + i;
                bool locked = IsClientLocked(idx);
                RectangleF box = _inputRects[idx];
                Draw.FillRounded(g, box, 12f, locked ? Color.FromArgb(16, 22, 34) : Color.FromArgb(14, 23, 39));
                bool focus = !locked && _hoverInput == idx;
                Draw.StrokeRounded(g, box, 12f, focus ? Palette.Alpha(accentA, 155) : Color.FromArgb(46, 61, 91), 1.1f);
                RectangleF br = _browseRects[idx];
                int bi = 3 + idx;
                float hover = locked ? 0f : _hoverAnim[bi];
                Color btop = locked ? Color.FromArgb(19, 25, 38) :
                    Palette.Mix(Color.FromArgb(24, 34, 54), accentA, 0.07f + hover * 0.1f);
                Draw.FillRounded(g, br, 12f, btop);
                Draw.StrokeRounded(g, br, 12f, locked ? Color.FromArgb(42, 52, 72) :
                    Palette.Alpha(accentA, (int)(100 + hover * 110)), 1.05f);
                Draw.TextCenter(g, locked ? "自动识别" : "浏览…", ChipFont,
                    locked ? Palette.Faint : Palette.Mix(Palette.TextSoft, Color.White, hover * 0.5f), br);
            }
            float sy = r.Y + 202f;
            Draw.Text(g, "自动扫描", TinyFont, Palette.Muted, r.X + 27f, sy + 3f);
            float x = r.X + 105f;
            foreach (string tier in new string[] { "UHD", "HD", "SD" })
            {
                bool found = scan != null && scan.InstalledTiers.Contains(tier);
                RectangleF chip = new RectangleF(x, sy, 73f, 24f);
                Draw.FillRounded(g, chip, 12f, found ? Palette.Alpha(accentA, 34) : Color.FromArgb(22, 29, 46));
                Draw.StrokeRounded(g, chip, 12f, found ? Palette.Alpha(accentA, 155) : Color.FromArgb(48, 59, 83), 1f);
                Draw.TextCenter(g, (found ? "✓ " : "") + tier, ChipFont, found ? Palette.Mix(accentA, Color.White, 0.22f) : Palette.Faint, chip);
                x += 81f;
            }
            if (scan != null && scan.LooksLikeGame && !String.IsNullOrEmpty(scan.PreferredTier))
                Draw.Text(g, "检测到 " + scan.InstalledTiers.Count + " 档，启动时优先使用 " + scan.PreferredTier + "（-krqlv=" + scan.PreferredTier.ToLowerInvariant() + "）", SmallFont, Success, x + 10f, sy + 2f);
            else
            {
                string message = scan == null ? "" : scan.Error;
                if (String.IsNullOrEmpty(message)) message = "选择有效的游戏客户端文件夹后将自动识别档位。";
                Draw.Text(g, message, TinyFont, scan != null && scan.Exists ? Palette.Amber : Palette.Muted, x + 10f, sy + 3f);
            }
        }

        private void DrawButtons(Graphics g)
        {
            string[] labels = { "恢复默认路径", "取消", "保存并应用" };
            for (int i = 0; i < _buttonRects.Length; i++)
            {
                RectangleF r = _buttonRects[i];
                bool enabled = !_busy;
                float hover = enabled ? _hoverAnim[i] : 0f;
                using (GraphicsPath path = Draw.RoundRect(r, 17f))
                {
                    if (i == 2)
                    {
                        Color c1 = Palette.Mix(Color.FromArgb(88, 227, 210), Color.White, hover * 0.16f);
                        Color c2 = Palette.Mix(Color.FromArgb(81, 163, 242), Color.White, hover * 0.11f);
                        using (LinearGradientBrush fill = new LinearGradientBrush(r, _busy ? Color.FromArgb(40, 64, 82) : c1, _busy ? Color.FromArgb(31, 51, 70) : c2, 15f)) g.FillPath(fill, path);
                        Draw.TextCenter(g, _busy ? "正在应用…" : labels[i], ButtonFont, _busy ? Color.FromArgb(135, 157, 172) : Color.FromArgb(12, 25, 37), r);
                    }
                    else
                    {
                        Color top = Palette.Mix(Color.FromArgb(24, 33, 53), i == 0 ? Gold : Teal, 0.045f + hover * 0.1f);
                        using (LinearGradientBrush fill = new LinearGradientBrush(r, top, Color.FromArgb(17, 25, 43), 90f)) g.FillPath(fill, path);
                        using (Pen border = new Pen(Palette.Alpha(i == 0 ? Gold : Color.FromArgb(130, 150, 180), (int)(80 + hover * 110)), 1.1f)) g.DrawPath(border, path);
                        Draw.TextCenter(g, labels[i], ButtonFont, Palette.Mix(Palette.TextSoft, Color.White, hover * 0.5f), r);
                    }
                }
            }
            Draw.Text(g, "自动扫描的是客户端目录内实际存在的画质资源；保存后主页卡片与直启参数会同步更新。", SmallFont, Palette.Muted, 228f, 649f);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = DesignPoint(e.Location);
            _hoverClose = _closeRect.Contains(p);
            _hoverButton = -1; _hoverInput = -1;
            for (int i = 0; i < _buttonRects.Length; i++) if (_buttonRects[i].Contains(p)) { _hoverButton = i; break; }
            for (int i = 0; i < _browseRects.Length; i++)
            {
                if (_browseRects[i].Contains(p) && !IsClientLocked(i)) { _hoverButton = i + 3; break; }
            }
            for (int i = 0; i < _inputRects.Length; i++)
            {
                if (_inputRects[i].Contains(p) && !IsClientLocked(i)) { _hoverInput = i; break; }
            }
            if (_hoverClose || _hoverButton >= 0 || _hoverInput >= 0) Cursor = Cursors.Hand;
            else if (p.Y < 84f) Cursor = Cursors.SizeAll;
            else Cursor = Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverClose = false; _hoverButton = -1; _hoverInput = -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _busy) return;
            PointF p = DesignPoint(e.Location);
            if (_closeRect.Contains(p)) { Close(); return; }
            for (int i = 0; i < _browseRects.Length; i++)
                if (_browseRects[i].Contains(p) && !IsClientLocked(i)) { Browse(i); return; }
            for (int i = 0; i < _buttonRects.Length; i++)
            {
                if (!_buttonRects[i].Contains(p)) continue;
                if (i == 0) ResetDefaults();
                else if (i == 1) Close();
                else SaveAndApply();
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
            if (e.KeyCode == Keys.Escape && !_busy) { Close(); e.Handled = true; }
            else if (e.KeyCode == Keys.F5 && !_busy) { Rescan(); e.Handled = true; }
        }

        private TextBox BoxFor(int index)
        {
            if (index == 0) return _cnLauncher;
            if (index == 1) return _cnClient;
            if (index == 2) return _glLauncher;
            return _glClient;
        }

        private void Browse(int index)
        {
            if (IsClientLocked(index)) return;
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = index == 0 ? "选择国服官方启动器文件夹（包含 launcher.exe）" :
                    index == 1 ? "选择国服客户端文件夹（包含 Wuthering Waves.exe）" :
                    index == 2 ? "选择国际服官方启动器文件夹（包含 launcher.exe）" : "选择国际服客户端文件夹（包含 Wuthering Waves.exe）";
                dialog.ShowNewFolderButton = false;
                TextBox box = BoxFor(index);
                if (Directory.Exists(CleanPath(box.Text))) dialog.SelectedPath = CleanPath(box.Text);
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    box.Text = dialog.SelectedPath;
                    box.SelectionStart = box.TextLength;
                }
            }
        }

        private void ResetDefaults()
        {
            AppSettings defaults = AppSettings.FromOptions(ManagerOptions.CreateUnconfiguredDefaults());
            _cnLauncher.Text = defaults.ChinaLauncherDir;
            _glLauncher.Text = defaults.GlobalLauncherDir;
            SyncAutoClients();
            Rescan();
            _statusError = false;
            _statusMessage = "已填入工具默认启动器路径；确认客户端识别与扫描结果后点「保存并应用」。";
        }

        private void SaveAndApply()
        {
            if (_busy) return;
            AppSettings desired = new AppSettings();
            try
            {
                desired.ChinaLaunchTier = _initial.ChinaLaunchTier;
                desired.GlobalLaunchTier = _initial.GlobalLaunchTier;
                desired.ChinaLauncherDir = SettingsPathResolver.CanonicalLauncher(_cnLauncher.Text);
                desired.GlobalLauncherDir = SettingsPathResolver.CanonicalLauncher(_glLauncher.Text);
                CheckLauncher(desired.ChinaLauncherDir, "国服");
                CheckLauncher(desired.GlobalLauncherDir, "国际服");
                string rawCnClient = SettingsPathResolver.CleanInput(_cnClient.Text);
                string rawGlClient = SettingsPathResolver.CleanInput(_glClient.Text);
                if (String.Equals(Path.GetFullPath(rawCnClient).TrimEnd('\\'), Path.GetFullPath(rawGlClient).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    throw new SwitchException("国服客户端文件夹与国际服客户端文件夹不能填写同一个路径。");
                desired.ChinaClientDir = SettingsPathResolver.CanonicalClient(rawCnClient);
                desired.GlobalClientDir = SettingsPathResolver.CanonicalClient(rawGlClient);
                if (String.Equals(desired.ChinaClientDir, desired.GlobalClientDir, StringComparison.OrdinalIgnoreCase))
                    throw new SwitchException("两个客户端文件夹实际指向同一份游戏数据；请为两个区服分别选择各自的客户端。");
                CheckClient(desired.ChinaClientDir, "国服");
                CheckClient(desired.GlobalClientDir, "国际服");
            }
            catch (Exception ex)
            {
                _statusError = true;
                _statusMessage = "路径验证失败：" + ex.Message;
                Invalidate();
                ModernMessageBox.Show(this, ex.Message, "路径设置无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _busy = true;
            Cursor = Cursors.WaitCursor;
            _statusMessage = "正在验证路径、连接目录入口并保存设置…";
            _statusError = false;
            Invalidate();
            Application.DoEvents();
            try
            {
                SettingsApplyResult result = SettingsApplier.Apply(desired);
                _busy = false;
                Cursor = Cursors.Default;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                _busy = false;
                Cursor = Cursors.Default;
                _statusError = true;
                _statusMessage = "设置未应用：" + ex.Message;
                Invalidate();
                ModernMessageBox.Show(this, ex.Message + "\n\n原设置与现有入口保持不变。", "设置未应用", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static void CheckClient(string path, string region)
        {
            ResourceScanInfo scan = ResourceTierScanner.Scan(path);
            if (!scan.LooksLikeGame) throw new SwitchException(region + "客户端文件夹无效：" + (String.IsNullOrEmpty(scan.Error) ? path : scan.Error));
            if (String.IsNullOrEmpty(scan.PreferredTier)) throw new SwitchException(region + "客户端未检测到可用的 UHD / HD / SD 资源档位。");
        }

        private static void CheckLauncher(string path, string region)
        {
            if (!Directory.Exists(path) || !File.Exists(Path.Combine(path, "launcher.exe")))
                throw new SwitchException(region + "启动器文件夹无效：目录中缺少 launcher.exe。\n" + path);
        }

        public static void Preview(string path)
        {
            using (SettingsForm form = new SettingsForm())
            {
                form._timer.Stop();
                form._scale = 1f;
                form.FormBorderStyle = FormBorderStyle.None;
                foreach (TextBox tb in new TextBox[] { form._cnClient, form._cnLauncher, form._glClient, form._glLauncher }) tb.Visible = false;
                using (Bitmap bitmap = new Bitmap((int)BaseW, (int)BaseH, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        g.Clear(Palette.BgBottom);
                        // Draw input text manually in the headless preview because child TextBoxes need a live window handle.
                        form.Render(g);
                        string[] values = { form._cnLauncher.Text, form._cnClient.Text, form._glLauncher.Text, form._glClient.Text };
                        for (int i = 0; i < values.Length; i++)
                            Draw.Text(g, values[i], InputFontBase, form.IsClientLocked(i) ? Palette.Faint : Palette.Text,
                                form._inputRects[i].X + 14f, form._inputRects[i].Y + 11f);
                    }
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }
    }
}
