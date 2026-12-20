using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WuWaSwitch
{
    internal static class CliProgram
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            try
            {
                Manager manager = new Manager(ManagerOptions.Defaults());
                string command = args.Length == 0 ? "status" : args[0].ToLowerInvariant();
                if (command == "status" || command == "inspect")
                {
                    PrintStatus(manager.Inspect(true));
                    return 0;
                }
                if (command == "switch" && args.Length >= 2)
                {
                    PrintStatus(manager.SwitchTo(Regions.Parse(args[1])));
                    return 0;
                }
                if (command == "migrate")
                {
                    Region initial = args.Length >= 3 && args[1] == "--initial" ? Regions.Parse(args[2]) : Region.Global;
                    PrintStatus(manager.Migrate(initial));
                    return 0;
                }
                if (command == "repair")
                {
                    PrintStatus(manager.Repair());
                    return 0;
                }
                if (command == "restore")
                {
                    PrintStatus(manager.RestoreLegacy());
                    return 0;
                }
                if (command == "launch" && args.Length >= 2)
                {
                    Region region = Regions.Parse(args[1]);
                    ManagerStatus status = manager.Inspect(false);
                    if (!status.IsReady || !String.Equals(status.ActiveKey, Regions.Key(region), StringComparison.OrdinalIgnoreCase))
                        manager.SwitchTo(region);
                    manager.LaunchOfficial(region);
                    Console.WriteLine("已打开" + Regions.DisplayName(region) + "官方启动器。");
                    return 0;
                }
                if (command == "gacha" && args.Length >= 2)
                {
                    return RunGacha(manager, args);
                }
                if (command == "account")
                {
                    return RunAccount(args);
                }
                if (command == "resources" && args.Length >= 2)
                {
                    return RunResources(manager, args);
                }
                Console.Error.WriteLine("用法: WuWaCli status | switch cn|global | migrate [--initial cn|global] | repair | restore | launch cn|global");
                Console.Error.WriteLine("      WuWaCli gacha status | scan | sync-link <url> | import <json> | export <uid|all> <path>");
                Console.Error.WriteLine("      WuWaCli account [--cached]");
                Console.Error.WriteLine("      WuWaCli resources status|verify|plan|download [--region cn|global] [--tier uhd|hd|sd] [--force-md5] [--dry-run] [--allow-untested]");
                return 64;
            }
            catch (SwitchException ex)
            {
                Console.Error.WriteLine("操作被阻止: " + ex.Message);
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("发生错误: " + ex);
                return 1;
            }
        }

        private static void PrintStatus(ManagerStatus status)
        {
            Console.WriteLine(status.Heading + (status.IsReady ? "（受管布局已启用）" : ""));
            Console.WriteLine(status.Detail);
            Console.WriteLine("活动版本: " + (status.ActiveKey ?? "无"));
            Console.WriteLine("正在运行: 游戏=[" + String.Join(", ", status.GameProcesses) + "] 启动器=[" +
                String.Join(", ", status.LauncherProcesses) + "] 更新器=[" + String.Join(", ", status.UpdaterProcesses) + "]");
            foreach (RegionSnapshotInfo info in status.Regions)
            {
                Console.WriteLine();
                Console.WriteLine("[" + info.Name + "] " + info.Key + "  AppID=" + info.AppId + "  版本=" + info.GameVersion +
                    "  画质包=" + info.ResourceTier + "  启动器=" + info.LauncherVersion);
                Console.WriteLine("  数据区: " + info.SnapshotPath + "  存在=" + info.SnapshotExists);
                Console.WriteLine("  原始数据: " + info.LegacyPath + "  实体存在=" + info.LegacyIsRealDirectory);
                Console.WriteLine("  原入口: " + info.LauncherGameLink + "  解析正确=" + info.LauncherLinkResolvesToSnapshot);
                Console.WriteLine("  文件数=" + info.GameFiles + "  字节=" + info.GameBytes + "  (" +
                    (info.GameBytes / 1073741824.0).ToString("F2") + " GiB)");
            }
        }

        private static int RunGacha(Manager manager, string[] args)
        {
            string customRoot = Environment.GetEnvironmentVariable("WUWA_GACHA_ROOT");
            string root = String.IsNullOrEmpty(customRoot) ? System.IO.Path.Combine(ManagerOptions.Defaults().AppRoot, "gacha") : customRoot;
            GachaService service = new GachaService(new GachaArchiveStore(root), new HttpGachaTransport(), manager.Log);
            string sub = args[1].ToLowerInvariant();
            if (sub == "status")
            {
                GachaArchive archive = service.LoadArchive();
                Console.WriteLine("抽卡档案: " + service.Store.DataFile);
                if (archive.Accounts.Count == 0) Console.WriteLine("尚无记录。");
                foreach (GachaAccount account in archive.Accounts)
                {
                    GachaAccountStats stats = GachaAccountStats.Compute(account);
                    Console.WriteLine();
                    Console.WriteLine(GachaRules.RegionName(account.Region) + " UID " + account.Uid + "：共 " + stats.TotalPulls +
                        " 抽，五星 " + stats.FiveStars + "，四星 " + stats.FourStars + "，五星出率 " + stats.FiveStarPercent.ToString("0.00") + "%");
                    if (stats.Earliest != null) Console.WriteLine("  时间范围: " + stats.Earliest + " → " + stats.Latest);
                    Console.WriteLine("  上次完整同步: " + (String.IsNullOrEmpty(account.LastSyncAt) ? "无" : account.LastSyncAt) +
                        "；状态: " + (String.IsNullOrEmpty(account.LastSyncStatus) ? "imported" : account.LastSyncStatus));
                    foreach (KeyValuePair<int, int> pool in stats.ByPool.OrderBy(p => p.Key)) Console.WriteLine("    " + GachaPools.DisplayName(pool.Key) + ": " + pool.Value);
                }
                return 0;
            }
            if (sub == "scan")
            {
                GachaSyncResult result = service.SyncLatestFromGameLogs(delegate(string s) { Console.WriteLine(s); }, delegate(int p, int total) { Console.WriteLine("  [" + p + "/" + total + "] " + GachaPools.DisplayName(p)); });
                PrintSync(result);
                return 0;
            }
            if (sub == "sync-link" && args.Length >= 3)
            {
                PrintSync(service.SyncFromUrl(args[2], null));
                return 0;
            }
            if (sub == "import" && args.Length >= 3)
            {
                GachaImportResult result = service.ImportJson(System.IO.File.ReadAllText(args[2], Encoding.UTF8));
                Console.WriteLine("读取 " + result.Received + " 条，新增 " + result.Added + " 条。");
                foreach (string detail in result.Details) Console.WriteLine("  " + detail);
                return 0;
            }
            if (sub == "export" && args.Length >= 4)
            {
                if (args[2] == "all") Console.WriteLine("已导出全部账号，共 " + service.ExportAll(args[3]) + " 条 → " + args[3]);
                else Console.WriteLine("已导出 " + args[2] + "，共 " + service.ExportAccount(args[2], args[3]) + " 条 → " + args[3]);
                return 0;
            }
            Console.Error.WriteLine("用法: WuWaCli gacha status | scan | sync-link <url> | import <json> | export <uid|all> <path>");
            return 64;
        }

        private static void PrintSync(GachaSyncResult result)
        {
            Console.WriteLine((result.Partial ? "部分同步完成" : "同步完成") + "：" + GachaRules.RegionName(result.Region) + " UID " + GachaRules.MaskUid(result.Uid));
            Console.WriteLine("  官方返回 " + result.Received + " 条；新增 " + result.Added + " 条；档案现有 " + result.Total + " 条。");
            foreach (string warning in result.Warnings) Console.WriteLine("  警告: " + warning);
        }

        private static int RunResources(Manager manager, string[] args)
        {
            ManagerOptions options = manager.Options;
            string sub = args[1].ToLowerInvariant();
            string tier = "";
            string regionKey = "";
            bool forceMd5 = false;
            bool dryRun = false;
            bool allowUntested = false;
            for (int i = 2; i < args.Length; i++)
            {
                string a = args[i];
                if (a.Equals("--tier", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) tier = args[++i];
                else if (a.Equals("--region", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) regionKey = args[++i];
                else if (a.Equals("--force-md5", StringComparison.OrdinalIgnoreCase)) forceMd5 = true;
                else if (a.Equals("--dry-run", StringComparison.OrdinalIgnoreCase)) dryRun = true;
                else if (a.Equals("--allow-untested", StringComparison.OrdinalIgnoreCase)) allowUntested = true;
                else if (a.Equals("cn", StringComparison.OrdinalIgnoreCase) || a.Equals("global", StringComparison.OrdinalIgnoreCase)) regionKey = a;
            }
            if (String.IsNullOrEmpty(regionKey))
            {
                ManagerStatus current = manager.Inspect(false);
                regionKey = String.IsNullOrEmpty(current.ActiveKey) ? "cn" : current.ActiveKey;
            }
            Region region = Regions.Parse(regionKey);
            string clientDir = ResourcePackPlanner.ResolveClientDir(options, region);
            string launcherDir = options.LauncherDir(region);
            string appId = ResourcePackPlanner.LocalAppId(clientDir);
            if (String.IsNullOrEmpty(appId)) appId = region == Region.China ? "10003" : "50004";
            OfficialChannel channel = OfficialChannelReader.Read(launcherDir, appId);
            OfficialIndex index = ResourcePackPlanner.FetchIndex(channel);

            if (sub == "status")
            {
                Console.WriteLine("[" + Regions.DisplayName(region) + "] 官方资源通道");
                Console.WriteLine("  启动器配置: " + channel.SourcePath);
                Console.WriteLine("  index: " + channel.ConfigUrl);
                Console.WriteLine("  CDN: " + index.CdnUrl);
                Console.WriteLine("  官方档位: " + String.Join(", ", index.Bundles.ToArray()));
                ResourceScanInfo scan = ResourceTierScanner.Scan(clientDir);
                foreach (string t in new string[] { "UHD", "HD", "SD" })
                {
                    PackInfo pack = index.Pack(t.ToLowerInvariant());
                    string localVersion = ResourcePackPlanner.LocalBundleVersion(clientDir, t.ToLowerInvariant());
                    bool installed = scan.InstalledTiers.Any(x => String.Equals(x, t, StringComparison.OrdinalIgnoreCase)) ||
                        File.Exists(System.IO.Path.Combine(clientDir, "Client", "Content", t, "pakchunk0-" + t + "-WindowsNoEditor.pak"));
                    Console.WriteLine("  " + t + ": 官方 " + (pack == null ? "无" : pack.Version + " / " + ResourcePackDownloader.FormatBytes(pack.Size)) +
                        "；本地 " + (String.IsNullOrEmpty(localVersion) ? "未登记" : localVersion) + "；已安装=" + installed);
                }
                return 0;
            }
            if (sub == "verify")
            {
                Console.WriteLine("[" + Regions.DisplayName(region) + "] 资源完整性（按官方清单逐档校验" + (forceMd5 ? "，含 MD5" : "，含文件大小") + "）");
                Console.WriteLine("  CDN: " + index.CdnUrl + "；目标: " + clientDir);
                List<TierIntegrity> reports = ResourceIntegrityChecker.Check(index, region, clientDir, forceMd5, null);
                foreach (TierIntegrity report in reports)
                {
                    Console.WriteLine("  " + report.Tier.ToUpperInvariant() + ": " +
                        (report.Checked ? report.Summary : "无法校验：" + report.Error) +
                        "  [" + report.Existing + "/" + report.Total + " 项]" +
                        (report.Checked && !report.Complete ? "，待补 " + ResourcePackDownloader.FormatBytes(report.MissingBytes) : ""));
                }
                return 0;
            }
            if (sub == "plan" || sub == "download")
            {
                if (String.IsNullOrEmpty(tier)) tier = "uhd";
                ResourcePlan plan = ResourcePackPlanner.BuildInstallPlan(index, region, tier, clientDir, forceMd5, allowUntested, null);
                PrintPlan(plan);
                if (sub == "plan") return 0;
                if (plan.Items.Count == 0) { Console.WriteLine("无需下载，档位文件已完整。"); return 0; }
                ResourceDownloadResult result = ResourcePackDownloader.Execute(plan, dryRun, System.Console.WriteLine);
                Console.WriteLine("下载完成：成功 " + result.Downloaded + "，跳过 " + result.Skipped + "，失败 " + result.Failed +
                    "，共 " + ResourcePackDownloader.FormatBytes(result.Bytes) + "。");
                foreach (string error in result.Errors) Console.WriteLine("  失败: " + error);
                return result.Failed == 0 ? 0 : 3;
            }
            Console.Error.WriteLine("未知资源子命令: " + sub);
            return 64;
        }

        private static void PrintPlan(ResourcePlan plan)
        {
            Console.WriteLine("[" + Regions.DisplayName(plan.Region) + " / " + plan.Tier.ToUpperInvariant() + "] " +
                "资源包 " + plan.Version);
            Console.WriteLine("  CDN: " + plan.CdnUrl);
            Console.WriteLine("  目标目录: " + plan.RootDir);
            Console.WriteLine("  清单文件 " + plan.FileCount + " 项，已符合 " + plan.Existing + "，缺失 " + plan.Missing +
                "，大小不符 " + plan.SizeMismatch + "，MD5 不符 " + plan.Md5Mismatch);
            Console.WriteLine("  待下载 " + plan.Items.Count + " 项，共 " + ResourcePackDownloader.FormatBytes(plan.TotalBytes) + "。");
            if (!String.IsNullOrEmpty(plan.Warning)) Console.WriteLine("  注意: " + plan.Warning);
            foreach (DownloadItem item in plan.Items.Take(12)) Console.WriteLine("    " + item.Reason + "  " + item.Entry.Dest + "  " + ResourcePackDownloader.FormatBytes(item.Entry.Size));
            if (plan.Items.Count > 12) Console.WriteLine("    … 其余 " + (plan.Items.Count - 12) + " 项");
        }

        private static int RunAccount(string[] args)
        {
            List<LauncherAccountSession> candidates = AccountSessionReader.ReadCandidates();
            if (candidates.Count == 0)
            {
                Console.Error.WriteLine("未找到官方启动器账号会话或缓存。请先启动并登录官方启动器，等首页账号卡片加载完成。");
                return 2;
            }
            Console.WriteLine("找到 " + candidates.Count + " 个官方启动器账号会话（令牌仅保留在内存，不输出）。");
            foreach (LauncherAccountSession c in candidates)
            {
                AccountGameData d = c.CachedSnapshot;
                Console.WriteLine("  客户端=" + c.LauncherClientId + " AppID=" + c.AppId + " Region=" + c.Region +
                    " 可实时查询=" + c.CanRefreshLive + (d == null ? " 无快照" : " 缓存快照=" + d.Name + " Lv." + d.Level + " 体力" + d.Energy + "/" + d.MaxEnergy));
            }
            int index = 0;
            for (int i = 1; i + 1 < args.Length; i++)
                if (args[i].Equals("--index", StringComparison.OrdinalIgnoreCase)) Int32.TryParse(args[i + 1], out index);
            if (index < 0 || index >= candidates.Count) index = 0;
            LauncherAccountSession selected = candidates[index];
            if (args.Length >= 2 && args.Any(a => a.Equals("--cached", StringComparison.OrdinalIgnoreCase)))
            {
                PrintAccountData(selected.CachedSnapshot, "官方启动器缓存");
                return selected.CachedSnapshot == null ? 2 : 0;
            }
            try
            {
                LiveAccountSnapshot live = AccountLiveClient.Refresh(selected);
                PrintAccountData(live.Data, live.Note + "，刷新于 " + live.RefreshedAt.ToString("yyyy-MM-dd HH:mm:ss"));
                return 0;
            }
            catch (AccountException ex)
            {
                Console.Error.WriteLine("实时查询失败：" + ex.Message);
                if (selected.CachedSnapshot != null)
                {
                    Console.WriteLine("显示官方启动器最近一次缓存快照：");
                    PrintAccountData(selected.CachedSnapshot, "缓存");
                    return 3;
                }
                return 2;
            }
        }

        private static void PrintAccountData(AccountGameData d, string source)
        {
            if (d == null) return;
            Console.WriteLine("  来源: " + source);
            Console.WriteLine("  昵称: " + d.Name + "  特征码: " + d.Id + "  联觉等级: " + d.Level + "  索拉等级: " + d.WorldLevel);
            Console.WriteLine("  结晶波片: " + d.Energy + "/" + d.MaxEnergy + "  回满: " + (d.EnergyRecoverTime > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(d.EnergyRecoverTime).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "已满"));
            Console.WriteLine("  结晶波频: " + d.StoreEnergy + "/" + d.MaxStoreEnergy + "  活跃度: " + d.Liveness + "/" + d.LivenessMaxCount);
            Console.WriteLine("  先遣电台: 等级" + d.BattlePass.Level + "  本周经验 " + d.BattlePass.WeekExp + "/" + d.BattlePass.WeekMaxExp);
            Console.WriteLine("  角色数: " + d.RoleNum + "  活跃天数: " + d.ActiveDays + "  周本次数: " + d.WeeklyInstCount);
        }
    }
}
