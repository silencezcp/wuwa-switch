using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace WuWaSwitch
{
    /// <summary>
    /// WebDAV cloud-sync settings for the gacha archive, drawn as the same borderless
    /// rounded dark card as the predownload/update windows: custom painted field boxes,
    /// animated checkbox, accent pill buttons, inline status panel and top-right close.
    /// Native TextBox controls stay on top of the painted field boxes so IME, paste and
    /// password masking remain reliable.
    /// </summary>
    internal sealed class WebDavForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        private const float DesignW = 1280f;
        private const float DesignH = 760f;

        private const string CredentialNote =
            "坚果云：账户信息 → 设置 → 第三方应用管理 → 添加应用密码；密码经 DPAPI 加密保存在本机，不会明文写入。";
        private const string DefaultStatus =
            "填写配置后点「测试连接」验证；「立即同步」会先合并远端记录再上传，不会覆盖本地数据。";

        private static readonly string[] FieldLabels = { "服务器地址", "远端目录", "账号（邮箱）", "应用密码" };
        private static readonly string[] FieldHints = { "https://dav.jianguoyun.com/dav/", "wuwa-gacha", "注册邮箱", "第三方应用密码（不是登录密码）" };
        private static readonly string[] ButtonLabels = { "测试连接", "立即同步", "从远端恢复", "关闭" };
        private static readonly float[] ButtonX = { 56f, 228f, 400f, 592f };
        private static readonly float[] ButtonW = { 160f, 160f, 180f, 120f };

        private readonly GachaService _service;
        private readonly string _gachaRoot;
        private readonly float _scale;
        private readonly float _w;
        private readonly float _h;

        private readonly Font _fontTitle;
        private readonly Font _fontSub;
        private readonly Font _fontLabel;
        private readonly Font _fontInput;
        private readonly Font _fontButton;
        private readonly Font _fontNote;
        private readonly Font _fontStatus;

        private readonly TextBox[] _boxes = new TextBox[4];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly System.Windows.Forms.Timer _timer;
        private readonly float[] _btnHover = new float[4];

        private bool _autoSync;
        private bool _busy;
        private bool _previewMode;
        private string _statusText = DefaultStatus;
        private int _statusKind; // 0 idle, 1 busy, 2 success, 3 error
        private int _focusedField = -1;
        private double _lastFrame;

        // Interaction / animation.
        private float _appear;
        private float _closeHover;
        private float _checkHover;
        private bool _mouseClose;
        private bool _mouseCheck;
        private int _mouseButton = -1;
        private bool _pressClose;
        private bool _pressCheck;
        private int _pressButton = -1;

        private static readonly Color BgA = Color.FromArgb(21, 29, 50);
        private static readonly Color BgB = Color.FromArgb(7, 11, 23);
        private static readonly Color Field = Color.FromArgb(14, 21, 38);
        private static readonly Color Panel = Color.FromArgb(11, 17, 31);
        private static readonly Color Accent = Color.FromArgb(86, 214, 240);
        private static readonly Color Accent2 = Color.FromArgb(116, 150, 255);

        private static Font MakeFont(float pixels, FontStyle style, float scale)
        {
            try { return new Font("Microsoft YaHei UI", pixels * scale, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, pixels * scale, style, GraphicsUnit.Pixel); }
        }

        private float S(float v) { return v * _scale; }

        public WebDavForm(GachaService service, string gachaRoot)
        {
            _service = service;
            _gachaRoot = gachaRoot;
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero))
                _scale = Math.Max(1f, screen.DpiX / 96f);
            _w = S(DesignW);
            _h = S(DesignH);

            _fontTitle = MakeFont(24f, FontStyle.Bold, _scale);
            _fontSub = MakeFont(11.5f, FontStyle.Regular, _scale);
            _fontLabel = MakeFont(13f, FontStyle.Regular, _scale);
            _fontInput = MakeFont(14f, FontStyle.Regular, _scale);
            _fontButton = MakeFont(13.5f, FontStyle.Bold, _scale);
            _fontNote = MakeFont(11.5f, FontStyle.Regular, _scale);
            _fontStatus = MakeFont(13.5f, FontStyle.Regular, _scale);

            Text = "抽卡云同步 · WebDAV";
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
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            WebDavSettings s = WebDavSettingsStore.Load(gachaRoot);
            _autoSync = s.AutoSync;
            MakeText(0, s.Url, false);
            MakeText(1, s.RemoteDir, false);
            MakeText(2, s.Username, false);
            MakeText(3, s.Password, true);

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 33;
            _timer.Tick += OnTick;
            _lastFrame = _clock.Elapsed.TotalSeconds;
            Shown += delegate
            {
                _lastFrame = _clock.Elapsed.TotalSeconds;
                _timer.Start();
            };
        }

        private TextBox MakeText(int index, string text, bool password)
        {
            int fieldIndex = index;
            RectangleF field = FieldRect(index);
            TextBox box = new TextBox();
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Field;
            box.ForeColor = Palette.Text;
            box.Font = _fontInput;
            box.AutoSize = false;
            box.Location = new Point((int)Math.Round(field.X + S(16f)), (int)Math.Round(field.Y + S(8f)));
            box.Size = new Size((int)Math.Round(field.Width - S(32f)), (int)Math.Round(S(28f)));
            box.Text = text ?? "";
            box.UseSystemPasswordChar = password;
            box.TabIndex = index;
            box.Enter += delegate { _focusedField = fieldIndex; Invalidate(); };
            box.Leave += delegate
            {
                if (_focusedField == fieldIndex) { _focusedField = -1; Invalidate(); }
            };
            Controls.Add(box);
            _boxes[index] = box;
            return box;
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
            }
            base.Dispose(disposing);
            if (disposing)
            {
                _fontTitle.Dispose();
                _fontSub.Dispose();
                _fontLabel.Dispose();
                _fontInput.Dispose();
                _fontButton.Dispose();
                _fontNote.Dispose();
                _fontStatus.Dispose();
            }
        }

        // ---- geometry ------------------------------------------------------------------

        private RectangleF CloseRect()
        {
            return new RectangleF(_w - S(60f), S(24f), S(34f), S(34f));
        }

        private RectangleF FieldRect(int index)
        {
            return new RectangleF(S(56f), S(140f + index * 90f), S(1168f), S(44f));
        }

        private RectangleF ButtonRect(int index)
        {
            return new RectangleF(S(ButtonX[index]), S(568f), S(ButtonW[index]), S(46f));
        }

        private RectangleF CheckRect()
        {
            return new RectangleF(S(56f), S(486f), S(20f), S(20f));
        }

        private RectangleF CheckRowRect()
        {
            return new RectangleF(S(52f), S(478f), S(420f), S(34f));
        }

        private RectangleF NoteRect()
        {
            return new RectangleF(S(56f), S(522f), S(1168f), S(28f));
        }

        private RectangleF StatusPanelRect()
        {
            return new RectangleF(S(56f), S(644f), S(1168f), S(72f));
        }

        private Color ButtonAccent(int index)
        {
            if (index == 0) return Palette.Amber;
            if (index == 1) return Palette.Success;
            if (index == 2) return Palette.GlB;
            return Palette.Muted;
        }

        private bool IsButtonEnabled(int index)
        {
            return index == 3 || !_busy;
        }

        private int HitButton(Point point)
        {
            for (int i = 0; i < 4; i++)
                if (ButtonRect(i).Contains(point)) return i;
            return -1;
        }

        // ---- interaction ---------------------------------------------------------------

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouseClose = CloseRect().Contains(e.Location);
            _mouseCheck = CheckRowRect().Contains(e.Location);
            _mouseButton = HitButton(e.Location);
            bool hand = _mouseClose || _mouseCheck || (_mouseButton >= 0 && IsButtonEnabled(_mouseButton));
            Cursor = hand ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _mouseClose = false;
            _mouseCheck = false;
            _mouseButton = -1;
            _pressClose = false;
            _pressCheck = false;
            _pressButton = -1;
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (CloseRect().Contains(e.Location)) { _pressClose = true; return; }
            int button = HitButton(e.Location);
            if (button >= 0)
            {
                if (IsButtonEnabled(button)) _pressButton = button;
                return;
            }
            if (CheckRowRect().Contains(e.Location)) { _pressCheck = true; return; }
            // Drag the borderless card by its background.
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            bool close = _pressClose && CloseRect().Contains(e.Location);
            int pressed = _pressButton;
            bool button = pressed >= 0 && pressed == HitButton(e.Location) && IsButtonEnabled(pressed);
            bool toggle = _pressCheck && CheckRowRect().Contains(e.Location);
            _pressClose = false;
            _pressCheck = false;
            _pressButton = -1;
            if (close) { Close(); return; }
            if (button) { ClickAction(pressed); return; }
            if (toggle)
            {
                _autoSync = !_autoSync;
                Invalidate();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
            else if (e.KeyCode == Keys.Space && !(ActiveControl is TextBoxBase))
            {
                _autoSync = !_autoSync;
                Invalidate();
                e.Handled = true;
            }
        }

        private void ClickAction(int button)
        {
            if (button == 0) RunAction("test");
            else if (button == 1) RunAction("sync");
            else if (button == 2) RunAction("restore");
            else Close();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
            Invalidate();
        }

        private void RunAction(string action)
        {
            if (_busy) return;
            WebDavSettings s = new WebDavSettings();
            s.Url = (_boxes[0].Text ?? "").Trim().TrimEnd('/');
            s.RemoteDir = String.IsNullOrWhiteSpace(_boxes[1].Text) ? "wuwa-gacha" : _boxes[1].Text.Trim().Trim('/');
            s.Username = (_boxes[2].Text ?? "").Trim();
            s.Password = _boxes[3].Text ?? "";
            s.AutoSync = _autoSync;

            if (String.IsNullOrWhiteSpace(s.Url) || String.IsNullOrWhiteSpace(s.Username) || String.IsNullOrWhiteSpace(s.Password))
            {
                SetStatus("请先填写服务器地址、账号与应用密码。", 3);
                return;
            }
            if (!Uri.IsWellFormedUriString(s.Url, UriKind.Absolute) ||
                (!s.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                 !s.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            {
                SetStatus("服务器地址无效，需以 https:// 或 http:// 开头。", 3);
                return;
            }

            // Persist settings (encrypted password) before any network work.
            try { WebDavSettingsStore.Save(_gachaRoot, s); }
            catch (Exception ex)
            {
                SetStatus("保存 WebDAV 设置失败：" + ex.Message, 3);
                return;
            }
            SetBusy(true);
            SetStatus(action == "test" ? "正在测试连接…" : (action == "restore" ? "正在从远端恢复…" : "正在同步到 WebDAV…"), 1);

            Thread worker = new Thread(delegate()
            {
                WebDavSyncResult result;
                try
                {
                    WebDavGachaSync sync = new WebDavGachaSync(s, new HttpWebDavTransport(), _service, null, 0);
                    result = action == "test" ? sync.TestConnection() : (action == "restore" ? sync.Restore() : sync.Sync());
                    if (result.Success && action == "sync")
                    {
                        WebDavSettings latest = WebDavSettingsStore.Load(_gachaRoot);
                        latest.LastSyncAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
                        WebDavSettingsStore.Save(_gachaRoot, latest);
                    }
                }
                catch (Exception ex)
                {
                    result = new WebDavSyncResult();
                    result.Message = ex.Message;
                }
                if (IsDisposed) return;
                try { BeginInvoke(new Action(delegate { OnDone(result); })); } catch { }
            });
            worker.IsBackground = true;
            worker.Name = "WuWaSwitch.WebDavUi";
            worker.Start();
        }

        private void OnDone(WebDavSyncResult result)
        {
            if (IsDisposed || Disposing || !Visible) return;
            SetBusy(false);
            string detail = result.Details.Count > 0 ? "\n" + String.Join("\n", result.Details.Take(6).ToArray()) : "";
            SetStatus((result.Success ? "成功：" : "失败：") + result.Message, result.Success ? 2 : 3);
            if (!result.Success)
            {
                try
                {
                    ModernMessageBox.Show(this, result.Message + detail, "WebDAV 未完成",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                catch { }
            }
        }

        private void SetStatus(string text, int kind)
        {
            if (IsDisposed || !IsHandleCreated) return;
            Action apply = delegate
            {
                _statusText = text ?? "";
                _statusKind = kind;
                Invalidate();
            };
            if (InvokeRequired)
            {
                try { BeginInvoke(apply); } catch { }
            }
            else apply();
        }

        public static void Preview(string path)
        {
            string root = Path.Combine(Path.GetTempPath(), "wuwa-webdav-preview-" + Guid.NewGuid().ToString("N"));
            try
            {
                GachaArchiveStore store = new GachaArchiveStore(root);
                GachaService service = new GachaService(store, null, null);
                using (WebDavForm form = new WebDavForm(service, store.RootDir))
                {
                    form._previewMode = true;
                    form._autoSync = true;
                    form._boxes[0].Text = "https://dav.jianguoyun.com/dav/";
                    form._boxes[1].Text = "wuwa-gacha";
                    form._boxes[2].Text = "player@example.com";
                    form._boxes[3].Text = "sample-app-password";
                    form._focusedField = 0;
                    int width = (int)Math.Round(form._w), height = (int)Math.Round(form._h);
                    using (Bitmap bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(bitmap))
                        {
                            g.Clear(Color.Transparent);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                            using (GraphicsPath clip = Draw.RoundRect(0f, 0f, width, height, form.S(20f)))
                                g.SetClip(clip);
                            form.Render(g, 2.4);
                        }
                        bitmap.Save(path, ImageFormat.Png);
                    }
                }
            }
            finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
        }

        // ---- animation -----------------------------------------------------------------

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
            if (Animate(ref _closeHover, _mouseClose ? 1f : 0f, ease)) dirty = true;
            if (Animate(ref _checkHover, _mouseCheck ? 1f : 0f, ease)) dirty = true;
            for (int i = 0; i < 4; i++)
            {
                float target = (_mouseButton == i && IsButtonEnabled(i)) ? 1f : 0f;
                if (Animate(ref _btnHover[i], target, ease)) dirty = true;
            }
            if (_busy) dirty = true;
            if (dirty) Invalidate();
        }

        private static bool Animate(ref float value, float target, float ease)
        {
            if (Math.Abs(target - value) <= 0.002f)
            {
                if (value == target) return false;
                value = target;
                return true;
            }
            value += (target - value) * ease;
            return true;
        }

        // ---- rendering -----------------------------------------------------------------

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Fully custom painted to avoid a light flash on the borderless card.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Render(e.Graphics, _clock.Elapsed.TotalSeconds);
        }

        private void Render(Graphics g, double now)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            RectangleF frame = new RectangleF(0f, 0f, _w, _h);

            using (LinearGradientBrush bg = new LinearGradientBrush(frame, BgA, BgB, 102f))
                g.FillRectangle(bg, frame);
            Draw.FillGlow(g, _w * 0.76f, -_h * 0.10f, _w * 0.56f, Accent, 44);
            Draw.FillGlow(g, _w * 0.05f, _h * 1.02f, _w * 0.40f, Accent2, 16);

            using (LinearGradientBrush top = new LinearGradientBrush(new RectangleF(0f, 0f, _w, S(3f)),
                Palette.Alpha(Accent, 238), Palette.Alpha(Accent2, 46), 0f))
                g.FillRectangle(top, 0f, 0f, _w, S(3f));
            Draw.StrokeRounded(g, new RectangleF(0.6f, 0.6f, _w - 1.2f, _h - 1.2f), S(20f), Palette.Alpha(Accent, 96), 1.1f);

            // Header badge + title.
            RectangleF badge = new RectangleF(S(56f), S(28f), S(46f), S(46f));
            float bx = badge.X + badge.Width / 2f, by = badge.Y + badge.Height / 2f;
            Draw.FillGlow(g, bx, by, S(42f), Accent, 48);
            Draw.FillRounded(g, badge, S(23f), Palette.Alpha(Accent, 30));
            Draw.StrokeRounded(g, badge, S(23f), Palette.Alpha(Accent, 150), S(1.15f));
            DrawSyncGlyph(g, bx, by, S(1.15f), Palette.Mix(Accent, Color.White, 0.35f));

            Draw.Text(g, "抽卡云同步", _fontTitle, Palette.Text, S(118f), S(23f));
            Draw.Text(g, "GACHA CLOUD SYNC  /  WEBDAV  ·  与你自己的网盘同步", _fontSub, Palette.Muted, S(120f), S(62f));

            // Top-right close glyph.
            RectangleF close = CloseRect();
            if (_closeHover > 0.01f)
                Draw.FillRounded(g, close, S(14f), Palette.Alpha(Palette.Danger, (int)(34f + _closeHover * 70f)));
            Color cc = Palette.Mix(Palette.Muted, Palette.Danger, _closeHover * 0.85f);
            float cx = close.X + close.Width / 2f, cy = close.Y + close.Height / 2f;
            using (Pen pen = new Pen(cc, S(1.55f)))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - S(5.4f), cy - S(5.4f), cx + S(5.4f), cy + S(5.4f));
                g.DrawLine(pen, cx + S(5.4f), cy - S(5.4f), cx - S(5.4f), cy + S(5.4f));
            }

            // Fields: label + rounded field box; native TextBoxes sit inside them.
            for (int i = 0; i < 4; i++)
            {
                Draw.Text(g, FieldLabels[i], _fontLabel, Palette.Mix(Palette.Muted, Palette.Text, 0.35f),
                    S(56f), S(112f + i * 90f));
                RectangleF field = FieldRect(i);
                Draw.FillRounded(g, field, S(12f), Field);
                bool focused = _focusedField == i && !_previewMode;
                Color border = focused ? Palette.Alpha(Accent, 175) : Palette.Alpha(Palette.Faint, 86);
                Draw.StrokeRounded(g, field, S(12f), border, focused ? S(1.3f) : S(1f));
            }
            if (_previewMode) DrawPreviewInputs(g);

            // Auto-sync checkbox row.
            if (_checkHover > 0.01f)
                Draw.FillRounded(g, CheckRowRect(), S(10f), Palette.Alpha(Accent, (int)(13f + _checkHover * 10f)));
            RectangleF check = CheckRect();
            if (_autoSync)
            {
                using (GraphicsPath cp = Draw.RoundRect(check, S(6f)))
                using (LinearGradientBrush fill = new LinearGradientBrush(check,
                    Palette.Alpha(Palette.Mix(Accent, Color.White, 0.10f), 92),
                    Palette.Alpha(Accent2, 66), 45f))
                    g.FillPath(fill, cp);
                Draw.StrokeRounded(g, check, S(6f), Palette.Alpha(Palette.Mix(Accent, Color.White, 0.20f), 205), S(1.2f));
                using (Pen tick = new Pen(Palette.Mix(Accent, Color.White, 0.62f), S(2.3f)))
                {
                    tick.StartCap = LineCap.Round; tick.EndCap = LineCap.Round; tick.LineJoin = LineJoin.Round;
                    g.DrawLines(tick, new PointF[]
                    {
                        new PointF(check.X + S(4.7f), check.Y + S(10.2f)),
                        new PointF(check.X + S(8.4f), check.Y + S(14.0f)),
                        new PointF(check.X + S(15.3f), check.Y + S(6.0f))
                    });
                }
            }
            else
            {
                Draw.FillRounded(g, check, S(6f), Field);
                Draw.StrokeRounded(g, check, S(6f), Palette.Alpha(Palette.Faint, (int)(130f + _checkHover * 80f)), S(1.15f));
            }
            Draw.Text(g, "启用自动同步（抽卡数据更新后提示并同步）", _fontLabel,
                Palette.Mix(Palette.Muted, Palette.Text, 0.38f + _checkHover * 0.22f), S(86f), S(488f));

            // Credential storage note.
            using (SolidBrush noteBrush = new SolidBrush(Palette.Muted))
            using (StringFormat noteFmt = new StringFormat(StringFormat.GenericTypographic))
            {
                noteFmt.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(CredentialNote, _fontNote, noteBrush, NoteRect(), noteFmt);
            }

            // Action buttons (pill style, accent tinted).
            for (int i = 0; i < 4; i++) DrawButton(g, i);

            // Inline status panel with state glyph / spinner.
            RectangleF status = StatusPanelRect();
            Draw.FillRounded(g, status, S(14f), Panel);
            Draw.StrokeRounded(g, status, S(14f), Palette.Alpha(Palette.Faint, 72), S(1f));
            Color statusColor = _statusKind == 3 ? Palette.Danger :
                (_statusKind == 2 ? Palette.Success : (_statusKind == 1 ? Accent : Palette.Muted));
            float ix = status.X + S(24f), iy = status.Y + status.Height / 2f;
            float ir = S(7.5f);
            if (_statusKind == 1 && _busy)
            {
                using (Pen ring = new Pen(Palette.Alpha(statusColor, 55), S(1.8f))) g.DrawEllipse(ring, ix - ir, iy - ir, ir * 2f, ir * 2f);
                using (Pen spin = new Pen(Palette.Alpha(statusColor, 235), S(1.9f)))
                {
                    spin.StartCap = LineCap.Round; spin.EndCap = LineCap.Round;
                    float start = (float)((now * 300.0) % 360.0);
                    g.DrawArc(spin, ix - ir, iy - ir, ir * 2f, ir * 2f, start, 110f);
                }
            }
            else if (_statusKind == 2)
            {
                using (SolidBrush halo = new SolidBrush(Palette.Alpha(Palette.Success, 36))) g.FillEllipse(halo, ix - S(8f), iy - S(8f), S(16f), S(16f));
                using (Pen tick = new Pen(Palette.Success, S(1.7f)))
                {
                    tick.StartCap = LineCap.Round; tick.EndCap = LineCap.Round; tick.LineJoin = LineJoin.Round;
                    g.DrawLines(tick, new PointF[]
                    {
                        new PointF(ix - S(3.6f), iy + S(0.3f)),
                        new PointF(ix - S(0.9f), iy + S(3.1f)),
                        new PointF(ix + S(4.0f), iy - S(2.8f))
                    });
                }
            }
            else if (_statusKind == 3)
            {
                using (SolidBrush halo = new SolidBrush(Palette.Alpha(Palette.Danger, 36))) g.FillEllipse(halo, ix - S(8f), iy - S(8f), S(16f), S(16f));
                using (Pen cross = new Pen(Palette.Danger, S(1.7f)))
                {
                    cross.StartCap = LineCap.Round; cross.EndCap = LineCap.Round;
                    g.DrawLine(cross, ix - S(3.2f), iy - S(3.2f), ix + S(3.2f), iy + S(3.2f));
                    g.DrawLine(cross, ix + S(3.2f), iy - S(3.2f), ix - S(3.2f), iy + S(3.2f));
                }
            }
            else
            {
                using (SolidBrush halo = new SolidBrush(Palette.Alpha(Palette.Muted, 34))) g.FillEllipse(halo, ix - S(8f), iy - S(8f), S(16f), S(16f));
                using (SolidBrush dot = new SolidBrush(Palette.Mix(Palette.Muted, Palette.Text, 0.25f)))
                    g.FillEllipse(dot, ix - S(2.6f), iy - S(2.6f), S(5.2f), S(5.2f));
            }
            Color textColor = _statusKind == 3 ? Palette.Mix(Palette.Danger, Palette.Text, 0.36f) :
                (_statusKind == 2 ? Palette.Mix(Palette.Success, Palette.Text, 0.36f) : Palette.TextSoft);
            using (SolidBrush statusBrush = new SolidBrush(textColor))
            using (StringFormat statusFmt = new StringFormat(StringFormat.GenericTypographic))
            {
                statusFmt.Trimming = StringTrimming.EllipsisCharacter;
                RectangleF textRect = new RectangleF(status.X + S(46f), status.Y + S(26f), status.Width - S(66f), S(26f));
                g.DrawString(_statusText ?? "", _fontStatus, statusBrush, textRect, statusFmt);
            }
        }

        private void DrawPreviewInputs(Graphics g)
        {
            for (int i = 0; i < 4; i++)
            {
                string text = _boxes[i].Text ?? "";
                RectangleF field = FieldRect(i);
                string shown;
                Color color;
                if (text.Length > 0)
                {
                    shown = i == 3 ? new string('•', Math.Min(18, text.Length)) : text;
                    color = Palette.Text;
                }
                else
                {
                    shown = FieldHints[i];
                    color = Palette.Muted;
                }
                Draw.Text(g, shown, _fontInput, color, field.X + S(18f), field.Y + S(11f));
            }
        }

        private void DrawButton(Graphics g, int index)
        {
            RectangleF rect = ButtonRect(index);
            Color accent = ButtonAccent(index);
            bool enabled = IsButtonEnabled(index);
            float hover = _btnHover[index];
            float press = _pressButton == index ? S(1.2f) : 0f;
            RectangleF r = new RectangleF(rect.X, rect.Y + press, rect.Width, rect.Height);

            int fillAlpha = enabled ? (int)(28f + hover * 30f) : 14;
            int borderAlpha = enabled ? (int)(92f + hover * 85f) : 48;
            using (GraphicsPath path = Draw.RoundRect(r, S(14f)))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(r,
                    Palette.Alpha(Palette.Mix(accent, Color.White, 0.12f), Math.Min(255, fillAlpha + 10)),
                    Palette.Alpha(accent, Math.Max(8, fillAlpha - 8)), 90f))
                    g.FillPath(fill, path);
                using (Pen border = new Pen(Palette.Alpha(accent, borderAlpha), S(1.1f)))
                    g.DrawPath(border, path);
            }
            Color labelColor = enabled
                ? Palette.Mix(accent, Palette.Text, 0.62f + hover * 0.16f)
                : Palette.Alpha(Palette.Muted, 155);
            Draw.TextCenter(g, ButtonLabels[index], _fontButton, labelColor, r);
        }

        private static void DrawSyncGlyph(Graphics g, float cx, float cy, float s, Color color)
        {
            float r = 9.2f * s;
            using (Pen pen = new Pen(color, 2.0f * s))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawArc(pen, cx - r, cy - r, r * 2f, r * 2f, -68f, 118f);
                g.DrawArc(pen, cx - r, cy - r, r * 2f, r * 2f, 112f, 118f);
            }
            DrawArrowHead(g, cx, cy, r, 50f, color, s);
            DrawArrowHead(g, cx, cy, r, 230f, color, s);
        }

        private static void DrawArrowHead(Graphics g, float cx, float cy, float r, float angleDeg, Color color, float s)
        {
            double rad = angleDeg * Math.PI / 180d;
            float px = cx + (float)Math.Cos(rad) * r;
            float py = cy + (float)Math.Sin(rad) * r;
            // Clockwise tangent at the arc end: arrow points along the travel direction.
            float tx = -(float)Math.Sin(rad), ty = (float)Math.Cos(rad);
            float nx = (float)Math.Cos(rad), ny = (float)Math.Sin(rad);
            float len = 4.8f * s, half = 3.1f * s;
            PointF tip = new PointF(px + tx * len, py + ty * len);
            PointF b1 = new PointF(px + nx * half, py + ny * half);
            PointF b2 = new PointF(px - nx * half, py - ny * half);
            using (SolidBrush brush = new SolidBrush(color))
                g.FillPolygon(brush, new PointF[] { tip, b1, b2 });
        }
    }
}
