using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Srv = WuWaSwitch.Region;

namespace WuWaSwitch
{
    /// <summary>
    /// Predownload-only window. Updates are deliberately NOT offered here: they are driven
    /// by the primary game-start button in MainForm. This window reads the official index
    /// directly (no launcher process) and caches packs in the game's launcherDownload tree.
    /// </summary>
    internal sealed class PredownloadForm : Form
    {
        private readonly ManagerOptions _options;
        private readonly ComboBox _regionBox = new ComboBox();
        private readonly ComboBox _tierBox = new ComboBox();
        private readonly TextBox _info = new TextBox();
        private readonly Label _pathLabel = new Label();
        private readonly Label _progress = new Label();
        private readonly Button _start = new Button();
        private readonly Button _close = new Button();
        private OfficialIndex _index;
        private bool _working;
        private DateTime _lastProgressUtc = DateTime.MinValue;
        private DateTime _lastSpeedUtc = DateTime.MinValue;
        private long _lastSpeedBytes;
        private double _bytesPerSecond;

        private static readonly Color Bg = Color.FromArgb(14, 20, 36);
        private static readonly Color PanelColor = Color.FromArgb(22, 30, 50);
        private static readonly Color TextColor = Color.FromArgb(230, 238, 250);
        private static readonly Color Muted = Color.FromArgb(150, 165, 190);
        private static readonly Color Accent = Color.FromArgb(102, 205, 235);

        public PredownloadForm(ManagerOptions options, Srv region, string tier)
        {
            _options = options;
            Text = "预下载 · 官方资源通道";
            BackColor = Bg;
            ForeColor = TextColor;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 424);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;

            Label title = new Label();
            title.Text = "预下载 · 官方资源通道";
            title.Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            title.ForeColor = TextColor;
            title.Bounds = new Rectangle(20, 16, 520, 28);
            Controls.Add(title);

            Label note = new Label();
            note.Text = "只备齐资源，不改写当前游戏文件；版本不符时主按钮自动变为「更新」。";
            note.ForeColor = Accent;
            note.Bounds = new Rectangle(20, 44, 520, 20);
            Controls.Add(note);

            Label regionLabel = MakeLabel("区服", 20, 72);
            Controls.Add(regionLabel);
            _regionBox.Bounds = new Rectangle(76, 68, 160, 26);
            _regionBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _regionBox.FlatStyle = FlatStyle.Flat;
            _regionBox.BackColor = PanelColor;
            _regionBox.ForeColor = TextColor;
            _regionBox.Items.AddRange(new object[] { "国服", "国际服" });
            _regionBox.SelectedIndex = region == Srv.China ? 0 : 1;
            _regionBox.SelectedIndexChanged += delegate { StartStatusLoad(); };
            Controls.Add(_regionBox);

            Label tierLabel = MakeLabel("档位", 262, 72);
            Controls.Add(tierLabel);
            _tierBox.Bounds = new Rectangle(318, 68, 120, 26);
            _tierBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _tierBox.FlatStyle = FlatStyle.Flat;
            _tierBox.BackColor = PanelColor;
            _tierBox.ForeColor = TextColor;
            _tierBox.Items.AddRange(new object[] { "UHD", "HD", "SD" });
            _tierBox.SelectedIndex = tier == "hd" ? 1 : (tier == "sd" ? 2 : 0);
            _tierBox.SelectedIndexChanged += delegate { StartStatusLoad(); };
            Controls.Add(_tierBox);

            _info.Bounds = new Rectangle(20, 104, 520, 160);
            _info.Multiline = true;
            _info.ReadOnly = true;
            _info.ScrollBars = ScrollBars.Vertical;
            _info.BackColor = PanelColor;
            _info.ForeColor = TextColor;
            _info.BorderStyle = BorderStyle.FixedSingle;
            _info.Text = "正在读取官方配置…";
            Controls.Add(_info);

            _pathLabel.Bounds = new Rectangle(20, 270, 520, 40);
            _pathLabel.ForeColor = Muted;
            _pathLabel.Text = "预下载目录：读取中…";
            Controls.Add(_pathLabel);

            _progress.Bounds = new Rectangle(20, 314, 520, 22);
            _progress.ForeColor = Accent;
            _progress.Text = "";
            Controls.Add(_progress);

            _start.Text = "开始预下载";
            _start.Bounds = new Rectangle(20, 348, 150, 36);
            StyleButton(_start, true);
            _start.Click += delegate { StartDownload(); };
            Controls.Add(_start);

            _close.Text = "关闭";
            _close.Bounds = new Rectangle(450, 348, 90, 36);
            StyleButton(_close, false);
            _close.Click += delegate { Close(); };
            Controls.Add(_close);

