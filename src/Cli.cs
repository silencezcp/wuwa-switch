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
                Console.Error.WriteLine("用法: WuWaCli status | switch cn|global | migrate [--initial cn|global] | repair | restore");
                Console.Error.WriteLine("      WuWaCli gacha status | scan | sync-link <url> | import <json> | export <uid|all> <path> | webdav <config-show|config-set|test|sync|restore>");
                Console.Error.WriteLine("      WuWaCli account [--cached]");
                Console.Error.WriteLine("      WuWaCli resources status|verify|plan|download|predownload|apply|update|delete [--region cn|global] [--tier uhd|hd|sd] [--force-md5] [--dry-run] [--allow-untested] [--cache-root <目录>] [--from-version <版本>] [--packs common,uhd] [--allow-unopened]");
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
            if (sub == "webdav")
            {
                return RunWebDav(service, root, args);
            }
            Console.Error.WriteLine("用法: WuWaCli gacha status | scan | sync-link <url> | import <json> | export <uid|all> <path>");
            Console.Error.WriteLine("      WuWaCli gacha webdav config-show | config-set [--url <url>] [--dir <目录>] [--user <账号>] [--pass <应用密码>] [--auto on|off] | test | sync | restore");
            return 64;
        }

        private static int RunWebDav(GachaService service, string root, string[] args)
        {
            string action = args.Length >= 3 ? args[2].ToLowerInvariant() : "config-show";
            WebDavSettings settings = WebDavSettingsStore.Load(root);

            if (action == "config-show")
            {
                Console.WriteLine("WebDAV 设置文件: " + WebDavSettingsStore.SettingsFile(root));
                Console.WriteLine("  服务器地址: " + (String.IsNullOrEmpty(settings.Url) ? "（未设置）" : settings.Url));
                Console.WriteLine("  远端目录:   " + settings.RemoteDir);
                Console.WriteLine("  账号:       " + (String.IsNullOrEmpty(settings.Username) ? "（未设置）" : settings.Username));
                Console.WriteLine("  应用密码:   " + (String.IsNullOrEmpty(settings.Password) ? "（未设置）" : "已保存（加密）"));
                Console.WriteLine("  自动同步:   " + (settings.AutoSync ? "开启" : "关闭"));
                Console.WriteLine("  上次同步:   " + (String.IsNullOrEmpty(settings.LastSyncAt) ? "无" : settings.LastSyncAt));
                return 0;
            }

            if (action == "config-set")
            {
                // Never log or echo the password.
                for (int i = 3; i + 1 < args.Length; i += 2)
                {
                    string key = args[i].ToLowerInvariant();
                    string value = args[i + 1];
                    if (key == "--url") settings.Url = value.Trim().TrimEnd('/');
                    else if (key == "--dir") settings.RemoteDir = value.Trim().Trim('/');
                    else if (key == "--user") settings.Username = value;
                    else if (key == "--pass") settings.Password = value;
                    else if (key == "--auto") settings.AutoSync = String.Equals(value, "on", StringComparison.OrdinalIgnoreCase) || value == "1";
                    else { Console.Error.WriteLine("未知参数: " + key); return 64; }
                }
                if (!String.IsNullOrWhiteSpace(settings.Url) &&
                    !Uri.IsWellFormedUriString(settings.Url, UriKind.Absolute))
                {
                    Console.Error.WriteLine("服务器地址不是有效的 URL（需以 http:// 或 https:// 开头）。");
                    return 2;
                }
                WebDavSettingsStore.Save(root, settings);
                Console.WriteLine("WebDAV 设置已保存（密码已加密，不会明文写入）。");
                return 0;
            }

            if (action == "test" || action == "sync" || action == "restore")
            {
                if (!settings.IsConfigured)
                {
                    Console.Error.WriteLine("尚未配置 WebDAV。请先执行: WuWaCli gacha webdav config-set --url <地址> --user <账号> --pass <应用密码>");
                    return 2;
                }
                WebDavGachaSync sync = new WebDavGachaSync(settings, new HttpWebDavTransport(), service,
                    delegate(string line) { Console.WriteLine("  " + line); }, 0);
                WebDavSyncResult result = action == "test" ? sync.TestConnection() : (action == "restore" ? sync.Restore() : sync.Sync());
                Console.WriteLine((result.Success ? "成功: " : "失败: ") + result.Message);
                foreach (string detail in result.Details) Console.WriteLine("  " + detail);
                if (result.Success && action == "sync")
                {
                    settings.LastSyncAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
                    WebDavSettingsStore.Save(root, settings);
                }
                return result.Success ? 0 : 1;
            }

            Console.Error.WriteLine("用法: WuWaCli gacha webdav config-show | config-set [--url <url>] [--dir <目录>] [--user <账号>] [--pass <应用密码>] [--auto on|off] | test | sync | restore");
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
            string cacheRoot = null;
            string fromVersion = null;
            string packsArg = null;
            bool allowUnopened = false;
            for (int i = 2; i < args.Length; i++)
            {
                string a = args[i];
                if (a.Equals("--tier", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) tier = args[++i];
                else if (a.Equals("--region", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) regionKey = args[++i];
                else if (a.Equals("--cache-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) cacheRoot = args[++i];
                else if (a.Equals("--from-version", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) fromVersion = args[++i];
                else if (a.Equals("--packs", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) packsArg = args[++i];
                else if (a.Equals("--allow-unopened", StringComparison.OrdinalIgnoreCase)) allowUnopened = true;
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
            if (sub == "delete") return RunDelete(manager, options, region, tier, dryRun);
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
                Console.WriteLine("  预下载开关: " + index.PredownloadSwitch + "；当前预下载: " + (index.HasPredownload ? "已开放" : "未开放"));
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
            if (sub == "predownload")
            {
                if (String.IsNullOrEmpty(tier)) tier = "uhd";
                List<string> packNames;
                if (!String.IsNullOrEmpty(packsArg))
                    packNames = packsArg.Split(',').Select(x => x.Trim().ToLowerInvariant())
                        .Where(x => x.Length > 0).Distinct().ToList();
                else packNames = new List<string> { ResourcePackPlanner.NormalizeTier(tier) };
                int exit = 0;
                foreach (string packName in packNames)
                {
                    // Default: the official launcher's own <game>/launcherDownload/<pack>/<version>.
                    // --cache-root <dir> switches back to an isolated cache.
                    ResourcePlan plan = ResourcePackPlanner.BuildPredownloadPack(index, region, packName,
                        clientDir, cacheRoot, fromVersion, null, forceMd5, null);
                    PrintPlan(plan);
                    string planPath = System.IO.Path.Combine(plan.RootDir, "wuwa-switch-plan.json");
                    ResourcePackDownloader.WritePlanFile(plan, planPath);
                    Console.WriteLine("计划已保存: " + planPath);
                    if (plan.Items.Count == 0) { Console.WriteLine("预下载目录已完整：" + plan.RootDir); continue; }
                    ResourceDownloadResult result = ResourcePackDownloader.Execute(plan, dryRun, System.Console.WriteLine);
                    Console.WriteLine("预下载完成 [" + packName + "]：成功 " + result.Downloaded + "，跳过 " + result.Skipped +
                        "，失败 " + result.Failed + "，目录 " + plan.RootDir + "。只写预下载目录，不改动当前游戏文件。");
                    foreach (string error in result.Errors) Console.WriteLine("  失败: " + error);
                    if (result.Failed > 0) exit = 3;
                }
                if (packNames.Count == 1)
                    Console.WriteLine("提示：完整更新需要 common 分包，可用 --packs common," + packNames[0] + " 一次备齐；备齐后用 resources apply 应用。");
                return exit;
            }
            if (sub == "apply")
            {
                return RunApply(manager, index, region, clientDir, tier, cacheRoot, fromVersion, packsArg,
                    allowUnopened, dryRun, forceMd5);
            }
            if (sub == "update")
            {
                return RunUpdate(manager, index, region, clientDir, tier, packsArg, fromVersion,
                    allowUnopened, dryRun, forceMd5);
            }
            Console.Error.WriteLine("未知资源子命令: " + sub);
            return 64;
        }

        // Destructive and offline-capable: deletes one quality tier's game content, tier-only
        // optional/video resources, its launcherDownload cache and version registrations.
        private static int RunDelete(Manager manager, ManagerOptions options, Region region, string tier, bool dryRun)
        {
            if (String.IsNullOrEmpty(tier))
            {
                Console.Error.WriteLine("请用 --tier 指定要删除的档位：uhd、hd 或 sd。");
                return 64;
            }
            TierRemovalPlan plan = TierResourceRemover.Plan(options, region, tier);
            if (!String.IsNullOrEmpty(plan.Error)) { Console.Error.WriteLine(plan.Error); return 2; }
            Console.WriteLine("[" + Regions.DisplayName(region) + " / " + plan.TierUpper + "] 删除画质资源（内容 + 可选/视频资源 + launcherDownload 缓存 + 版本登记）");
            Console.WriteLine("  客户端: " + plan.ClientDir);
            Console.WriteLine("  " + TierResourceRemover.DescribePlan(plan));
            if (!plan.AnythingToRemove) { Console.WriteLine("没有可删除的 " + plan.TierUpper + " 资源。"); return 0; }
            foreach (TierRemovalItem item in plan.Items)
                Console.WriteLine("  " + (item.IsDirectory ? "[目录] " : "[文件] ") + item.Kind + "  " + item.Path +
                    "  " + ResourcePackDownloader.FormatBytes(item.Bytes) +
                    (item.Files > 1 ? " / " + item.Files + " 个文件" : ""));
            if (plan.HasRegistration)
                Console.WriteLine("  [登记] 将清除 launcherDownloadConfig.json、launcherDownload\\launcherDownloadConfig.json 与 launcherDownloadConfig\\" +
                    plan.Tier + ".json 中的 " + plan.TierUpper + " 登记");
            if (!dryRun)
            {
                ManagerStatus status = manager.Inspect(false);
                int running = status.GameProcesses.Count + status.LauncherProcesses.Count + status.UpdaterProcesses.Count;
                if (running > 0)
                {
                    Console.Error.WriteLine("检测到游戏/官方启动器/更新器仍在运行（" + running + " 个进程），请先完全退出后再删除画质资源。");
                    return 5;
                }
            }
            TierRemovalResult result = TierResourceRemover.Execute(options, region, tier, plan, dryRun, System.Console.WriteLine);
            Console.WriteLine((dryRun ? "演练完成" : "删除完成") + "：" + result.RemovedEntries + " 项 / " +
                ResourcePackDownloader.FormatBytes(result.RemovedBytes) + "（" + result.RemovedFiles + " 个文件）" +
                (result.ConfigUpdated ? "，已更新版本登记" : "") + "。");
            foreach (string error in result.Errors) Console.Error.WriteLine("  失败: " + error);
            if (result.Errors.Count > 0) return 3;
            if (!dryRun) Console.WriteLine("提示：该档位已不可用于启动；需要时可在主页点击该档位重新下载。");
            return 0;
        }

        private static int RunApply(Manager manager, OfficialIndex index, Region region, string clientDir,
            string tier, string cacheRoot, string fromVersion, string packsArg, bool allowUnopened,
            bool dryRun, bool forceMd5)
        {
            tier = ResourcePackPlanner.NormalizeTier(String.IsNullOrEmpty(tier) ? "uhd" : tier);
            List<string> packs;
            if (!String.IsNullOrEmpty(packsArg))
            {
                packs = packsArg.Split(',').Select(x => x.Trim().ToLowerInvariant())
                    .Where(x => x.Length > 0).Distinct().ToList();
            }
            else packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
            if (packs.Count == 0) { Console.Error.WriteLine("没有需要应用的分包。"); return 64; }

            string from = fromVersion;
            if (String.IsNullOrEmpty(from)) from = ResourcePackPlanner.LocalBundleVersion(clientDir, tier);
            if (String.IsNullOrEmpty(from))
            {
                PackInfo tierPack;
                if (index.PredownloadPacks.TryGetValue(tier, out tierPack))
                    from = ResourcePackPlanner.InferPatchSourceVersion(clientDir, tier, tierPack);
            }
            if (String.IsNullOrEmpty(from))
            {
                Console.Error.WriteLine("无法确定增量起点版本，请用 --from-version <版本> 显式指定。");
                return 64;
            }

            // Guard: applying 4.0 resources while the official channel still serves 3.8
            // would produce a client that cannot log in. Wait for the maintenance to end.
            foreach (string pack in packs)
            {
                PackInfo pre;
                if (!index.PredownloadPacks.TryGetValue(pack, out pre))
                {
                    Console.Error.WriteLine("官方预下载配置中没有 " + pack + " 分包。");
                    return 64;
                }
                PackInfo live = index.Pack(pack);
                bool open = live != null && String.Equals(live.Version, pre.Version, StringComparison.OrdinalIgnoreCase);
                if (!open && !allowUnopened)
                {
                    Console.Error.WriteLine("官方正式版本仍是 " + (live == null ? "未知" : live.Version) + "，" +
                        pre.Version + " 尚未开放；请在维护结束后再执行 apply，或用 --allow-unopened 强制演练。");
                    return 4;
                }
            }

            if (!dryRun)
            {
                ManagerStatus status = manager.Inspect(false);
                int running = status.GameProcesses.Count + status.LauncherProcesses.Count + status.UpdaterProcesses.Count;
                if (running > 0)
                {
                    Console.Error.WriteLine("检测到游戏/官方启动器仍在运行（" + running + " 个进程），请先完全退出后再应用增量更新。");
                    return 5;
                }
            }
            string hpatchz = IncrementalApplyPlanner.FindHpatchz(manager.Options.LauncherDir(region));
            string targetVersion = index.PredownloadPacks[packs[0]].Version;
            Console.WriteLine("[" + Regions.DisplayName(region) + "] 应用增量更新 " + from + " → " +
                targetVersion + "；分包 " + String.Join(", ", packs.ToArray()));
            Console.WriteLine("  补丁器: " + (String.IsNullOrEmpty(hpatchz) ? "未找到官方 hpatchz.exe（差分组回退完整下载）" : hpatchz));
            int exit = 0;
            int cleanedFiles = 0, failedClean = 0;
            long freedBytes = 0;
            // A previous run may have applied (and already deleted) some packs before stopping;
            // only the remaining packs need to be processed.
            HashSet<string> appliedPacks = IncrementalApplyPlanner.AppliedPacks(clientDir, tier, targetVersion);
            List<string> pendingPacks = packs.Where(x => !appliedPacks.Contains(x)).ToList();
            if (appliedPacks.Count > 0 && pendingPacks.Count == 0)
            {
                if (!dryRun)
                {
                    try
                    {
                        IncrementalApplier.RegisterBundleVersion(clientDir, tier, targetVersion);
                        IncrementalApplyPlanner.ClearAppliedPacks(clientDir, tier);
                    }
                    catch (Exception ex) { Console.Error.WriteLine("  登记版本失败：" + ex.Message); return 3; }
                }
                Console.WriteLine("  所有分包均已在此前的更新中应用，无需重复处理。");
                return 0;
            }
            foreach (string pack in pendingPacks)
            {
                ApplyPackPlan plan;
                try { plan = IncrementalApplyPlanner.BuildPack(index, region, pack, clientDir, cacheRoot, from, hpatchz, null); }
                catch (Exception ex) { Console.Error.WriteLine("  " + pack + " 计划失败：" + ex.Message); return 3; }
                PrintApplyPlan(plan, forceMd5);
                if (!dryRun && plan.Missing.Count > 0)
                {
                    Console.Error.WriteLine("  预下载缓存未就绪，请先执行：resources predownload --packs " +
                        String.Join(",", packs.ToArray()) + " --tier " + tier + "。");
                    return 3;
                }
                ApplyPackResult result = IncrementalApplier.Apply(plan, dryRun, System.Console.WriteLine, null, false);
                Console.WriteLine("  " + pack + " 应用" + (dryRun ? "演练" : "完成") + "：迁移 " + result.Migrated +
                    "，回退下载 " + result.FallbackFiles + "，删除 " + result.Deleted + "，失败 " + result.Failed);
                foreach (string error in result.Errors.Take(10)) Console.WriteLine("    失败: " + error);
                if (result.Failed > 0) { exit = 3; break; }
                if (!dryRun)
                {
                    // Apply one pack, delete one: remove this pack's downloaded cache right away.
                    CacheCleanupResult cleanup = IncrementalApplier.CleanupDownloadedCache(plan, System.Console.WriteLine);
                    cleanedFiles += cleanup.DeletedFiles;
                    freedBytes += cleanup.FreedBytes;
                    failedClean += cleanup.FailedFiles;
                    try { IncrementalApplyPlanner.RecordAppliedPack(clientDir, tier, pack, targetVersion); }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("  记录已应用分包失败：" + ex.Message);
                        exit = 3;
                        break;
                    }
                }
            }
            if (!dryRun && exit == 0)
            {
                try
                {
                    IncrementalApplier.RegisterBundleVersion(clientDir, tier, targetVersion);
                    IncrementalApplyPlanner.ClearAppliedPacks(clientDir, tier);
                }
                catch (Exception ex) { Console.Error.WriteLine("  登记版本失败：" + ex.Message); exit = 3; }
                if (cleanedFiles > 0)
                    Console.WriteLine("  已清理本次下载的缓存 " + cleanedFiles + " 个文件，释放 " +
                        ResourcePackDownloader.FormatBytes(freedBytes) + "。");
                if (failedClean > 0)
                    Console.WriteLine("  另有 " + failedClean + " 个缓存文件未能删除（可能被占用），可关闭官方启动器后手动删除。");
            }
            else if (!dryRun && (cleanedFiles > 0 || freedBytes > 0))
            {
                Console.WriteLine("  已成功应用的包缓存已清理 " + cleanedFiles + " 个文件，释放 " +
                    ResourcePackDownloader.FormatBytes(freedBytes) + "；未完成包的缓存已保留，重试时只需应用剩余分包。");
            }
            if (!dryRun)
                Console.WriteLine(exit == 0
                    ? "应用结束，版本已登记。若出现版本错配可重新执行 resources verify 或 resources update 修复。"
                    : "应用未全部完成：已应用的包缓存已清理，未完成包的缓存已保留。");
            return exit;
        }


        /// <summary>
        /// One-click update: re-read the official index (versions are never hardcoded), cache
        /// every required pack under the game's own launcherDownload, then apply group patches
        /// once the target version is live. Safe to re-run; never writes game files early.
        /// </summary>
        private static int RunUpdate(Manager manager, OfficialIndex index, Region region, string clientDir,
            string tier, string packsArg, string fromVersion, bool allowUnopened, bool dryRun, bool forceMd5)
        {
            tier = ResourcePackPlanner.NormalizeTier(String.IsNullOrEmpty(tier) ? "uhd" : tier);
            List<string> packs;
            if (!String.IsNullOrEmpty(packsArg))
                packs = packsArg.Split(',').Select(x => x.Trim().ToLowerInvariant())
                    .Where(x => x.Length > 0).Distinct().ToList();
            else packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
            if (packs.Count == 0) { Console.Error.WriteLine("没有需要更新的分包。"); return 64; }
            Console.WriteLine("[" + Regions.DisplayName(region) + "] 一键更新（版本自动适配）；分包 " + String.Join(", ", packs.ToArray()));
            if (!index.HasPredownload)
            {
                Console.WriteLine("官方当前没有开放预下载，正式版本已是最新。");
                return 0;
            }
            int exit = 0;
            foreach (string pack in packs)
            {
                ResourcePlan plan;
                try { plan = ResourcePackPlanner.BuildPredownloadPack(index, region, pack, clientDir, null, fromVersion, null, forceMd5, null); }
                catch (Exception ex) { Console.Error.WriteLine("  " + pack + " 计划失败：" + ex.Message); return 3; }
                string planPath = System.IO.Path.Combine(plan.RootDir, "wuwa-switch-plan.json");
                ResourcePackDownloader.WritePlanFile(plan, planPath);
                Console.WriteLine("  [" + pack + "] " + plan.FromVersion + " → " + plan.Version +
                    "，清单 " + plan.FileCount + " 项，待下载 " + plan.Items.Count + " 项 / " +
                    ResourcePackDownloader.FormatBytes(plan.TotalBytes) + "  →  " + plan.RootDir);
                if (plan.Items.Count == 0) { Console.WriteLine("  预下载目录已完整 [" + pack + "]"); continue; }
                ResourceDownloadResult result = ResourcePackDownloader.Execute(plan, dryRun, System.Console.WriteLine);
                Console.WriteLine("  预下载完成 [" + pack + "]：成功 " + result.Downloaded + "，跳过 " + result.Skipped +
                    "，失败 " + result.Failed);
                foreach (string error in result.Errors) Console.WriteLine("    失败: " + error);
                if (result.Failed > 0) exit = 3;
            }
            if (exit != 0)
            {
                Console.Error.WriteLine("预下载存在失败项，未改写游戏文件；可再次执行 resources update 续做。");
                return exit;
            }
            PackInfo pre = null;
            index.PredownloadPacks.TryGetValue(tier, out pre);
            PackInfo live = index.Pack(tier);
            bool ready = pre != null && live != null &&
                String.Equals(live.Version, pre.Version, StringComparison.OrdinalIgnoreCase);
            if (!ready)
            {
                Console.WriteLine("资源已备齐到游戏本体 launcherDownload。官方正式版本仍是 " +
                    (live == null ? "未知" : live.Version) + "，" + (pre == null ? "未开放" : pre.Version) +
                    " 尚未开放，本次不改写游戏文件；维护结束后再执行一次 resources update 即自动应用并完成版本登记。");
                return 0;
            }
            return RunApply(manager, index, region, clientDir, tier, null, fromVersion,
                String.Join(",", packs.ToArray()), allowUnopened, dryRun, forceMd5);
        }

        private static void PrintApplyPlan(ApplyPackPlan plan, bool forceMd5)
        {
            Console.WriteLine("  [" + plan.Name + "] " + plan.FromVersion + " → " + plan.Version +
                "；官方正式版本" + (plan.OfficialOpen ? "已开放" : "未开放") +
                "；清单 " + plan.Manifest.Resources.Count + " 项 / " + ResourcePackDownloader.FormatBytes(plan.Manifest.TotalBytes));
            Console.WriteLine("    完整文件 " + plan.FullFiles.Count + "，差分组 " + plan.Groups.Count +
                "，待删旧文件 " + plan.Manifest.DeleteFiles.Count + "，缓存 " + plan.CacheDir);
            Console.WriteLine("    缓存校验" + (forceMd5 ? "（含 MD5）" : "") + "：" +
                (plan.Missing.Count == 0 ? "全部就绪" : plan.Missing.Count + " 项未就绪"));
            foreach (string missing in plan.Missing.Take(6)) Console.WriteLine("      " + missing);
            if (!String.IsNullOrEmpty(plan.Warning)) Console.WriteLine("    注意: " + plan.Warning);
        }

        private static void PrintPlan(ResourcePlan plan)
        {
            Console.WriteLine("[" + Regions.DisplayName(plan.Region) + " / " + plan.Tier.ToUpperInvariant() + "] " +
                (plan.IsPredownload ? "预下载 " + plan.FromVersion + " → " + plan.Version : "资源包 " + plan.Version));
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
                Console.Error.WriteLine("未找到本机账号会话或缓存（由官方启动器写入），account 功能需要已登录过的会话。");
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
