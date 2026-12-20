using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Srv = WuWaSwitch.Region;

namespace WuWaSwitch
{
    /// <summary>
    /// The in-place game update reached from the primary "launch game" button. Unlike the
    /// predownload center this window only reports the current update: it first reuses a
    /// complete local launcherDownload cache, and otherwise downloads the official pack.
    /// </summary>
    internal sealed class GameUpdateForm : Form
    {
        private readonly ManagerOptions _options;
        private readonly Srv _region;
        private readonly string _tier;
        private readonly Label _stageText = new Label();
        private readonly Label _source = new Label();
        private readonly Label _speed = new Label();
        private readonly TextBox _detail = new TextBox();
        private readonly Button _close = new Button();
        private bool _working;
        private long _lastBytes;
        private DateTime _lastUtc = DateTime.MinValue;
        private double _bytesPerSecond;

        private static readonly Color Bg = Color.FromArgb(12, 18, 33);
        private static readonly Color Panel = Color.FromArgb(21, 29, 49);
        private static readonly Color TextColor = Color.FromArgb(232, 239, 251);
        private static readonly Color Muted = Color.FromArgb(151, 167, 193);
        private static readonly Color Accent = Color.FromArgb(103, 209, 236);
        private static readonly Color Good = Color.FromArgb(115, 219, 163);

        public GameUpdateForm(ManagerOptions options, Srv region, string tier)
        {
            _options = options;
            _region = region;
            _tier = tier;
            Text = "更新游戏资源 · 官方通道";
            BackColor = Bg;
            ForeColor = TextColor;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 430);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;

            Label title = new Label();
            title.Text = "游戏更新 · " + Regions.DisplayName(region) + " / " + tier.ToUpperInvariant();
            title.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            title.ForeColor = TextColor;
            title.Bounds = new Rectangle(20, 16, 520, 30);
            Controls.Add(title);

            _stageText.Text = "正在准备更新…";
            _stageText.Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
            _stageText.ForeColor = Accent;
            _stageText.Bounds = new Rectangle(20, 58, 520, 30);
            Controls.Add(_stageText);

            _source.Text = "来源：正在检测本地预下载缓存…";
            _source.ForeColor = Muted;
            _source.Bounds = new Rectangle(20, 92, 520, 24);
            Controls.Add(_source);

            _speed.Text = "速度：--";
            _speed.ForeColor = Muted;
            _speed.Bounds = new Rectangle(20, 120, 520, 24);
            Controls.Add(_speed);

            _detail.Bounds = new Rectangle(20, 154, 520, 222);
            _detail.Multiline = true;
            _detail.ReadOnly = true;
            _detail.ScrollBars = ScrollBars.Vertical;
            _detail.BackColor = Panel;
            _detail.ForeColor = TextColor;
            _detail.BorderStyle = BorderStyle.FixedSingle;
            _detail.Text = "正在核对官方 index.json 与本地版本…";
            Controls.Add(_detail);

