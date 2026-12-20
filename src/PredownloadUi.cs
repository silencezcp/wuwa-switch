using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Srv = WuWaSwitch.Region;

namespace WuWaSwitch
{
    // Visible entry point for the official incremental channel. By default it writes into
    // the same <game>/launcherDownload/<pack>/<version> tree the official launcher uses,
    // and can apply the downloaded group patches once the target version goes live.
    internal sealed class PredownloadForm : Form
    {
        private readonly ManagerOptions _options;
        private readonly ComboBox _regionBox = new ComboBox();
        private readonly ComboBox _tierBox = new ComboBox();
        private readonly CheckBox _officialPath = new CheckBox();
        private readonly TextBox _info = new TextBox();
        private readonly Label _progress = new Label();
        private readonly Button _start = new Button();
        private readonly Button _apply = new Button();
        private readonly Button _close = new Button();
        private OfficialIndex _index;
        private bool _working;
        private bool _applyReady;
        private DateTime _lastProgressUtc = DateTime.MinValue;

        private static readonly Color Bg = Color.FromArgb(14, 20, 36);
        private static readonly Color PanelColor = Color.FromArgb(22, 30, 50);
        private static readonly Color TextColor = Color.FromArgb(230, 238, 250);
        private static readonly Color Muted = Color.FromArgb(150, 165, 190);
        private static readonly Color Accent = Color.FromArgb(102, 205, 235);