            Shown += delegate { StartStatusLoad(); };
            FormClosing += delegate
            {
                if (_working)
                    ModernMessageBox.Show(this, "任务仍在后台进行，关闭本窗口不会中断，但不再显示进度。", "任务进行中",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
        }

        private Label MakeLabel(string text, int x, int y)
        {
            Label label = new Label();
            label.Text = text;
            label.ForeColor = Muted;
            label.Bounds = new Rectangle(x, y, 60, 24);
            return label;
        }

        private void StyleButton(Button button, bool primary)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(70, 85, 115);
            button.BackColor = primary ? Color.FromArgb(28, 62, 82) : PanelColor;
            button.ForeColor = primary ? Accent : Muted;
            button.Font = new Font("Microsoft YaHei UI", 9.5f, primary ? FontStyle.Bold : FontStyle.Regular);
        }

        private Srv SelectedRegion() { return _regionBox.SelectedIndex == 0 ? Srv.China : Srv.Global; }
        private string SelectedTier() { return _tierBox.SelectedIndex == 1 ? "hd" : (_tierBox.SelectedIndex == 2 ? "sd" : "uhd"); }

        private void SetWorking(bool value)
        {
            _working = value;
            _start.Enabled = !value;
            _regionBox.Enabled = !value;
            _tierBox.Enabled = !value;
        }

        private static string OfficialPredownloadDir(OfficialIndex index, string tier, string clientDir)
        {
            PackInfo pack;
            string version = index.PredownloadPacks.TryGetValue(tier, out pack) ? pack.Version : "";
            string root = ResourcePackPlanner.OfficialPredownloadRoot(clientDir);
            return String.IsNullOrEmpty(version) ? Path.Combine(root, tier) : Path.Combine(root, tier, version);
        }

        private OfficialChannel ReadChannel(Srv region, string clientDir)
        {
            string appId = ResourcePackPlanner.LocalAppId(clientDir);
            if (String.IsNullOrEmpty(appId)) appId = region == Srv.China ? "10003" : "50004";
            return OfficialChannelReader.Read(_options.LauncherDir(region), appId);
        }