            _close.Text = "关闭";
            _close.Bounds = new Rectangle(450, 386, 90, 34);
            StyleButton(_close);
            _close.Click += delegate
            {
                if (_working)
                    ModernMessageBox.Show(this, "更新正在后台执行，完成后会自动提示。", "更新进行中",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                else Close();
            };
            Controls.Add(_close);

            Shown += delegate
            {
                _working = true;
                Thread worker = new Thread(RunUpdate);
                worker.IsBackground = true;
                worker.Start();
            };
            FormClosing += delegate
            {
                if (_working)
                    ModernMessageBox.Show(this, "更新仍在后台进行，关闭窗口不会中断更新。", "更新进行中",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
        }

        private static void StyleButton(Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = Color.FromArgb(70, 85, 115);
            button.BackColor = Panel;
            button.ForeColor = TextColor;
            button.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        }

        private void SetStage(string text)
        {
            Ui(delegate { _stageText.Text = text; });
        }

        private void SetSource(string text)
        {
            Ui(delegate { _source.Text = text; });
        }

        private void SetDetail(string text)
        {
            Ui(delegate { _detail.Text = text; });
        }

        private void Log(string text)
        {
            Ui(delegate
            {
                if (_detail.TextLength > 12000) _detail.Clear();
                _detail.AppendText(text + "\r\n");
                _detail.SelectionStart = _detail.TextLength;
                _detail.ScrollToCaret();
            });
        }

        private void SetProgress(long done, long total, int items, int all)
        {
            DateTime now = DateTime.UtcNow;
            if (_lastUtc != DateTime.MinValue)
            {
                double dt = (now - _lastUtc).TotalSeconds;
                if (dt > 0.12)
                {
                    double instant = (done - _lastBytes) / dt;
                    _bytesPerSecond = _bytesPerSecond <= 0 ? instant : _bytesPerSecond * 0.65 + instant * 0.35;
                    _lastUtc = now;
                    _lastBytes = done;
                }
            }
            else { _lastUtc = now; _lastBytes = done; }
            string speed = _bytesPerSecond <= 0 ? "--" : ResourcePackDownloader.FormatBytes((long)_bytesPerSecond) + "/s";
            Ui(delegate
            {
                _speed.Text = "速度：" + speed + "  ·  已下载 " + ResourcePackDownloader.FormatBytes(done) +
                    " / " + ResourcePackDownloader.FormatBytes(total) + "  ·  " + items + "/" + all + " 项";
            });
        }

        private void Ui(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch { }
        }

        private void Finish(bool success, string message)
        {
            BeginInvoke(new Action(delegate
            {
                if (IsDisposed) return;
                _working = false;
                _stageText.Text = success ? "更新完成" : "更新未完成";
                _stageText.ForeColor = success ? Good : Color.FromArgb(255, 154, 132);
                _speed.Text = "";
                Log(message);
                ModernMessageBox.Show(this, message, success ? "更新完成" : "更新未完成",
                    MessageBoxButtons.OK, success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }));
        }

        private void RunUpdate()
        {
            try
            {
                List<string> blocked = IncrementalApplier.BlockingProcesses();
                if (blocked.Count > 0)
                    throw new SwitchException("请先完全退出游戏、官方启动器与更新程序（" + String.Join("、", blocked.ToArray()) +
                        "），避免更新时写入冲突。");

                SetStage("正在核对官方版本…");
                string clientDir = ResourcePackPlanner.ResolveClientDir(_options, _region);
                string appId = ResourcePackPlanner.LocalAppId(clientDir);
                if (String.IsNullOrEmpty(appId)) appId = _region == Srv.China ? "10003" : "50004";
                OfficialChannel channel = OfficialChannelReader.Read(_options.LauncherDir(_region), appId);
                OfficialIndex index = ResourcePackPlanner.FetchIndex(channel);
                PackInfo livePack = index.Pack(_tier);
                string target = livePack == null ? "" : livePack.Version;
                string local = ResourcePackPlanner.LocalBundleVersion(clientDir, _tier);
                if (String.IsNullOrEmpty(target))
                    throw new SwitchException("官方 index.json 中没有当前档位的目标版本。");
                if (String.Equals(local, target, StringComparison.OrdinalIgnoreCase))
                {
                    Finish(true, "本地版本已是官方正式版 " + target + "，无需更新。");
                    return;
                }

                List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, _tier);
                string from = local;
                if (String.IsNullOrEmpty(from))
                {
                    PackInfo pre;
                    if (index.PredownloadPacks.TryGetValue(_tier, out pre))
                        from = ResourcePackPlanner.InferPatchSourceVersion(clientDir, _tier, pre);
                }
                if (String.IsNullOrEmpty(from))
                    Log("无法确定增量起点版本，将直接使用官方资源包更新。");
                string hpatchz = IncrementalApplyPlanner.FindHpatchz(_options.LauncherDir(_region));

                // Path A: a complete local predownload cache wins. It can be applied even
                // after the official index drops its predownload section at maintenance end.
                List<ApplyPackPlan> plans = new List<ApplyPackPlan>();
                if (!String.IsNullOrEmpty(from))
                {
                    foreach (string pack in packs)
                    {
                        PackInfo pre;
                        ApplyPackPlan plan = null;
                        if (index.HasPredownload && index.PredownloadPacks.TryGetValue(pack, out pre) &&
                            String.Equals(pre.Version, target, StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                plan = IncrementalApplyPlanner.BuildPack(index, _region, pack, clientDir,
                                    null, from, hpatchz, null);
                            }
                            catch (Exception ex) { Log(pack + " 在线增量计划不可用：" + ex.Message); }
                        }
                        if (plan == null)
                            plan = IncrementalApplyPlanner.BuildLocalPack(clientDir, pack, target, from, hpatchz);
                        if (plan == null || plan.Missing.Count > 0)
                        {
                            if (plan != null) Log(pack + " 本地预下载不完整（" + plan.Missing.Count + " 项），改用官方资源包。");
                            plans.Clear();
                            break;
                        }
                        plans.Add(plan);
                    }
                }

                if (plans.Count == packs.Count && plans.Count > 0)
                {
                    SetSource("来源：本地预下载缓存 · " + from + " → " + target + "（不重新下载官方包）");
                    SetStage("检测到本地预下载资源，正在应用本地更新…");
                    int migrated = 0, deleted = 0, fallback = 0, failed = 0;
                    foreach (ApplyPackPlan plan in plans)
                    {
                        ApplyPackResult result = IncrementalApplier.Apply(plan, false, Log);
                        migrated += result.Migrated;
                        deleted += result.Deleted;
                        fallback += result.FallbackFiles;
                        failed += result.Failed;
                        foreach (string error in result.Errors) Log("  失败：" + error);
                    }
                    string message = failed == 0 ? "本地预下载更新完成。" : "本地预下载更新部分未完成。";
                    message += "\r\n版本 " + from + " → " + target + "；迁移 " + migrated + " 个文件，删除 " + deleted +
                        " 个旧文件，回退下载 " + fallback + "，失败 " + failed + "。";
                    Finish(failed == 0, message);
                    return;
                }

                // Path B: no usable local cache -> pull the official resource pack directly.
                SetSource("来源：官方 CDN 资源包 · 正式版 " + target + "（本地预下载不完整）");
                SetStage("正在从官方拉取资源包…");
                ResourcePlan installPlan = ResourcePackPlanner.BuildInstallPlan(index, _region, _tier, clientDir, true, true, null);
                Log("官方资源包 " + installPlan.Version + "：清单 " + installPlan.FileCount + " 项，待下载 " +
                    installPlan.Items.Count + " 项 / " + ResourcePackDownloader.FormatBytes(installPlan.TotalBytes) + "。");
                ResourceDownloadResult downloadResult = ResourcePackDownloader.Execute(installPlan, false, null, SetProgress);
                if (downloadResult.Failed > 0)
                {
                    foreach (string error in downloadResult.Errors) Log("  失败：" + error);
                    Finish(false, "官方资源包拉取失败 " + downloadResult.Failed + " 项，游戏文件未改写完整。可再次点击「更新」续做。");
                    return;
                }
                IncrementalApplier.RegisterBundleVersion(clientDir, _tier, target);
                Finish(true, "已从官方资源包更新到 " + target + "：下载 " + downloadResult.Downloaded +
                    " 项 / " + ResourcePackDownloader.FormatBytes(downloadResult.Bytes) + "，版本已登记。");
            }
            catch (Exception ex)
            {
                Finish(false, ex.Message);
            }
        }
    }
}
