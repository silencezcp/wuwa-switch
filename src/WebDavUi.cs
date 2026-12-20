using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WuWaSwitch
{
    /// <summary>
    /// WebDAV cloud-sync settings dialog for the gacha archive. Uses standard
    /// WinForms controls over a themed background so credential entry is reliable
    /// (IME, password masking, copy/paste) while matching the app look.
    /// </summary>
    internal sealed class WebDavForm : Form
    {
        private const float BaseW = 720f;
        private const float BaseH = 620f;
        private static readonly Color Gold = Color.FromArgb(255, 201, 131);
        private static readonly Font TitleFont = new Font("Microsoft YaHei UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly Font LabelFont = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        private static readonly Font SmallFont = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        private static readonly Font ButtonFont = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);

        private readonly GachaService _service;
        private readonly string _gachaRoot;
        private readonly TextBox _url;
        private readonly TextBox _dir;
        private readonly TextBox _user;
        private readonly TextBox _pass;
        private readonly CheckBox _auto;
        private readonly Label _status;
        private readonly Label _credentialNote;
        private readonly Button _btnTest;
        private readonly Button _btnSync;
        private readonly Button _btnRestore;
        private readonly Button _btnClose;
        private float _scale = 1f;
        private bool _busy;

        public WebDavForm(GachaService service, string gachaRoot)
        {
            _service = service;
            _gachaRoot = gachaRoot;
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero)) _scale = Math.Max(1f, screen.DpiX / 96f);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size((int)Math.Round(BaseW * _scale), (int)Math.Round(BaseH * _scale));
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Palette.BgBottom;
            Text = "鸣潮 · 抽卡云同步 (WebDAV)";
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            WebDavSettings s = WebDavSettingsStore.Load(gachaRoot);
            _url = MakeText(150f, s.Url, "https://dav.jianguoyun.com/dav/", false);
            _dir = MakeText(222f, s.RemoteDir, "wuwa-gacha", false);
            _user = MakeText(294f, s.Username, "注册邮箱", false);
            _pass = MakeText(366f, s.Password, "第三方应用密码（不是登录密码）", true);

            _auto = new CheckBox();
            _auto.Text = "启用自动同步（抽卡数据更新后提示并同步）";
            _auto.Font = new Font(LabelFont.FontFamily, LabelFont.Size * _scale, LabelFont.Style, GraphicsUnit.Pixel);
            _auto.ForeColor = Palette.TextSoft;
            _auto.BackColor = Color.Transparent;
            _auto.Checked = s.AutoSync;
            _auto.AutoSize = true;
            _auto.Location = new Point((int)(56f * _scale), (int)(438f * _scale));
            Controls.Add(_auto);

            _credentialNote = new Label();
            _credentialNote.Text = "坚果云：账户信息 → 安全选项 → 第三方应用管理 → 添加应用密码；密码经 DPAPI 加密保存在本机，不会明文写入。";
            _credentialNote.Font = new Font(SmallFont.FontFamily, SmallFont.Size * _scale, SmallFont.Style, GraphicsUnit.Pixel);
            _credentialNote.ForeColor = Palette.Muted;
            _credentialNote.BackColor = Color.Transparent;
            _credentialNote.Location = new Point((int)(56f * _scale), (int)(466f * _scale));
            _credentialNote.Size = new Size((int)(608f * _scale), (int)(40f * _scale));
            Controls.Add(_credentialNote);

            _btnTest = MakeButton("测试连接", new RectangleF(56f, 520f, 150f, 52f), Gold, delegate { RunAction("test"); });
            _btnSync = MakeButton("立即同步", new RectangleF(218f, 520f, 150f, 52f), Palette.Success, delegate { RunAction("sync"); });
            _btnRestore = MakeButton("从远端恢复", new RectangleF(380f, 520f, 170f, 52f), Palette.GlB, delegate { RunAction("restore"); });
            _btnClose = MakeButton("关闭", new RectangleF(562f, 520f, 102f, 52f), Palette.Muted, delegate { Close(); });

            _status = new Label();
            _status.Text = "填写配置后点「测试连接」验证；「立即同步」会先合并远端记录再上传，不会覆盖本地数据。";
            _status.Font = new Font(SmallFont.FontFamily, SmallFont.Size * _scale, SmallFont.Style, GraphicsUnit.Pixel);
            _status.ForeColor = Palette.TextSoft;
            _status.BackColor = Color.Transparent;
            _status.Location = new Point((int)(56f * _scale), (int)(584f * _scale));
            _status.Size = new Size((int)(608f * _scale), (int)(30f * _scale));
            Controls.Add(_status);
        }

        private TextBox MakeText(float y, string text, string hint, bool password)
        {
            TextBox box = new TextBox();
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Color.FromArgb(15, 24, 40);
            box.ForeColor = Palette.Text;
            box.Font = new Font("Microsoft YaHei UI", 13f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
            box.AutoSize = false;
            box.Location = new Point((int)(70f * _scale), (int)((y + 7f) * _scale));
            box.Size = new Size((int)(584f * _scale), (int)(28f * _scale));
            box.Text = text ?? "";
            box.UseSystemPasswordChar = password;
            box.TabIndex = password ? 4 : (y < 160 ? 1 : y < 230 ? 2 : y < 300 ? 3 : 4);
            Controls.Add(box);
            return box;
        }

        private Button MakeButton(string text, RectangleF rect, Color accent, Action onClick)
        {
            Button b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = Color.FromArgb(22, 30, 49);
            b.ForeColor = Palette.Mix(Palette.Text, accent, 0.45f);
            b.Font = new Font(ButtonFont.FontFamily, ButtonFont.Size * _scale, ButtonFont.Style, GraphicsUnit.Pixel);
            b.Location = new Point((int)(rect.X * _scale), (int)(rect.Y * _scale));
            b.Size = new Size((int)(rect.Width * _scale), (int)(rect.Height * _scale));
            b.Cursor = Cursors.Hand;
            b.Click += delegate(object sender, EventArgs e) { onClick(); };
            Controls.Add(b);
            return b;
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (LinearGradientBrush bg = new LinearGradientBrush(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), Palette.BgTop, Palette.BgBottom, 118f))
                g.FillRectangle(bg, new RectangleF(0, 0, ClientSize.Width, ClientSize.Height));
            using (GraphicsPath path = Draw.RoundRect(0f, 0f, ClientSize.Width, ClientSize.Height, 22f * _scale))
                Region = new System.Drawing.Region(path);

            float s = _scale;
            Draw.Text(g, "抽卡云同步", TitleFont, Palette.Text, 54f * s, 30f * s);
            Draw.Text(g, "GACHA CLOUD SYNC  /  WEBDAV  ·  与你自己的网盘同步", SmallFont, Palette.Muted, 56f * s, 66f * s);
            Draw.Text(g, "服务器地址", LabelFont, Palette.TextSoft, 56f * s, 130f * s);
            Draw.Text(g, "远端目录", LabelFont, Palette.TextSoft, 56f * s, 202f * s);
            Draw.Text(g, "账号（邮箱）", LabelFont, Palette.TextSoft, 56f * s, 274f * s);
            Draw.Text(g, "应用密码", LabelFont, Palette.TextSoft, 56f * s, 346f * s);

            // field underlines
            using (Pen p = new Pen(Palette.Alpha(Gold, 70), 1f))
            {
                foreach (float y in new float[] { 176f, 248f, 320f, 392f })
                    g.DrawLine(p, 70f * s, y * s, 654f * s, y * s);
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnTest.Enabled = _btnSync.Enabled = _btnRestore.Enabled = _btnClose.Enabled = !busy;
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        }

        private void RunAction(string action)
        {
            if (_busy) return;
            WebDavSettings s = new WebDavSettings();
            s.Url = (_url.Text ?? "").Trim().TrimEnd('/');
            s.RemoteDir = String.IsNullOrWhiteSpace(_dir.Text) ? "wuwa-gacha" : _dir.Text.Trim().Trim('/');
            s.Username = (_user.Text ?? "").Trim();
            s.Password = _pass.Text ?? "";
            s.AutoSync = _auto.Checked;

            if (String.IsNullOrWhiteSpace(s.Url) || String.IsNullOrWhiteSpace(s.Username) || String.IsNullOrWhiteSpace(s.Password))
            {
                SetStatus("请先填写服务器地址、账号与应用密码。", true);
                return;
            }
            if (!Uri.IsWellFormedUriString(s.Url, UriKind.Absolute))
            {
                SetStatus("服务器地址无效，需以 https:// 或 http:// 开头。", true);
                return;
            }

            // Persist settings (encrypted password) before any network work.
            WebDavSettingsStore.Save(_gachaRoot, s);
            SetBusy(true);
            SetStatus(action == "test" ? "正在测试连接…" : (action == "restore" ? "正在从远端恢复…" : "正在同步到 WebDAV…"), false);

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
            worker.Start();
        }

        private void OnDone(WebDavSyncResult result)
        {
            SetBusy(false);
            string detail = result.Details.Count > 0 ? "\n" + String.Join("\n", result.Details.Take(6).ToArray()) : "";
            SetStatus((result.Success ? "成功：" : "失败：") + result.Message + detail, !result.Success);
            ModernMessageBox.Show(this, result.Message + detail, result.Success ? "WebDAV 完成" : "WebDAV 未完成",
                MessageBoxButtons.OK, result.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private void SetStatus(string text, bool error)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    _status.Text = text;
                    _status.ForeColor = error ? Palette.Danger : Palette.TextSoft;
                }));
            }
            catch { }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
        }

        public static void Preview(string path)
        {
            GachaArchiveStore store = new GachaArchiveStore(Path.Combine(Path.GetTempPath(), "wuwa-webdav-preview-" + Guid.NewGuid().ToString("N")));
            GachaService service = new GachaService(store, null, null);
            using (WebDavForm form = new WebDavForm(service, store.RootDir))
            {
                float s = form._scale;
                using (Bitmap bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        using (PaintEventArgs pe = new PaintEventArgs(g, new Rectangle(0, 0, form.ClientSize.Width, form.ClientSize.Height)))
                            form.OnPaint(pe);
                        // Draw stand-ins for the native controls so the preview reflects layout.
                        form.DrawPreviewControls(g, s, form._url.Text, form._dir.Text, form._user.Text, form._pass.Text);
                    }
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }

        private void DrawPreviewControls(Graphics g, float s, string url, string dir, string user, string pass)
        {
            // Input boxes with sample text
            float[] ys = { 150f, 222f, 294f, 366f };
            string[] texts = { url, dir, user, pass };
            string[] hints = { "https://dav.jianguoyun.com/dav/", "wuwa-gacha", "注册邮箱", "••••••••••••" };
            for (int i = 0; i < ys.Length; i++)
            {
                RectangleF box = new RectangleF(70f * s, (ys[i] + 7f) * s, 584f * s, 28f * s);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(15, 24, 40))) g.FillRectangle(b, box);
                string shown = String.IsNullOrEmpty(texts[i]) ? hints[i] : (i == 3 ? new string('•', Math.Min(14, texts[i].Length)) : texts[i]);
                Draw.Text(g, shown, new Font("Microsoft YaHei UI", 13f * s, FontStyle.Regular, GraphicsUnit.Pixel),
                    String.IsNullOrEmpty(texts[i]) ? Palette.Muted : Palette.Text, box.X + 4f * s, box.Y + 4f * s);
            }
            // Auto-sync checkbox
            using (Pen p = new Pen(Palette.Muted, 1.2f)) g.DrawRectangle(p, 56f * s, 438f * s + 2f * s, 15f * s, 15f * s);
            Draw.Text(g, _auto.Text, LabelFont, Palette.TextSoft, 78f * s, 436f * s);
            // Credential note
            Draw.Text(g, _credentialNote.Text, SmallFont, Palette.Muted, 56f * s, 466f * s);
            // Buttons
            DrawButtonPreview(g, s, new RectangleF(56f, 520f, 150f, 52f), "测试连接", Palette.Alpha(Gold, 40));
            DrawButtonPreview(g, s, new RectangleF(218f, 520f, 150f, 52f), "立即同步", Palette.Alpha(Palette.Success, 40));
            DrawButtonPreview(g, s, new RectangleF(380f, 520f, 170f, 52f), "从远端恢复", Palette.Alpha(Palette.GlB, 40));
            DrawButtonPreview(g, s, new RectangleF(562f, 520f, 102f, 52f), "关闭", Palette.Alpha(Palette.Muted, 35));
            // Status
            Draw.Text(g, _status.Text, SmallFont, Palette.TextSoft, 56f * s, 584f * s);
        }

        private static void DrawButtonPreview(Graphics g, float s, RectangleF rect, string label, Color fill)
        {
            RectangleF r = new RectangleF(rect.X * s, rect.Y * s, rect.Width * s, rect.Height * s);
            using (GraphicsPath path = Draw.RoundRect(r, 10f * s))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                using (Pen p = new Pen(Palette.Alpha(Palette.Text, 40), 1f)) g.DrawPath(p, path);
            }
            Draw.TextCenter(g, label, new Font("Microsoft YaHei UI", 13f * s, FontStyle.Bold, GraphicsUnit.Pixel), Palette.Text, r);
        }
    }
}