        private void StartStatusLoad()
        {
            if (_working) return;
            Srv region = SelectedRegion();
            string tier = SelectedTier();
            SetInfo("正在读取" + Regions.DisplayName(region) + "官方配置…\r\n");
            Thread worker = new Thread(delegate()
            {
                try
                {
                    string clientDir = ResourcePackPlanner.ResolveClientDir(_options, region);
                    OfficialChannel channel = ReadChannel(region, clientDir);
                    OfficialIndex index = ResourcePackPlanner.FetchIndex(channel);
                    List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
                    string cache = OfficialPredownloadDir(index, tier, clientDir);
                    PackInfo pre = null;
                    index.PredownloadPacks.TryGetValue(tier, out pre);
                    PackInfo live = index.Pack(tier);
                    string officialVersion = live == null ? "未知" : live.Version;
                    string targetVersion = pre == null ? "未开放" : pre.Version;
                    string localVersion = ResourcePackPlanner.LocalBundleVersion(clientDir, tier);
                    if (String.IsNullOrEmpty(localVersion)) localVersion = "未登记";
                    string hint = !index.HasPredownload
                        ? "官方当前没有开放预下载，正式版本 " + officialVersion + " 已是最新。"
                        : "发现 " + targetVersion + " 预下载（正式版 " + officialVersion +
                          "）。点「开始预下载」只备齐资源；版本不符时主按钮自动变为「更新」。";
                    string text =
                        "[" + Regions.DisplayName(region) + "] 官方资源通道（版本自动适配）\r\n" +
                        "CDN: " + index.CdnUrl + "\r\n" +
                        "本地版本: " + localVersion + "；正式版本: " + officialVersion + "；预下载目标: " + targetVersion + "\r\n" +
                        "待备份分包: " + String.Join(" + ", packs.ToArray()) + "\r\n" +
                        "预下载开关: " + index.PredownloadSwitch + "；当前预下载: " + (index.HasPredownload ? "已开放" : "未开放") + "\r\n\r\n" +
                        hint + "\r\n\r\n" +
                        "本工具直接读取官方 index.json，不依赖官方启动器进程；所有缓存固定写入游戏本体 launcherDownload。";
                    BeginInvoke(new Action(delegate
                    {
                        _index = index;
                        _pathLabel.Text = "预下载目录：" + cache +
                            "\r\n（游戏本体 launcherDownload 官方同款路径）";
                        SetInfo(text);
                        SetProgress("");
                        // Opening this window from the main button starts immediately.
                        if (index.HasPredownload) StartDownload();
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke(new Action(delegate
                    {
                        _index = null;
                        SetInfo("读取官方配置失败：" + ex.Message);
                        _pathLabel.Text = "预下载目录：不可用";
                    }));
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void StartDownload()
        {
            if (_working) return;
            if (_index == null) { SetProgress("官方配置尚未读取完成，请稍候…"); return; }
            if (!_index.HasPredownload)
            {
                ModernMessageBox.Show(this, "官方当前没有开放预下载（index.json 的 predownload 段为空或开关未开启）。\n\n正式版本已是最新，无需预下载。",
                    "预下载未开放", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Srv region = SelectedRegion();
            string tier = SelectedTier();
            OfficialIndex index = _index;
            SetWorking(true);
            SetProgress("正在读取官方清单并校验本地缓存…");
            Thread worker = new Thread(delegate() { RunPredownload(index, region, tier); });
            worker.IsBackground = true;
            worker.Start();
        }

        private sealed class PackStats
        {
            public int Downloaded, Skipped, Failed;
            public long Bytes;
            public string Roots = "";
        }

        private PackStats DownloadPacks(OfficialIndex index, Srv region, string clientDir, List<string> packs)
        {
            PackStats stats = new PackStats();
            foreach (string pack in packs)
            {
                ResourcePlan plan = ResourcePackPlanner.BuildPredownloadPack(index, region, pack, clientDir, null, null, null,
                    false, delegate(string stage) { SetProgress("[" + pack + "] " + stage); });
                string planPath = Path.Combine(plan.RootDir, "wuwa-switch-plan.json");
                string label = "[" + pack + "] " + plan.FromVersion + " → " + plan.Version + "，" +
                    plan.FileCount + " 项 / " + ResourcePackDownloader.FormatBytes(plan.TotalBytes);
                string packName = pack;
                BeginInvoke(new Action(delegate { SetInfo("预下载计划：" + label + "\r\n计划文件：" + planPath); }));
                if (plan.Items.Count == 0)
                {
                    SetProgress("[" + pack + "] 缓存已完整（" + plan.FileCount + " 项），无需重新下载");
                    continue;
                }
                ResourcePackDownloader.WritePlanFile(plan, planPath);
                stats.Roots += (stats.Roots.Length > 0 ? "；" : "") + plan.RootDir;
                SetProgress("[" + pack + "] 缓存校验完成，开始下载 " + plan.Items.Count + " 项 / " +
                    ResourcePackDownloader.FormatBytes(plan.TotalBytes) + "…正在连接官方 CDN");
                _lastSpeedUtc = DateTime.MinValue;
                ResourceDownloadResult result = ResourcePackDownloader.Execute(plan, false,
                    delegate(string line) { SetProgress("[" + pack + "] " + line.Trim()); },
                    delegate(long done, long total, int items, int all)
                    {
                        DateTime now = DateTime.UtcNow;
                        if (_lastSpeedUtc != DateTime.MinValue)
                        {
                            double seconds = (now - _lastSpeedUtc).TotalSeconds;
                            if (seconds > 0.12)
                            {
                                double instant = (done - _lastSpeedBytes) / seconds;
                                _bytesPerSecond = _bytesPerSecond <= 0 ? instant : _bytesPerSecond * 0.65 + instant * 0.35;
                                _lastSpeedUtc = now;
                                _lastSpeedBytes = done;
                            }
                        }
                        else { _lastSpeedUtc = now; _lastSpeedBytes = done; }
                        if ((now - _lastProgressUtc).TotalMilliseconds < 200) return;
                        _lastProgressUtc = now;
                        string speed = _bytesPerSecond <= 0 ? "--" : ResourcePackDownloader.FormatBytes((long)_bytesPerSecond) + "/s";
                        SetProgress(packName + "：已下载 " + ResourcePackDownloader.FormatBytes(done) + " / " +
                            ResourcePackDownloader.FormatBytes(total) + "  ·  " + items + "/" + all + " 项  ·  " + speed);
                    });
                stats.Downloaded += result.Downloaded;
                stats.Skipped += result.Skipped;
                stats.Failed += result.Failed;
                stats.Bytes += result.Bytes;
            }
            return stats;
        }

        private void RunPredownload(OfficialIndex index, Srv region, string tier)
        {
            try
            {
                string clientDir = ResourcePackPlanner.ResolveClientDir(_options, region);
                List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
                PackStats stats = DownloadPacks(index, region, clientDir, packs);
                Finish("预下载完成：成功 " + stats.Downloaded + "，跳过 " + stats.Skipped + "，失败 " + stats.Failed +
                    "，共 " + ResourcePackDownloader.FormatBytes(stats.Bytes) + "。\r\n分包：" + String.Join(" + ", packs.ToArray()) +
                    "\r\n预下载目录：" + stats.Roots +
                    "\r\n只写预下载目录，不改动当前游戏文件；版本不符时主按钮自动变为「更新」。", stats.Failed == 0);
            }
            catch (Exception ex)
            {
                Finish("预下载未完成：" + ex.Message, false);
            }
        }

        private void Finish(string message, bool success)
        {
            BeginInvoke(new Action(delegate
            {
                if (IsDisposed) return;
                SetWorking(false);
                SetProgress(message.Replace("\r\n", " "));
                ModernMessageBox.Show(this, message, success ? "预下载完成" : "预下载未完成",
                    MessageBoxButtons.OK, success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }));
        }

        private void SetInfo(string text)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(delegate { if (!IsDisposed) _info.Text = text; })); }
            catch { }
        }

        private void SetProgress(string text)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(delegate { if (!IsDisposed) _progress.Text = text; })); }
            catch { }
        }
    }
}
