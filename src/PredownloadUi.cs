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
    /// Self-contained update center. It reads the official index.json directly (no launcher
    /// process needed), always caches packs under the game's own launcherDownload tree, and
    /// can finish the whole "download -> group patch -> MD5 verify -> version register" chain
    /// in one click once the target version goes live.
    /// </summary>
    internal sealed class UpdateForm : Form
    {
        private readonly ManagerOptions _options;
        private readonly ComboBox _regionBox = new ComboBox();
        private readonly ComboBox _tierBox = new ComboBox();
        private readonly TextBox _info = new TextBox();
        private readonly Label _pathLabel = new Label();
        private readonly Label _progress = new Label();
        private readonly Button _oneClick = new Button();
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

        public UpdateForm(ManagerOptions options, Srv region, string tier)
        {
            _options = options;
            Text = "资源更新中心";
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
            title.Text = "资源更新中心 · 官方增量通道";
            title.Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            title.ForeColor = TextColor;
            title.Bounds = new Rectangle(20, 16, 520, 28);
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
            _tierBox.SelectedIndexChanged += delegate { StartStatusLoad(); };
            Controls.Add(_tierBox);

            _info.Bounds = new Rectangle(20, 96, 520, 168);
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

            _oneClick.Text = "一键更新";
            _oneClick.Bounds = new Rectangle(20, 348, 122, 36);
            StyleButton(_oneClick, true);
            _oneClick.Click += delegate { StartOneClick(); };
            Controls.Add(_oneClick);

            _start.Text = "仅预下载";
            _start.Bounds = new Rectangle(152, 348, 108, 36);
            StyleButton(_start, false);
            _start.Click += delegate { StartDownload(); };
            Controls.Add(_start);

            _apply.Text = "仅应用";
            _apply.Bounds = new Rectangle(270, 348, 100, 36);
            StyleButton(_apply, false);
            _apply.Enabled = false;
            _apply.Click += delegate { StartApply(); };
            Controls.Add(_apply);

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
            _oneClick.Enabled = !value;
            _start.Enabled = !value;
            _apply.Enabled = !value && _applyReady;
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

        /// <summary>Automatic version check: compare the live pack version with the predownload target.</summary>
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
                    bool applyReady = pre != null && live != null &&
                        String.Equals(live.Version, pre.Version, StringComparison.OrdinalIgnoreCase);
                    string localVersion = ResourcePackPlanner.LocalBundleVersion(clientDir, tier);
                    if (String.IsNullOrEmpty(localVersion)) localVersion = "未登记";
                    string hint = !index.HasPredownload
                        ? "官方当前没有开放预下载，正式版本 " + officialVersion + " 已是最新。"
                        : (applyReady
                            ? "官方已正式开放 " + targetVersion + "，点「一键更新」即可完成增量更新。"
                            : "发现 " + targetVersion + " 预下载；当前正式版本仍是 " + officialVersion +
                              "，点「一键更新」会先备齐资源，维护结束后再点一次即自动应用。");
                    string text =
                        "[" + Regions.DisplayName(region) + "] 官方资源通道（版本自动适配）\r\n" +
                        "CDN: " + index.CdnUrl + "\r\n" +
                        "本地版本: " + localVersion + "；正式版本: " + officialVersion + "；预下载目标: " + targetVersion + "\r\n" +
                        "待更新分包: " + String.Join(" + ", packs.ToArray()) + "\r\n" +
                        "预下载开关: " + index.PredownloadSwitch + "；当前预下载: " + (index.HasPredownload ? "已开放" : "未开放") + "\r\n\r\n" +
                        hint + "\r\n\r\n" +
                        "本工具直接读取官方 index.json，不依赖官方启动器进程；更新全程由本软件完成（下载 → 分组差分 → MD5 校验 → 删除旧文件 → 版本登记）。";
                    BeginInvoke(new Action(delegate
                    {
                        _index = index;
                        _applyReady = applyReady;
                        _apply.Enabled = applyReady;
                        _pathLabel.Text = "预下载目录：" + cache + "\r\n（游戏本体 launcherDownload 官方同款路径，国服/国际服共用同一游戏目录时写同一处）";
                        SetInfo(text);
                        SetProgress("");
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke(new Action(delegate
                    {
                        _index = null; _applyReady = false; _apply.Enabled = false;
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
            SetProgress("正在生成预下载计划…");
            Thread worker = new Thread(delegate() { RunPredownload(index, region, tier); });
            worker.IsBackground = true;
            worker.Start();
        }

        /// <summary>One-click chain: verify processes, fetch fresh index, cache every pack, then apply if live.</summary>
        private void StartOneClick()
        {
            if (_working) return;
            if (_index == null) { SetProgress("官方配置尚未读取完成，请稍候…"); return; }
            List<string> blocked = IncrementalApplier.BlockingProcesses();
            if (blocked.Count > 0)
            {
                ModernMessageBox.Show(this, "检测到游戏 / 官方启动器 / 另一个切换台仍在运行（" + String.Join("、", blocked.ToArray()) +
                    "）。\r\n请先完全退出后再更新，避免写入冲突。", "进程冲突", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Srv region = SelectedRegion();
            string tier = SelectedTier();
            DialogResult answer = ModernMessageBox.Show(this,
                "一键更新会依次完成：\r\n\r\n" +
                "· 重新读取官方 index.json，自动识别当前大版本与差分起点\r\n" +
                "· 备齐 common + 档位分包到游戏本体 launcherDownload\r\n" +
                "· 正式版本切换后用 hpatchz 应用分组差分、逐文件校验官方 MD5\r\n" +
                "· 删除清单中的旧文件并登记新版本\r\n\r\n" +
                "若官方尚未正式开放新版本，本次只备齐资源，不会提前改写游戏文件。\r\n请先完全退出游戏与官方启动器。确定继续吗？",
                "一键更新", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            SetWorking(true);
            SetProgress("正在开始一键更新…");
            Thread worker = new Thread(delegate() { RunOneClick(region, tier); });
            worker.IsBackground = true;
            worker.Start();
        }

        private sealed class PackStats
        {
            public int Downloaded, Skipped, Failed, Migrated, Deleted, Fallback;
            public long Bytes;
            public string Roots = "";
        }

        /// <summary>Downloads every required pack into the official launcherDownload tree.</summary>
        private PackStats DownloadPacks(OfficialIndex index, Srv region, string clientDir, List<string> packs)
        {
            PackStats stats = new PackStats();
            foreach (string pack in packs)
            {
                ResourcePlan plan = ResourcePackPlanner.BuildPredownloadPack(index, region, pack, clientDir, null, null, null);
                string planPath = Path.Combine(plan.RootDir, "wuwa-switch-plan.json");
                ResourcePackDownloader.WritePlanFile(plan, planPath);
                string label = "[" + pack + "] " + plan.FromVersion + " → " + plan.Version + "，" +
                    plan.FileCount + " 项 / " + ResourcePackDownloader.FormatBytes(plan.TotalBytes);
                string packName = pack;
                BeginInvoke(new Action(delegate { SetInfo("增量计划：" + label + "\r\n计划文件：" + planPath); }));
                stats.Roots += (stats.Roots.Length > 0 ? "；" : "") + plan.RootDir;
                ResourceDownloadResult result = ResourcePackDownloader.Execute(plan, false, null,
                    delegate(long done, long total, int items, int all)
                    {
                        if ((DateTime.UtcNow - _lastProgressUtc).TotalMilliseconds < 200) return;
                        _lastProgressUtc = DateTime.UtcNow;
                        SetProgress(packName + "：已下载 " + ResourcePackDownloader.FormatBytes(done) + " / " +
                            ResourcePackDownloader.FormatBytes(total) + "  ·  " + items + "/" + all + " 项");
                    });
                stats.Downloaded += result.Downloaded;
                stats.Skipped += result.Skipped;
                stats.Failed += result.Failed;
                stats.Bytes += result.Bytes;
            }
            return stats;
        }

        /// <summary>Applies group patches, verifies MD5, deletes stale files and registers the version.</summary>
        private PackStats ApplyPacks(OfficialIndex index, Srv region, string clientDir, string tier, List<string> packs)
        {
            PackStats stats = new PackStats();
            string from = ResourcePackPlanner.LocalBundleVersion(clientDir, tier);
            if (String.IsNullOrEmpty(from))
            {
                PackInfo tierPack;
                if (index.PredownloadPacks.TryGetValue(tier, out tierPack))
                    from = ResourcePackPlanner.InferPatchSourceVersion(clientDir, tier, tierPack);
            }
            if (String.IsNullOrEmpty(from)) throw new SwitchException("无法确定当前版本，无法应用增量更新。");
            string hpatchz = IncrementalApplyPlanner.FindHpatchz(_options.LauncherDir(region));
            foreach (string pack in packs)
            {
                ApplyPackPlan plan = IncrementalApplyPlanner.BuildPack(index, region, pack, clientDir, null, from, hpatchz, null);
                string packName = pack;
                BeginInvoke(new Action(delegate
                {
                    SetInfo("正在应用 " + packName + "：" + plan.FullFiles.Count + " 个完整文件、" +
                        plan.Groups.Count + " 个差分组、" + plan.Manifest.DeleteFiles.Count + " 个待删旧文件…");
                }));
                if (plan.Missing.Count > 0)
                    throw new SwitchException(pack + " 预下载缓存未就绪（缺 " + plan.Missing.Count + " 项），请先备齐资源。");
                ApplyPackResult result = IncrementalApplier.Apply(plan, false, null);
                stats.Failed += result.Failed;
                stats.Migrated += result.Migrated;
                stats.Deleted += result.Deleted;
                stats.Fallback += result.FallbackFiles;
                SetProgress("已应用 " + pack + "：迁移 " + result.Migrated + "，失败 " + result.Failed);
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
                    "\r\n只写预下载目录，不改动当前游戏文件；官方正式开放后点「一键更新」或「仅应用」即可完成更新。", stats.Failed == 0);
            }
            catch (Exception ex)
            {
                Finish("预下载未完成：" + ex.Message, false);
            }
        }

        private void RunOneClick(Srv region, string tier)
        {
            try
            {
                string clientDir = ResourcePackPlanner.ResolveClientDir(_options, region);
                // Always re-read the official index: versions are never hardcoded here, so
                // this adapts automatically to any future major release.
                OfficialIndex index = ResourcePackPlanner.FetchIndex(ReadChannel(region, clientDir));
                List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
                if (packs.Count == 0) { Finish("没有需要更新的分包。", true); return; }
                BeginInvoke(new Action(delegate { SetInfo("已读取官方配置，正在备齐 " + String.Join(" + ", packs.ToArray()) + " …"); }));
                PackStats downloaded = null;
                if (index.HasPredownload)
                    downloaded = DownloadPacks(index, region, clientDir, packs);
                if (downloaded != null && downloaded.Failed > 0)
                {
                    Finish("预下载存在失败项（" + downloaded.Failed + " 项），已停止，未改写游戏文件。\r\n可直接再点一次「一键更新」续做。", false);
                    return;
                }
                PackInfo pre = null;
                index.PredownloadPacks.TryGetValue(tier, out pre);
                PackInfo live = index.Pack(tier);
                bool ready = pre != null && live != null &&
                    String.Equals(live.Version, pre.Version, StringComparison.OrdinalIgnoreCase);
                if (!ready)
                {
                    string officialVersion = live == null ? "未知" : live.Version;
                    string target = pre == null ? "未开放" : pre.Version;
                    Finish("资源已备齐到游戏本体 launcherDownload" +
                        (downloaded == null ? "" : "（本次新增 " + ResourcePackDownloader.FormatBytes(downloaded.Bytes) + "）") +
                        "。\r\n官方正式版本仍是 " + officialVersion + "，" + target +
                        " 尚未开放，本次不会改写游戏文件；维护结束后再点一次「一键更新」即会自动应用并完成版本登记。", true);
                    return;
                }
                PackStats applied = ApplyPacks(index, region, clientDir, tier, packs);
                Finish("增量更新" + (applied.Failed == 0 ? "完成" : "部分未完成") + "：迁移 " + applied.Migrated +
                    "，删除 " + applied.Deleted + "，回退下载 " + applied.Fallback + "，失败 " + applied.Failed +
                    "。\r\n版本已登记为 " + (pre == null ? "目标版本" : pre.Version) + "，可直接启动游戏。", applied.Failed == 0);
            }
            catch (Exception ex)
            {
                Finish("一键更新未完成：" + ex.Message, false);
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
                ModernMessageBox.Show(this, "检测到游戏 / 官方启动器 / 另一个切换台仍在运行（" + String.Join("、", blocked.ToArray()) +
                    "）。\r\n请先完全退出后再应用更新，避免写入冲突。", "进程冲突", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Srv region = SelectedRegion();
            string tier = SelectedTier();
            OfficialIndex index = _index;
            string target = "";
            PackInfo pre;
            if (index.PredownloadPacks.TryGetValue(tier, out pre)) target = pre.Version;
            DialogResult answer = ModernMessageBox.Show(this,
                "即将把 " + Regions.DisplayName(region) + "客户端应用增量更新到 " + target + "。\r\n\r\n" +
                "· 用 hpatchz.exe 应用分组差分，并逐文件校验官方 MD5\r\n" +
                "· 会真实覆盖游戏文件、删除清单中的旧文件、更新 launcherDownloadConfig.json 版本号\r\n" +
                "· 中途失败可再次点击，已完成的分组和文件会跳过\r\n\r\n确定现在应用吗？",
                "应用增量更新", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            SetWorking(true);
            SetProgress("正在准备应用更新…");
            Thread worker = new Thread(delegate() { RunApply(index, region, tier); });
            worker.IsBackground = true;
            worker.Start();
        }

        private void RunApply(OfficialIndex index, Srv region, string tier)
        {
            try
            {
                string clientDir = ResourcePackPlanner.ResolveClientDir(_options, region);
                List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
                PackStats stats = ApplyPacks(index, region, clientDir, tier, packs);
                Finish("增量更新" + (stats.Failed == 0 ? "完成" : "部分未完成") + "：迁移 " + stats.Migrated +
                    "，删除 " + stats.Deleted + "，回退下载 " + stats.Fallback + "，失败 " + stats.Failed +
                    "。\r\n版本已登记为目标版本，可直接启动游戏。", stats.Failed == 0);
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
                SetWorking(false);
                SetProgress(message.Replace("\r\n", " "));
                ModernMessageBox.Show(this, message, success ? "更新完成" : "更新未完成",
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
