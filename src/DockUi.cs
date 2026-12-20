using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace WuWaSwitch
{
    /// <summary>Small bottom-right desktop dock shown when a top-level window is sent to the background.</summary>
    internal sealed class BackgroundDock : Form
    {
        private const float BaseW = 326f;
        private const float BaseH = 62f;
        private static readonly Font TitleFont = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly Font DetailFont = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly MainForm _owner;
        private readonly float _scale;
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Icon _icon;
        private readonly NotifyIcon _tray;
        private readonly ContextMenuStrip _menu;
        private bool _hover;
        private bool _restoring;
        private bool _exiting;
        private float _hoverAnim;
        private double _lastPaint;

        public BackgroundDock(MainForm owner)
        {
            _owner = owner;
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero)) _scale = Math.Max(1f, screen.DpiX / 96f);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size((int)Math.Round(BaseW * _scale), (int)Math.Round(BaseH * _scale));
            BackColor = Palette.BgBottom;
            Text = "WuWa Switch · 后台运行";
            try { _icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (_icon != null) Icon = _icon;
            _menu = new ContextMenuStrip();
            _menu.BackColor = Color.FromArgb(24, 32, 52);
            _menu.ForeColor = Palette.Text;
            _menu.Renderer = new ToolStripProfessionalRenderer(new DockMenuColors());
            ToolStripMenuItem restore = new ToolStripMenuItem("恢复主界面");
            ToolStripMenuItem exit = new ToolStripMenuItem("退出 WuWa Switch");
            restore.Click += delegate { RestoreOwner(); };
            exit.Click += delegate { ExitApplication(); };
            _menu.Items.Add(restore);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exit);
            _tray = new NotifyIcon();
            _tray.Icon = _icon != null ? _icon : SystemIcons.Application;
            _tray.Text = "WuWa Switch · 后台运行";
            _tray.ContextMenuStrip = _menu;
            _tray.DoubleClick += delegate { RestoreOwner(); };
            _timer.Interval = 55;
            _timer.Tick += OnTick;
            _timer.Start();
        }

        private sealed class DockMenuColors : ProfessionalColorTable
        {
            public override Color MenuItemSelected { get { return Color.FromArgb(48, 65, 92); } }
            public override Color MenuItemSelectedGradientBegin { get { return Color.FromArgb(48, 65, 92); } }
            public override Color MenuItemSelectedGradientEnd { get { return Color.FromArgb(48, 65, 92); } }
            public override Color MenuBorder { get { return Color.FromArgb(76, 95, 126); } }
            public override Color MenuItemBorder { get { return Color.FromArgb(48, 65, 92); } }
            public override Color ToolStripDropDownBackground { get { return Color.FromArgb(24, 32, 52); } }
            public override Color ImageMarginGradientBegin { get { return Color.FromArgb(24, 32, 52); } }
            public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(24, 32, 52); } }
            public override Color ImageMarginGradientEnd { get { return Color.FromArgb(24, 32, 52); } }
            public override Color SeparatorDark { get { return Color.FromArgb(57, 72, 101); } }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
        }

        public void ShowDock()
        {
            Rectangle area = Screen.FromControl(_owner).WorkingArea;
            int width = (int)Math.Round(BaseW * _scale);
            int height = (int)Math.Round(BaseH * _scale);
            int margin = (int)Math.Round(18f * _scale);
            Location = new Point(Math.Max(area.Left, area.Right - width - margin),
                Math.Max(area.Top, area.Bottom - height - margin));
            _hover = false; _hoverAnim = 0f;
            _tray.Visible = true;
            Show();
            using (GraphicsPath path = Draw.RoundRect(0f, 0f, ClientSize.Width, ClientSize.Height, 18f * _scale))
                Region = new System.Drawing.Region(path);
            Invalidate();
        }

        private void RestoreOwner()
        {
            if (_restoring || _exiting) return;
            _restoring = true;
            try
            {
                Hide();
                _tray.Visible = false;
                _owner.RestoreFromBackground();
            }
            finally { _restoring = false; }
        }

        private void ExitApplication()
        {
            if (_exiting) return;
            _exiting = true;
            try
            {
                Hide();
                _tray.Visible = false;
                _owner.ExitFromBackground();
            }
            finally { _exiting = false; }
        }

        private void OnTick(object sender, EventArgs e)
        {
            float target = _hover ? 1f : 0f;
            _hoverAnim += (target - _hoverAnim) * 0.24f;
            double now = _clock.Elapsed.TotalSeconds;
            if (Math.Abs(now - _lastPaint) >= 0.055)
            {
                _lastPaint = now;
                if (Visible) Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.ScaleTransform(_scale, _scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            RectangleF full = new RectangleF(0f, 0f, BaseW, BaseH);
            double pulse = 0.77 + 0.23 * Math.Sin(_clock.Elapsed.TotalSeconds * 3.1);
            Color accent = _owner.BackgroundAccent;
            using (GraphicsPath path = Draw.RoundRect(full, 17f))
            {
                using (LinearGradientBrush bg = new LinearGradientBrush(full,
                    Palette.Mix(Color.FromArgb(22, 31, 51), accent, 0.07f + _hoverAnim * 0.06f),
                    Color.FromArgb(12, 20, 36), 110f))
                    g.FillPath(bg, path);
                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                Draw.FillGlow(g, 38f, 45f, 92f, accent, (int)(38 + _hoverAnim * 18));
                g.Restore(state);
                using (Pen border = new Pen(Palette.Alpha(Palette.Mix(accent, Color.White, _hoverAnim * 0.2f), (int)(120 + _hoverAnim * 85)), 1.2f))
                    g.DrawPath(border, path);
            }
            if (_icon != null)
                g.DrawIcon(_icon, new Rectangle(18, 15, 32, 32));
            else
                using (SolidBrush dot = new SolidBrush(accent)) g.FillEllipse(dot, 25f, 22f, 18f, 18f);
            Draw.Text(g, "WuWa Switch", TitleFont, Palette.Text, 62f, 11f);
            Draw.Text(g, "后台运行中 · 点击恢复 · 右键退出", DetailFont, Palette.TextSoft, 62f, 34f);
            using (SolidBrush glow = new SolidBrush(Palette.Alpha(accent, (int)(90 * pulse))))
                g.FillEllipse(glow, 294f, 21f, 17f, 17f);
            using (SolidBrush dot = new SolidBrush(Palette.Alpha(Palette.Mix(accent, Color.White, 0.12f), (int)(220 * pulse + 25))))
                g.FillEllipse(dot, 298.5f, 25.5f, 8f, 8f);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _hover = true;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            Cursor = Cursors.Default;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left) RestoreOwner();
            else if (e.Button == MouseButtons.Right) _menu.Show(this, e.Location);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop(); _timer.Dispose();
                try { _tray.Visible = false; _tray.Dispose(); } catch { }
                try { _menu.Dispose(); } catch { }
                if (_icon != null) { if (Icon == _icon) Icon = null; _icon.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}
