using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WuWaSwitch
{
    /// <summary>
    /// Drop-in replacement for MessageBox.Show that renders the tool's own dark, rounded dialog.
    /// Kept signature-compatible so every existing call site only needs a class name change.
    /// </summary>
    internal static class ModernMessageBox
    {
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return Show(null, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);
        }

        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return Show(owner, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);
        }

        public static DialogResult Show(IWin32Window owner, string text, string caption,
            MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
        {
            using (ModernDialogForm form = new ModernDialogForm(text ?? "", caption ?? "", buttons, icon, defaultButton))
            {
                if (owner == null)
                {
                    form.StartPosition = FormStartPosition.CenterScreen;
                    return form.ShowDialog();
                }
                form.StartPosition = FormStartPosition.CenterParent;
                return form.ShowDialog(owner);
            }
        }
    }

    internal sealed class ModernDialogForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        private sealed class DlgButton
        {
            public string Text;
            public DialogResult Result;
            public int Slot;
            public bool Primary;
            public RectangleF Rect;
            public float Hover;
        }

        private readonly float _scale;
        private readonly string _text;
        private readonly string _caption;
        private readonly MessageBoxIcon _icon;
        private readonly Color _accent;
        private readonly string _glyph;
        private readonly int _defaultSlot;
        private readonly List<DlgButton> _buttons = new List<DlgButton>();
        private readonly Font _titleFont;
        private readonly Font _bodyFont;
        private readonly Font _buttonFont;
        private readonly Font _glyphFont;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;
        private float _appear;
        private float _closeHover;
        private bool _hoverClose;
        private bool _pressClose;
        private int _hoverIndex = -1;
        private int _pressIndex = -1;
        private float _w, _h;
        private float _contentHeight;
        private float _textHeight;
        private float _scroll;
        private RectangleF _contentRect;
        private RectangleF _closeRect;
        private RectangleF _badgeRect;

        private static Font Make(float pixels, FontStyle style, float scale)
        {
            try { return new Font("Microsoft YaHei UI", pixels * scale, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, pixels * scale, style, GraphicsUnit.Pixel); }
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        public ModernDialogForm(string text, string caption, MessageBoxButtons buttons,
            MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
        {
            _text = String.IsNullOrEmpty(text) ? "" : text.Replace("\r\n", "\n").Replace('\r', '\n');
            _caption = String.IsNullOrEmpty(caption) ? "鸣潮 · 双服切换台" : caption;
            _icon = icon;
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero)) _scale = Math.Max(1f, screen.DpiX / 96f);
            float s = _scale;

            switch (icon)
            {
                case MessageBoxIcon.Error: _accent = Palette.Danger; _glyph = "×"; break;
                case MessageBoxIcon.Warning: _accent = Palette.Amber; _glyph = "!"; break;
                case MessageBoxIcon.Question: _accent = Color.FromArgb(83, 226, 210); _glyph = "?"; break;
                case MessageBoxIcon.Information: _accent = Palette.GlB; _glyph = "i"; break;
                default: _accent = Palette.GlB; _glyph = "i"; break;
            }

            _titleFont = Make(18f, FontStyle.Bold, s);
            _bodyFont = Make(13.5f, FontStyle.Regular, s);
            _buttonFont = Make(13.5f, FontStyle.Bold, s);
            _glyphFont = Make(21f, FontStyle.Bold, s);

            _defaultSlot = defaultButton == MessageBoxDefaultButton.Button3 ? 3 :
                defaultButton == MessageBoxDefaultButton.Button2 ? 2 : 1;

            switch (buttons)
            {
                case MessageBoxButtons.OKCancel:
                    AddButton("取消", DialogResult.Cancel, 2, false);
                    AddButton("确定", DialogResult.OK, 1, true);
                    break;
                case MessageBoxButtons.YesNo:
                    AddButton("取消", DialogResult.No, 2, false);
                    AddButton("确认", DialogResult.Yes, 1, true);
                    break;
                case MessageBoxButtons.YesNoCancel:
                    AddButton("取消", DialogResult.Cancel, 3, false);
                    AddButton("否", DialogResult.No, 2, false);
                    AddButton("确认", DialogResult.Yes, 1, true);
                    break;
                case MessageBoxButtons.RetryCancel:
                    AddButton("取消", DialogResult.Cancel, 2, false);
                    AddButton("重试", DialogResult.Retry, 1, true);
                    break;
                case MessageBoxButtons.AbortRetryIgnore:
                    AddButton("忽略", DialogResult.Ignore, 3, false);
                    AddButton("重试", DialogResult.Retry, 2, false);
                    AddButton("中止", DialogResult.Abort, 1, true);
                    break;
                default:
                    AddButton("确定", DialogResult.OK, 1, true);
                    break;
            }

            float baseWidth = 470f;
            if (_text.Length > 240) baseWidth = 700f;
            else if (_text.Length > 120) baseWidth = 620f;
            else if (_text.Length > 60) baseWidth = 550f;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            _w = Math.Min(baseWidth * s, area.Width * 0.86f);

            float textWidth = _w - 64f * s;
            using (Graphics measure = Graphics.FromHwnd(IntPtr.Zero))
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                SizeF size = measure.MeasureString(_text, _bodyFont, (int)Math.Round(textWidth), sf);
                _textHeight = Math.Max(24f * s, size.Height);
                _contentHeight = Math.Max(40f * s, size.Height + 30f * s);
            }
            float viewHeight = Clamp(_contentHeight, 76f * s, area.Height * 0.58f);
            _h = 78f * s + viewHeight + 80f * s;
            _h = Math.Min(_h, area.Height * 0.9f);
            viewHeight = _h - 78f * s - 80f * s;

            _badgeRect = new RectangleF(28f * s, 22f * s, 40f * s, 40f * s);
            _closeRect = new RectangleF(_w - 46f * s, 22f * s, 30f * s, 30f * s);
            _contentRect = new RectangleF(32f * s, 88f * s, textWidth, viewHeight - 20f * s);
            float footerY = _h - 80f * s;

            float right = _w - 28f * s;
            for (int i = _buttons.Count - 1; i >= 0; i--)
            {
                DlgButton b = _buttons[i];
                float width;
                using (Graphics measure = Graphics.FromHwnd(IntPtr.Zero))
                    width = Math.Max(112f * s, measure.MeasureString(b.Text, _buttonFont, 1000, StringFormat.GenericTypographic).Width + 44f * s);
                b.Rect = new RectangleF(right - width, footerY + 19f * s, width, 42f * s);
                right -= width + 12f * s;
            }

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size((int)Math.Round(_w), (int)Math.Round(_h));
            BackColor = Palette.BgBottom;
            Text = _caption;
            KeyPreview = true;
            DoubleBuffered = true;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            Opacity = 0.02;

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 25;
            _timer.Tick += OnTick;
            _lastFrame = _clock.Elapsed.TotalSeconds;
        }

        /// <summary>Development helper: renders a dialog straight to a transparent PNG.</summary>
        public static void SavePreview(string path, string variant)
        {
            string text, caption;
            MessageBoxButtons buttons = MessageBoxButtons.OK;
            MessageBoxIcon icon = MessageBoxIcon.Information;
            MessageBoxDefaultButton def = MessageBoxDefaultButton.Button1;
            switch (variant)
            {
                case "question":
                    caption = "下载 HD 画质资源";
                    text = "国服客户端当前只扫描到 0 资源，不能以 -krqlv=hd 启动。\n\n" +
                        "是否现在用本工具内置的官方资源通道下载 HD 资源包？\n" +
                        "· 按官方 index.json 清单逐项校验，只补缺失/大小不符的文件\n" +
                        "· 数据来源：官方启动器 KRApp.conf → index.json → 官方清单，逐文件校验 MD5\n" +
                        "· 只写入 HD 自己的资源目录，不改动已安装的其它档位与游戏文件\n" +
                        "· 可能需要数十 GB 磁盘空间和较长时间，期间请勿关闭工具或启动游戏\n" +
                        "· 请完全退出游戏与官方启动器后再开始";
                    buttons = MessageBoxButtons.YesNo;
                    icon = MessageBoxIcon.Question;
                    def = MessageBoxDefaultButton.Button2;
                    break;
                case "warning":
                    caption = "关闭客户端 / 游戏";
                    text = "即将结束国服游戏客户端及其辅助进程。\n\n" +
                        "· 未保存的游戏进度可能丢失\n" +
                        "· 只结束游戏进程树，不会关闭官方启动器、更新器或反作弊服务\n\n确认要强制关闭游戏吗？";
                    buttons = MessageBoxButtons.YesNo;
                    icon = MessageBoxIcon.Warning;
                    def = MessageBoxDefaultButton.Button2;
                    break;
                case "error":
                    caption = "操作未完成";
                    text = "发生了意外错误：无法读取官方资源配置。\n\n详细信息已写入管理日志。";
                    icon = MessageBoxIcon.Error;
                    break;
                default:
                    caption = "HD 资源已完整";
                    text = "官方清单中的 HD 文件已全部存在，无需下载。";
                    break;
            }
            using (ModernDialogForm form = new ModernDialogForm(text, caption, buttons, icon, def))
            {
                form._appear = 1f;
                form.Opacity = 1.0;
                int w = form.ClientSize.Width, h = form.ClientSize.Height;
                using (Bitmap bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        g.Clear(Color.Transparent);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (GraphicsPath clip = Draw.RoundRect(0f, 0f, form._w, form._h, 18f * form._scale))
                            g.SetClip(clip);
                        form.Render(g);
                        g.ResetClip();
                    }
                    bitmap.Save(path, ImageFormat.Png);
                }
            }
        }

        private void AddButton(string text, DialogResult result, int slot, bool primary)
        {
            DlgButton b = new DlgButton();
            b.Text = text;
            b.Result = result;
            b.Slot = slot;
            b.Primary = primary;
            _buttons.Add(b);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            using (GraphicsPath path = Draw.RoundRect(0f, 0f, _w, _h, 18f * _scale))
                this.Region = new System.Drawing.Region(path);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _timer.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _timer.Dispose();
            _titleFont.Dispose();
            _bodyFont.Dispose();
            _buttonFont.Dispose();
            _glyphFont.Dispose();
            if (this.Region != null) this.Region.Dispose();
            base.OnFormClosed(e);
        }

        private void OnTick(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.1, Math.Max(0.001, now - _lastFrame));
            _lastFrame = now;
            bool dirty = false;
            if (_appear < 0.999f)
            {
                _appear += (1f - _appear) * Math.Min(1f, dt * 15f);
                if (_appear > 0.999f) _appear = 1f;
                Opacity = 0.15 + 0.85 * _appear;
                dirty = true;
            }
            float ease = Math.Min(1f, dt * 15f);
            for (int i = 0; i < _buttons.Count; i++)
            {
                DlgButton b = _buttons[i];
                float target = i == _hoverIndex ? 1f : 0f;
                if (Math.Abs(target - b.Hover) > 0.002f)
                {
                    b.Hover += (target - b.Hover) * ease;
                    dirty = true;
                }
                else b.Hover = target;
            }
            float closeTarget = _hoverClose ? 1f : 0f;
            if (Math.Abs(closeTarget - _closeHover) > 0.002f)
            {
                _closeHover += (closeTarget - _closeHover) * ease;
                dirty = true;
            }
            else _closeHover = closeTarget;
            if (dirty) Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Fully custom painted; suppressing the system background avoids a light flash.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Render(e.Graphics);
        }

        private void Render(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            float s = _scale;
            RectangleF frame = new RectangleF(0f, 0f, _w, _h);

            using (LinearGradientBrush bg = new LinearGradientBrush(frame,
                Color.FromArgb(19, 27, 47), Palette.BgBottom, 90f))
                g.FillRectangle(bg, frame);
            Draw.FillGlow(g, _w * 0.5f, -18f * s, _w * 0.8f, _accent, 42);
            Draw.FillGlow(g, _w * 0.92f, _h * 0.9f, _w * 0.42f, Palette.GlB, 16);

            using (GraphicsPath topPath = new GraphicsPath())
            {
                topPath.AddRectangle(new RectangleF(0f, 0f, _w, 3f * s));
                using (LinearGradientBrush bar = new LinearGradientBrush(new RectangleF(0f, 0f, _w, 3f * s),
                    Palette.Alpha(_accent, 235), Palette.Alpha(Palette.GlB, 60), 0f))
                    g.FillPath(bar, topPath);
            }

            Draw.StrokeRounded(g, new RectangleF(0.6f, 0.6f, _w - 1.2f, _h - 1.2f), 18f * s,
                Palette.Alpha(_accent, 105), 1.1f);

            // Accent badge
            Draw.FillGlow(g, _badgeRect.X + _badgeRect.Width / 2f, _badgeRect.Y + _badgeRect.Height / 2f,
                36f * s, _accent, 62);
            Draw.FillRounded(g, _badgeRect, 20f * s, Palette.Alpha(_accent, 36));
            Draw.StrokeRounded(g, _badgeRect, 20f * s, Palette.Alpha(_accent, 175), 1.2f);
            Draw.TextCenter(g, _glyph, _glyphFont, _accent, _badgeRect);

            RectangleF titleRect = new RectangleF(82f * s, 19f * s, _w - 82f * s - 58f * s, 46f * s);
            using (SolidBrush brush = new SolidBrush(Palette.Text))
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                g.DrawString(_caption, _titleFont, brush, titleRect, sf);
            }

            // Close glyph
            if (_closeHover > 0.01f)
                Draw.FillRounded(g, _closeRect, 15f * s, Palette.Alpha(Palette.Danger, (int)(30f + _closeHover * 80f)));
            Color closeColor = Palette.Mix(Palette.Muted, Palette.Danger, _closeHover * 0.85f);
            float cx = _closeRect.X + _closeRect.Width / 2f, cy = _closeRect.Y + _closeRect.Height / 2f;
            using (Pen pen = new Pen(closeColor, 1.6f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - 5f * s, cy - 5f * s, cx + 5f * s, cy + 5f * s);
                g.DrawLine(pen, cx + 5f * s, cy - 5f * s, cx - 5f * s, cy + 5f * s);
            }

            float headerLine = 78f * s;
            using (Pen pen = new Pen(Palette.Alpha(Palette.Faint, 120), 1f))
                g.DrawLine(pen, 28f * s, headerLine, _w - 28f * s, headerLine);

            // Body text (clipped + scrollable)
            g.SetClip(_contentRect);
            using (SolidBrush brush = new SolidBrush(Palette.Mix(Palette.TextSoft, Palette.Text, 0.35f)))
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                RectangleF textRect = new RectangleF(_contentRect.X, _contentRect.Y - _scroll,
                    _contentRect.Width, _textHeight + 8f * s);
                g.DrawString(_text, _bodyFont, brush, textRect, sf);
            }
            g.ResetClip();

            float maxScroll = Math.Max(0f, _textHeight - _contentRect.Height);
            if (maxScroll > 4f * s)
            {
                float track = _contentRect.Height;
                float thumb = Math.Max(30f * s, track * (track / (_textHeight + 8f * s)));
                float y = _contentRect.Y + (track - thumb) * (_scroll / maxScroll);
                Draw.FillRounded(g, new RectangleF(_w - 14f * s, y, 4f * s, thumb), 2f * s,
                    Palette.Alpha(_accent, 160));
            }

            float footerY = _h - 80f * s;
            using (Pen pen = new Pen(Palette.Alpha(Palette.Faint, 90), 1f))
                g.DrawLine(pen, 28f * s, footerY + 0.5f, _w - 28f * s, footerY + 0.5f);

            foreach (DlgButton b in _buttons) DrawButton(g, b);
        }

        private void DrawButton(Graphics g, DlgButton b)
        {
            float s = _scale;
            RectangleF r = b.Rect;
            Color label;
            if (b.Primary)
            {
                Color c1 = Palette.Mix(_accent, Color.White, 0.04f + b.Hover * 0.14f);
                Color c2 = Palette.Mix(Palette.Mix(_accent, Palette.GlB, 0.38f), Color.White, b.Hover * 0.1f);
                using (GraphicsPath path = Draw.RoundRect(r, 12f * s))
                using (LinearGradientBrush fill = new LinearGradientBrush(r, c1, c2, 90f))
                    g.FillPath(fill, path);
                Draw.FillGlow(g, r.X + r.Width / 2f, r.Bottom, r.Width * 0.62f, _accent,
                    (int)(14f + b.Hover * 24f));
                Draw.StrokeRounded(g, r, 12f * s, Palette.Alpha(Color.White, (int)(50f + b.Hover * 70f)), 1f);
                label = Color.FromArgb(10, 16, 30);
            }
            else
            {
                Draw.FillRounded(g, r, 12f * s, Palette.Alpha(Palette.Text, (int)(16f + b.Hover * 24f)));
                Draw.StrokeRounded(g, r, 12f * s, Palette.Alpha(Palette.Text, (int)(48f + b.Hover * 90f)), 1f);
                label = Palette.Mix(Palette.TextSoft, Palette.Text, b.Hover);
            }
            if (b.Slot == _defaultSlot)
            {
                RectangleF ring = RectangleF.Inflate(r, 3f * s, 3f * s);
                Draw.StrokeRounded(g, ring, 15f * s, Palette.Alpha(_accent, 105), 1.1f);
            }
            Draw.TextCenter(g, b.Text, _buttonFont, label, r);
        }

        private int Hit(Point p)
        {
            for (int i = 0; i < _buttons.Count; i++)
                if (_buttons[i].Rect.Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _hoverIndex = Hit(e.Location);
            _hoverClose = _closeRect.Contains(e.Location);
            Cursor = _hoverIndex >= 0 || _hoverClose ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _pressIndex = Hit(e.Location);
            _pressClose = _closeRect.Contains(e.Location);
            if (_pressIndex < 0 && !_pressClose && e.Y < 78f * _scale)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int hit = Hit(e.Location);
            if (_pressClose && _closeRect.Contains(e.Location)) FinishCancel();
            else if (_pressIndex >= 0 && hit == _pressIndex) Finish(_buttons[hit].Result);
            _pressIndex = -1;
            _pressClose = false;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            float maxScroll = Math.Max(0f, _textHeight - _contentRect.Height);
            if (maxScroll <= 4f * _scale) return;
            _scroll = Clamp(_scroll - e.Delta * 0.6f * _scale, 0f, maxScroll);
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter)
            {
                DlgButton target = null;
                foreach (DlgButton b in _buttons)
                    if (b.Slot == _defaultSlot) { target = b; break; }
                if (target == null && _buttons.Count > 0) target = _buttons[_buttons.Count - 1];
                if (target != null) { Finish(target.Result); return true; }
            }
            if (keyData == Keys.Escape)
            {
                FinishCancel();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void FinishCancel()
        {
            foreach (DlgButton b in _buttons)
                if (b.Result == DialogResult.Cancel) { Finish(DialogResult.Cancel); return; }
            foreach (DlgButton b in _buttons)
                if (b.Result == DialogResult.No) { Finish(DialogResult.No); return; }
            if (_buttons.Count > 0) Finish(_buttons[_buttons.Count - 1].Result);
            else Finish(DialogResult.Cancel);
        }

        private void Finish(DialogResult result)
        {
            DialogResult = result;
            Close();
        }
    }
}