        public PredownloadForm(ManagerOptions options, Srv region, string tier)
        {
            _options = options;
            Text = "资源预下载";
            BackColor = Bg;
            ForeColor = TextColor;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(520, 380);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;

            Label title = new Label();
            title.Text = "资源预下载 · 官方增量通道";
            title.Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            title.ForeColor = TextColor;
            title.Bounds = new Rectangle(20, 16, 480, 28);
            Controls.Add(title);

            Label regionLabel = MakeLabel("区服", 20, 60);
            Controls.Add(regionLabel);
            _regionBox.Bounds = new Rectangle(76, 56, 160, 26);
            _regionBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _regionBox.FlatStyle = FlatStyle.Flat;
            _regionBox.BackColor = PanelColor;
            _regionBox.ForeColor = TextColor;
            _regionBox.Items.AddRange(new object[] { "国服", "国际服" });
            _regionBox.SelectedIndex = region == Srv.China ? 0 : 1;
            _regionBox.SelectedIndexChanged += delegate { StartStatusLoad(); };
            Controls.Add(_regionBox);

            Label tierLabel = MakeLabel("档位", 262, 60);
            Controls.Add(tierLabel);
            _tierBox.Bounds = new Rectangle(318, 56, 120, 26);
            _tierBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _tierBox.FlatStyle = FlatStyle.Flat;
            _tierBox.BackColor = PanelColor;
            _tierBox.ForeColor = TextColor;
            _tierBox.Items.AddRange(new object[] { "UHD", "HD", "SD" });
            _tierBox.SelectedIndex = tier == "hd" ? 1 : (tier == "sd" ? 2 : 0);
            Controls.Add(_tierBox);

            _info.Bounds = new Rectangle(20, 96, 480, 152);
            _info.Multiline = true;
            _info.ReadOnly = true;
            _info.ScrollBars = ScrollBars.Vertical;
            _info.BackColor = PanelColor;
            _info.ForeColor = TextColor;
            _info.BorderStyle = BorderStyle.FixedSingle;
            _info.Text = "正在读取官方配置…";
            Controls.Add(_info);

            _officialPath.Text = "官方同款路径（launcherDownload）";
            _officialPath.Bounds = new Rectangle(20, 252, 300, 22);
            _officialPath.Checked = true;
            _officialPath.ForeColor = Muted;
            _officialPath.FlatStyle = FlatStyle.Flat;
            _officialPath.CheckedChanged += delegate { StartStatusLoad(); };
            Controls.Add(_officialPath);

            _progress.Bounds = new Rectangle(20, 278, 480, 22);
            _progress.ForeColor = Accent;
            _progress.Text = "";
            Controls.Add(_progress);

            _apply.Text = "应用更新";
            _apply.Bounds = new Rectangle(186, 306, 104, 34);
            StyleButton(_apply, false);
            _apply.Enabled = false;
            _apply.Click += delegate { StartApply(); };
            Controls.Add(_apply);

            _start.Text = "开始预下载";
            _start.Bounds = new Rectangle(300, 306, 100, 34);
            StyleButton(_start, true);
            _start.Click += delegate { StartDownload(); };
            Controls.Add(_start);

            _close.Text = "关闭";
            _close.Bounds = new Rectangle(410, 306, 90, 34);
            StyleButton(_close, false);
            _close.Click += delegate { Close(); };
            Controls.Add(_close);

            Shown += delegate { StartStatusLoad(); };
            FormClosing += delegate
            {
                if (_working)
                    MessageBox.Show(this, "任务仍在后台进行，关闭本窗口不会中断，但不再显示进度。", "任务进行中",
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

        private static string OfficialPredownloadDir(OfficialIndex index, string tier, string clientDir)
        {
            PackInfo pack;
            string version = index.PredownloadPacks.TryGetValue(tier, out pack) ? pack.Version : "";
            string root = ResourcePackPlanner.OfficialPredownloadRoot(clientDir);
            return String.IsNullOrEmpty(version) ? Path.Combine(root, tier) : Path.Combine(root, tier, version);
        }

        private void StartStatusLoad()
        {
            if (_working) return;
            Srv region = SelectedRegion();
            string tier = SelectedTier();
            bool official = _officialPath.Checked;
            SetInfo("正在读取" + Regions.DisplayName(region) + "官方配置…\r\n");
            Thread worker = new Thread(delegate()
            {
                try
                {
                    string clientDir = ResourcePackPlanner.ResolveClientDir(_options, region);
                    string appId = ResourcePackPlanner.LocalAppId(clientDir);
                    if (String.IsNullOrEmpty(appId)) appId = region == Srv.China ? "10003" : "50004";
                    OfficialChannel channel = OfficialChannelReader.Read(_options.LauncherDir(region), appId);
                    OfficialIndex index = ResourcePackPlanner.FetchIndex(channel);
                    List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
                    string cache = official
                        ? OfficialPredownloadDir(index, tier, clientDir)
                        : Path.Combine(_options.AppRoot, "predownload", Regions.Key(region), tier);
                    PackInfo pre = null;
                    index.PredownloadPacks.TryGetValue(tier, out pre);
                    PackInfo live = index.Pack(tier);
                    bool applyReady = pre != null && live != null && String.Equals(live.Version, pre.Version, StringComparison.OrdinalIgnoreCase);
                    string officialVersion = live == null ? "未知" : live.Version;
                    string targetVersion = pre == null ? "未开放" : pre.Version;
                    string text =
                        "[" + Regions.DisplayName(region) + "] 官方资源通道\r\n" +
                        "启动器配置: " + channel.SourcePath + "\r\n" +
                        "CDN: " + index.CdnUrl + "\r\n" +
                        "正式版本: " + officialVersion + "；预下载目标: " + targetVersion + "\r\n" +
                        "预下载开关: " + index.PredownloadSwitch + "；当前预下载: " + (index.HasPredownload ? "已开放" : "未开放") + "\r\n" +
                        "待下载分包: " + String.Join(" + ", packs.ToArray()) + "\r\n" +
                        "预下载目录: " + cache + "\r\n" +
                        (official ? "（官方同款路径；国服与国际服共用同一游戏目录时会写同一 launcherDownload）" : "（隔离缓存，不写入游戏目录）") + "\r\n\r\n" +
                        (applyReady
                            ? "官方已正式开放 " + targetVersion + "。点「应用更新」即可用本工具完成增量更新（hpatchz 应用分组补丁、校验官方 MD5、删除旧文件、登记版本）。"
                            : "当前仍是预下载阶段，不能提前应用；等官方维护结束、正式版本切到 " + targetVersion + " 后，「应用更新」按钮会自动启用。") +
                        "\r\n\r\n预下载只写入预下载目录，不改动当前游戏文件；应用更新会真实改写游戏文件，请先完全退出游戏与官方启动器。";
                    BeginInvoke(new Action(delegate
                    {
                        _index = index;
                        _applyReady = applyReady;
                        _apply.Enabled = applyReady;
                        SetInfo(text);
                        SetProgress("");
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke(new Action(delegate { _index = null; _applyReady = false; _apply.Enabled = false; SetInfo("读取官方配置失败：" + ex.Message); }));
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
                MessageBox.Show(this, "官方当前没有开放预下载（index.json 的 predownload 段为空或开关未开启）。\n\n等官方开放后再点此按钮；本工具不会猜测版本路径。",
                    "预下载未开放", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Srv region = SelectedRegion();
            string tier = SelectedTier();
            bool official = _officialPath.Checked;
            OfficialIndex index = _index;
            _working = true;
            _start.Enabled = false;
            _officialPath.Enabled = false;
            SetProgress("正在生成预下载计划…");
            Thread worker = new Thread(delegate() { RunPredownload(index, region, tier, official); });
            worker.IsBackground = true;
            worker.Start();
        }

        private void RunPredownload(OfficialIndex index, Srv region, string tier, bool official)
        {
            try
            {
                string clientDir = ResourcePackPlanner.ResolveClientDir(_options, region);
                string cacheRoot = official ? null : Path.Combine(_options.AppRoot, "predownload");
                List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
                int downloaded = 0, skipped = 0, failed = 0;
                long bytes = 0;
                string roots = "";
                foreach (string pack in packs)
                {
                    ResourcePlan plan = ResourcePackPlanner.BuildPredownloadPack(index, region, pack, clientDir, cacheRoot, null, null);
                    string planPath = Path.Combine(plan.RootDir, "wuwa-switch-plan.json");
                    ResourcePackDownloader.WritePlanFile(plan, planPath);
                    string label = "[" + pack + "] " + plan.FromVersion + " → " + plan.Version + "，" + plan.FileCount + " 项 / " +
                        ResourcePackDownloader.FormatBytes(plan.TotalBytes);
                    BeginInvoke(new Action(delegate { SetInfo("增量计划：" + label + "\r\n计划文件：" + planPath); }));
                    roots += (roots.Length > 0 ? "；" : "") + plan.RootDir;
                    ResourceDownloadResult result = ResourcePackDownloader.Execute(plan, false, null,
                        delegate(long done, long total, int items, int all)
                        {
                            if ((DateTime.UtcNow - _lastProgressUtc).TotalMilliseconds < 200) return;
                            _lastProgressUtc = DateTime.UtcNow;
                            SetProgress(pack + "：已下载 " + ResourcePackDownloader.FormatBytes(done) + " / " +
                                ResourcePackDownloader.FormatBytes(total) + "  ·  " + items + "/" + all + " 项");
                        });
                    downloaded += result.Downloaded;
                    skipped += result.Skipped;
                    failed += result.Failed;
                    bytes += result.Bytes;
                }
                Finish("预下载完成：成功 " + downloaded + "，跳过 " + skipped + "，失败 " + failed +
                    "，共 " + ResourcePackDownloader.FormatBytes(bytes) + "。\r\n分包：" + String.Join(" + ", packs.ToArray()) +
                    "\r\n预下载目录：" + roots +
                    "\r\n只写预下载目录，不改动当前游戏文件；官方正式开放后点「应用更新」即可完成更新。", failed == 0);
            }
            catch (Exception ex)
            {
                Finish("预下载未完成：" + ex.Message, false);
            }
        }

        private void StartApply()
        {
            if (_working) return;
            if (_index == null || !_applyReady)
            {
                SetProgress("官方正式版本尚未切到预下载目标版本，暂不能应用更新。");
                return;
            }
            List<string> blocked = IncrementalApplier.BlockingProcesses();
            if (blocked.Count > 0)
            {
                MessageBox.Show(this, "检测到游戏 / 官方启动器 / 另一个切换台仍在运行（" + String.Join("、", blocked.ToArray()) +
                    "）。\r\n请先完全退出后再应用更新，避免写入冲突。", "进程冲突", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Srv region = SelectedRegion();
            string tier = SelectedTier();
            OfficialIndex index = _index;
            string target = "";
            PackInfo pre;
            if (index.PredownloadPacks.TryGetValue(tier, out pre)) target = pre.Version;
            DialogResult answer = MessageBox.Show(this,
                "即将把 " + Regions.DisplayName(region) + "客户端应用增量更新到 " + target + "。\r\n\r\n" +
                "· 会用官方 hpatchz.exe 应用分组差分，并逐文件校验官方 MD5\r\n" +
                "· 会真实覆盖游戏文件、删除清单中的旧文件、更新 launcherDownloadConfig.json 版本号\r\n" +
                "· 请先确认预下载已完整、磁盘空间充足，且游戏与官方启动器均已退出\r\n" +
                "· 中途失败可再次点击，已完成的分组和文件会跳过\r\n\r\n确定现在应用吗？",
                "应用增量更新", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            _working = true;
            _start.Enabled = false;
            _apply.Enabled = false;
            _officialPath.Enabled = false;
            SetProgress("正在准备应用更新…");
            bool official = _officialPath.Checked;
            Thread worker = new Thread(delegate() { RunApply(index, region, tier, official); });
            worker.IsBackground = true;
            worker.Start();
        }

        private void RunApply(OfficialIndex index, Srv region, string tier, bool official)
        {
            try
            {
                string clientDir = ResourcePackPlanner.ResolveClientDir(_options, region);
                List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
                string from = ResourcePackPlanner.LocalBundleVersion(clientDir, tier);
                if (String.IsNullOrEmpty(from))
                {
                    PackInfo tierPack;
                    if (index.PredownloadPacks.TryGetValue(tier, out tierPack))
                        from = ResourcePackPlanner.InferPatchSourceVersion(clientDir, tier, tierPack);
                }
                if (String.IsNullOrEmpty(from)) throw new SwitchException("无法确定当前版本，请用命令行 --from-version 指定。");
                string hpatchz = IncrementalApplyPlanner.FindHpatchz(_options.LauncherDir(region));
                string cacheRoot = official ? null : Path.Combine(_options.AppRoot, "predownload");
                int failed = 0, migrated = 0, deleted = 0, fallback = 0;
                foreach (string pack in packs)
                {
                    ApplyPackPlan plan = IncrementalApplyPlanner.BuildPack(index, region, pack, clientDir, cacheRoot, from, hpatchz, null);
                    BeginInvoke(new Action(delegate
                    {
                        SetInfo("正在应用 " + pack + "：" + plan.FullFiles.Count + " 个完整文件、" +
                            plan.Groups.Count + " 个差分组、" + plan.Manifest.DeleteFiles.Count + " 个待删旧文件…");
                    }));
                    if (plan.Missing.Count > 0)
                    {
                        Finish("预下载缓存未就绪（" + pack + "：" + plan.Missing.Count + " 项）。\r\n请先点「开始预下载」备齐分包。", false);
                        return;
                    }
                    ApplyPackResult result = IncrementalApplier.Apply(plan, false, null);
                    failed += result.Failed;
                    migrated += result.Migrated;
                    deleted += result.Deleted;
                    fallback += result.FallbackFiles;
                    SetProgress("已应用 " + pack + "：迁移 " + result.Migrated + "，失败 " + result.Failed);
                }
                Finish("增量更新" + (failed == 0 ? "完成" : "部分未完成") + "：迁移 " + migrated + "，删除 " + deleted +
                    "，回退下载 " + fallback + "，失败 " + failed +
                    "。\r\n版本已登记为目标版本，可启动游戏；若出现版本错配请用官方启动器修复。", failed == 0);
            }
            catch (Exception ex)
            {
                Finish("应用更新未完成：" + ex.Message, false);
            }
        }

        private void Finish(string message, bool success)
        {
            BeginInvoke(new Action(delegate
            {
                if (IsDisposed) return;
                _working = false;
                _start.Enabled = true;
                _apply.Enabled = _applyReady;
                _officialPath.Enabled = true;
                SetProgress(message.Replace("\r\n", " "));
                MessageBox.Show(this, message, success ? "预下载完成" : "预下载未完成",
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
