using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace WuWaSwitch
{
    public enum Region
    {
        China,
        Global
    }

    public static class Regions
    {
        public static readonly Region[] All = new Region[] { Region.China, Region.Global };

        public static string Key(Region region)
        {
            return region == Region.China ? "cn" : "global";
        }

        public static Region Parse(string key)
        {
            if (string.Equals(key, "cn", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "china", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "国服", StringComparison.OrdinalIgnoreCase))
                return Region.China;
            if (string.Equals(key, "global", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "intl", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "国际服", StringComparison.OrdinalIgnoreCase))
                return Region.Global;
            throw new ArgumentException("未知的服务器：" + key);
        }

        public static string DisplayName(Region region)
        {
            return region == Region.China ? "国服" : "国际服";
        }

        public static string EnglishName(Region region)
        {
            return region == Region.China ? "CN" : "GLOBAL";
        }
    }

    public sealed class ManagerOptions
    {
        public string AppRoot;
        public string LauncherChinaDir;
        public string LauncherGlobalDir;
        // Optional: where an unmigrated game currently lives when it is not beside its
        // launcher. The launcher's own sibling path remains the alias that gets created.
        public string ChinaLegacySourceOverride;
        public string GlobalLegacySourceOverride;
        public string ChinaSnapshotDirOverride;
        public string GlobalSnapshotDirOverride;

        public static ManagerOptions Defaults()
        {
            ManagerOptions value = CreateUnconfiguredDefaults();
            try
            {
                AppSettings settings = AppSettingsStore.TryLoad(value);
                if (settings != null)
                {
                    value.ChinaSnapshotDirOverride = settings.ChinaClientDir;
                    value.GlobalSnapshotDirOverride = settings.GlobalClientDir;
                    value.LauncherChinaDir = settings.ChinaLauncherDir;
                    value.LauncherGlobalDir = settings.GlobalLauncherDir;
                }
            }
            catch { }
            return value;
        }

        public static ManagerOptions CreateUnconfiguredDefaults()
        {
            ManagerOptions value = new ManagerOptions();
            value.AppRoot = @"E:\WuWa Switch";
            value.LauncherChinaDir = @"E:\KuroGames Launcher";
            value.LauncherGlobalDir = @"E:\KuroGames Launcher oversea\KuroGames Launcher";
            value.ChinaLegacySourceOverride = @"E:\Wuthering Waves\Wuthering Waves Game";
            return value;
        }

        public string LauncherDir(Region region)
        {
            return region == Region.China ? LauncherChinaDir : LauncherGlobalDir;
        }

        public string LauncherExe(Region region)
        {
            return Path.Combine(LauncherDir(region), "launcher.exe");
        }

        public string LegacyGameDir(Region region)
        {
            return Path.Combine(LauncherDir(region), "Wuthering Waves Game");
        }

        public string LegacySourceDir(Region region)
        {
            string custom = region == Region.China ? ChinaLegacySourceOverride : GlobalLegacySourceOverride;
            return String.IsNullOrEmpty(custom) ? LegacyGameDir(region) : custom;
        }

        public string SnapshotDir(Region region)
        {
            string custom = region == Region.China ? ChinaSnapshotDirOverride : GlobalSnapshotDirOverride;
            if (!String.IsNullOrEmpty(custom)) return custom;
            return Path.Combine(AppRoot, "library", Regions.Key(region), "game");
        }

        public string ActiveLink
        {
            get { return Path.Combine(AppRoot, "active", "game"); }
        }

        public string StateFile
        {
            get { return Path.Combine(AppRoot, "state.json"); }
        }

        public string LogFile
        {
            get { return Path.Combine(AppRoot, "logs", "manager.log"); }
        }
    }

    public sealed class RegionSnapshotInfo
    {
        public Region Region;
        public string Key;
        public string Name;
        public string SnapshotPath;
        public string LegacyPath;
        public string LauncherDir;
        public string LauncherExe;
        public string LauncherGameLink;
        public bool SnapshotExists;
        public bool LegacyGameExists;
        public bool LegacyIsRealDirectory;
        public bool LauncherInstalled;
        public bool LauncherLinkExists;
        public bool LauncherLinkIsJunction;
        public bool LauncherLinkResolvesToSnapshot;
        // True when the launcher path itself is the configured client (a real directory
        // in a restored/direct layout), or a junction to that same configured client.
        public bool LauncherLinkIsOwnSnapshot;
        public bool LauncherLinkUsable { get { return LauncherLinkResolvesToSnapshot || LauncherLinkIsOwnSnapshot; } }
        public string MetadataPath;
        public string GameVersion;
        public string ResourceTier;
        public List<string> InstalledTiers = new List<string>();
        public string AppId;
        public string LauncherVersion;
        public long GameBytes;
        public int GameFiles;
        public string Error;
    }

    public sealed class ManagerStatus
    {
        public bool IsReady;
        public bool CanMigrate;
        public string ActiveKey;
        public string Heading;
        public string Detail;
        public ManagerOptions Options;
        public List<RegionSnapshotInfo> Regions = new List<RegionSnapshotInfo>();
        public List<string> GameProcesses = new List<string>();
        public List<string> LauncherProcesses = new List<string>();
        public List<string> UpdaterProcesses = new List<string>();
        public bool GameRunning { get { return GameProcesses.Count > 0; } }
        public bool LauncherRunning { get { return LauncherProcesses.Count > 0; } }
        public bool UpdaterRunning { get { return UpdaterProcesses.Count > 0; } }
        public bool AnyProcessRunning { get { return GameRunning || LauncherRunning || UpdaterRunning; } }

        public RegionSnapshotInfo For(Region region)
        {
            return Regions.First(x => x.Region == region);
        }
    }

    public sealed class SwitchException : Exception
    {
        public SwitchException(string message) : base(message) { }
        public SwitchException(string message, Exception inner) : base(message, inner) { }
    }

    public sealed class KillGameResult
    {
        public int Stopped;
        public bool AccessDenied;
        public List<string> RemainingMain = new List<string>();
        public List<string> RemainingHelpers = new List<string>();
        public List<string> Errors = new List<string>();
        public bool GameClosed { get { return RemainingMain.Count == 0; } }
    }

    public sealed class Manager
    {
        private readonly ManagerOptions _options;
        private readonly Func<IEnumerable<string>> _processNames;
        private static readonly HashSet<string> GameNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Wuthering Waves", "Client-Win64-Shipping"
        };
        private static readonly HashSet<string> GameSessionHelperNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "KRSDKExternal", "KRWebClient", "KRWebRender"
        };
        private static readonly HashSet<string> LauncherNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "launcher_main", "KRInstallExternal", "launcher"
        };
        private static readonly HashSet<string> UpdaterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "launcher_updater", "KRLauncherUpdater", "uninst"
        };
        private const string MutexName = @"Local\WuWaSwitch.Manager.v1";

        public Manager(ManagerOptions options) : this(options, null) { }

        public Manager(ManagerOptions options, Func<IEnumerable<string>> processNames)
        {
            if (options == null) throw new ArgumentNullException("options");
            _options = options;
            _processNames = processNames;
        }

        public ManagerOptions Options { get { return _options; } }

        private List<string> GetProcessNames()
        {
            try
            {
                IEnumerable<string> names = _processNames != null
                    ? _processNames()
                    : Process.GetProcesses().Select(p => p.ProcessName);
                return names.Where(n => !String.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        public ManagerStatus Inspect(bool includeSizes)
        {
            ManagerStatus status = new ManagerStatus();
            status.Options = _options;
            List<string> names = GetProcessNames();
            status.GameProcesses = names.Where(GameNames.Contains).OrderBy(n => n).ToList();
            status.LauncherProcesses = names.Where(LauncherNames.Contains).OrderBy(n => n).ToList();
            status.UpdaterProcesses = names.Where(UpdaterNames.Contains).OrderBy(n => n).ToList();

            string activeFinal = null;
            bool activeIsLink = false;
            try
            {
                if (Directory.Exists(_options.ActiveLink))
                {
                    activeIsLink = Native.IsReparsePoint(_options.ActiveLink);
                    activeFinal = Native.ResolveFinalPath(_options.ActiveLink);
                }
            }
            catch { }

            bool allSnapshots = true;
            bool allLauncherLinks = true;
            bool legacyAllAvailable = true;
            foreach (Region region in Regions.All)
            {
                RegionSnapshotInfo info = new RegionSnapshotInfo();
                info.Region = region;
                info.Key = Regions.Key(region);
                info.Name = Regions.DisplayName(region);
                info.SnapshotPath = _options.SnapshotDir(region);
                info.LegacyPath = _options.LegacySourceDir(region);
                info.LauncherDir = _options.LauncherDir(region);
                info.LauncherExe = _options.LauncherExe(region);
                info.LauncherGameLink = _options.LegacyGameDir(region);
                info.SnapshotExists = Directory.Exists(info.SnapshotPath);
                info.LegacyGameExists = Directory.Exists(info.LegacyPath);
                if (info.LegacyGameExists)
                {
                    try { info.LegacyIsRealDirectory = !Native.IsReparsePoint(info.LegacyPath); } catch { }
                }
                info.LauncherInstalled = File.Exists(info.LauncherExe);
                info.LauncherLinkExists = Directory.Exists(info.LauncherGameLink);
                try
                {
                    if (info.LauncherLinkExists)
                    {
                        info.LauncherLinkIsJunction = Native.IsReparsePoint(info.LauncherGameLink);
                        string final = Native.ResolveFinalPath(info.LauncherGameLink);
                        // Both official launchers deliberately resolve to the single active
                        // snapshot, so compare with the active entry's final target.
                        info.LauncherLinkResolvesToSnapshot = info.SnapshotExists && activeFinal != null && Native.SamePath(final, activeFinal);
                        // A restored/direct layout keeps the real game folder beside its
                        // launcher. That folder is the configured client, not a foreign
                        // directory to be replaced by a junction.
                        if (info.SnapshotExists)
                        {
                            try { info.LauncherLinkIsOwnSnapshot = Native.SamePath(final, Native.ResolveFinalPath(info.SnapshotPath)); }
                            catch { }
                        }
                    }
                }
                catch { }

                if (info.SnapshotExists) info.MetadataPath = info.SnapshotPath;
                else if (info.LegacyIsRealDirectory) info.MetadataPath = info.LegacyPath;
                if (info.MetadataPath != null)
                {
                    ReadGameMetadata(info, includeSizes);
                }
                if (String.IsNullOrEmpty(info.LauncherVersion) && info.LauncherInstalled)
                {
                    try { info.LauncherVersion = FileVersionInfo.GetVersionInfo(info.LauncherExe).FileVersion; } catch { }
                }
                ReadLauncherVersion(info);
                if (!info.SnapshotExists) allSnapshots = false;
                if (!info.LauncherLinkUsable) allLauncherLinks = false;
                bool available = info.SnapshotExists || (info.LegacyGameExists && info.LegacyIsRealDirectory);
                if (!available) legacyAllAvailable = false;
                status.Regions.Add(info);
            }

            status.ActiveKey = null;
            if (activeIsLink && activeFinal != null)
            {
                foreach (RegionSnapshotInfo info in status.Regions)
                {
                    if (info.SnapshotExists && Native.SamePath(activeFinal, info.SnapshotPath))
                    {
                        status.ActiveKey = info.Key;
                        break;
                    }
                }
            }

            status.IsReady = allSnapshots && allLauncherLinks && status.ActiveKey != null;
            bool noSnapshotsYet = status.Regions.All(x => !x.SnapshotExists);
            status.CanMigrate = !status.IsReady && legacyAllAvailable && (noSnapshotsYet || status.Regions.Any(x => x.SnapshotExists));
            if (status.IsReady)
            {
                Region activeRegion = Regions.Parse(status.ActiveKey);
                status.Heading = "环境已就绪";
                status.Detail = "唯一的活动入口当前指向" + Regions.DisplayName(activeRegion) + "。";
            }
            else if (legacyAllAvailable && noSnapshotsYet)
            {
                status.Heading = "等待首次整理";
                status.Detail = "两套独立目录均已找到。关闭游戏和官方启动器后即可整理为统一的受管布局。";
            }
            else if (!legacyAllAvailable)
            {
                status.Heading = "游戏目录不完整";
                status.Detail = "未能在受管数据区或原始启动器目录中找到两套完整游戏，请检查目录是否被移动。";
            }
            else
            {
                status.Heading = "目录链接需要修复";
                status.Detail = "受管数据存在，但活动入口或启动器链接不完整。可运行修复重新建立链接。";
            }
            return status;
        }

        private static void ReadLauncherVersion(RegionSnapshotInfo info)
        {
            // launcher.exe beside the game is normally the bootstrapper. Its version is
            // enough for display; never modify or replace it.
            if (String.IsNullOrEmpty(info.LauncherVersion))
            {
                string rootExe = Path.Combine(info.LauncherDir, "launcher.exe");
                try
                {
                    if (File.Exists(rootExe))
                        info.LauncherVersion = FileVersionInfo.GetVersionInfo(rootExe).FileVersion;
                }
                catch { }
            }
        }

        private static void ReadGameMetadata(RegionSnapshotInfo info, bool includeSizes)
        {
            try
            {
                ResourceScanInfo scan = ResourceTierScanner.Scan(info.MetadataPath);
                info.AppId = scan.AppId;
                info.GameVersion = scan.Version;
                info.ResourceTier = scan.PreferredTier;
                info.InstalledTiers = scan.InstalledTiers;
                if (!String.IsNullOrEmpty(scan.Error)) info.Error = scan.Error;
                if (String.IsNullOrEmpty(info.ResourceTier) && File.Exists(Path.Combine(info.MetadataPath, "launcherDownloadConfig.json")))
                {
                    // Preserve a useful label even for a partially installed or damaged client.
                    string text = File.ReadAllText(Path.Combine(info.MetadataPath, "launcherDownloadConfig.json"), Encoding.UTF8);
                    Match bundle = Regex.Match(text, "\"bundles\"\\s*:\\s*\\{\\s*\"([^\"]+)\"");
                    if (bundle.Success) info.ResourceTier = bundle.Groups[1].Value;
                }
                if (includeSizes)
                {
                    long bytes = 0;
                    int count = 0;
                    foreach (string file in Directory.EnumerateFiles(info.MetadataPath, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            bytes += new FileInfo(file).Length;
                            count++;
                        }
                        catch { }
                    }
                    info.GameBytes = bytes;
                    info.GameFiles = count;
                }
            }
            catch (Exception ex)
            {
                info.Error = ex.Message;
            }
        }

        private void CheckNotRunning(ManagerStatus status)
        {
            if (status.GameRunning)
                throw new SwitchException("检测到游戏正在运行。请先保存并退出游戏，再切换或整理目录。");
            if (status.UpdaterRunning)
                throw new SwitchException("检测到官方启动器或更新程序正在运行。请等待更新完成并退出后再继续。");
            if (status.LauncherRunning)
                throw new SwitchException("检测到官方启动器仍在运行。请先退出官方启动器，再切换或整理目录。");
        }

        private static bool IsHarmlessLauncherResidue(string path)
        {
            try
            {
                foreach (string entry in Directory.GetFiles(path))
                    return false;
                foreach (string entry in Directory.GetDirectories(path))
                {
                    if (!String.Equals(Path.GetFileName(entry), "launcherDownload", StringComparison.OrdinalIgnoreCase))
                        return false;
                    if (Native.IsReparsePoint(entry)) return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private string FindLatestAliasBackup(Region region)
        {
            try
            {
                string backupRoot = Path.Combine(_options.AppRoot, "backup");
                if (!Directory.Exists(backupRoot)) return null;
                return Directory.GetDirectories(backupRoot, "launcher-residue-" + Regions.Key(region) + "-*")
                    .OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            }
            catch { return null; }
        }

        public ManagerStatus SwitchTo(Region target)
        {
            using (ManagerLock managerLock = AcquireLock())
            {
                ManagerStatus status = Inspect(false);
                if (!status.IsReady)
                    throw new SwitchException("受管目录尚未就绪，不能切换。请先完成首次整理或修复目录链接。");
                CheckNotRunning(status);
                RegionSnapshotInfo targetInfo = status.For(target);
                if (!targetInfo.SnapshotExists)
                    throw new SwitchException("找不到" + targetInfo.Name + "的独立数据区：" + targetInfo.SnapshotPath);
                string oldKey = status.ActiveKey;
                try
                {
                    ReplaceJunction(_options.ActiveLink, targetInfo.SnapshotPath);
                    foreach (Region region in Regions.All)
                        EnsureLauncherAlias(region);
                    WriteState(targetInfo.Key);
                    string after = VerifyReady(target);
                    Log("SWITCH " + oldKey + " -> " + targetInfo.Key + "; verified=" + after);
                    return Inspect(false);
                }
                catch (Exception ex)
                {
                    Log("ERROR switch to " + targetInfo.Key + ": " + ex);
                    throw new SwitchException("切换未完成：" + ex.Message, ex);
                }
            }
        }

        private string VerifyReady(Region expected)
        {
            ManagerStatus status = Inspect(false);
            if (!status.IsReady)
            {
                string diagnostics = "active=" + (status.ActiveKey ?? "null");
                foreach (RegionSnapshotInfo item in status.Regions)
                {
                    diagnostics += "; " + item.Key + ": snapshot=" + item.SnapshotExists + ", link=" + item.LauncherLinkExists +
                        ", junction=" + item.LauncherLinkIsJunction + ", resolves=" + item.LauncherLinkResolvesToSnapshot +
                        ", ownSnapshot=" + item.LauncherLinkIsOwnSnapshot +
                        ", legacy=" + item.LegacyPath + ", snapshotPath=" + item.SnapshotPath;
                    try { diagnostics += ", final=" + (item.LauncherLinkExists ? Native.ResolveFinalPath(item.LauncherGameLink) : "n/a"); } catch { }
                }
                try { diagnostics += "; activeFinal=" + (Directory.Exists(_options.ActiveLink) ? Native.ResolveFinalPath(_options.ActiveLink) : "n/a"); } catch { }
                throw new SwitchException("链接校验失败：受管入口未同时指向同一个版本。" + diagnostics);
            }
            if (!String.Equals(status.ActiveKey, Regions.Key(expected), StringComparison.OrdinalIgnoreCase))
                throw new SwitchException("链接校验失败：活动入口没有指向预期版本。");
            foreach (RegionSnapshotInfo info in status.Regions)
            {
                if (!info.LauncherLinkUsable)
                    throw new SwitchException("链接校验失败：" + info.Name + "启动器入口未正确解析。");
            }
            return status.ActiveKey;
        }

        private void EnsureLauncherAlias(Region region)
        {
            string link = _options.LegacyGameDir(region);
            string launcherDir = _options.LauncherDir(region);
            if (!Directory.Exists(launcherDir))
                throw new SwitchException("启动器目录不存在：" + launcherDir);
            if (!Directory.Exists(_options.ActiveLink))
                throw new SwitchException("活动入口不存在：" + _options.ActiveLink);
            RegionSnapshotInfo info = Inspect(false).For(region);
            if (info.LauncherLinkExists)
            {
                if (info.LauncherLinkIsOwnSnapshot) return;
                if (!info.LauncherLinkIsJunction)
                    throw new SwitchException("拒绝覆盖非链接目录：" + link + "。它不是本工具创建的入口。");
                if (info.LauncherLinkResolvesToSnapshot && info.SnapshotExists)
                {
                    string final = Native.ResolveFinalPath(link);
                    string expected = Native.ResolveFinalPath(_options.ActiveLink);
                    if (Native.SamePath(final, expected)) return;
                }
            }
            ReplaceJunction(link, _options.ActiveLink);
        }

        public ManagerStatus Migrate(Region initialActive)
        {
            using (ManagerLock managerLock = AcquireLock())
            {
                ManagerStatus before = Inspect(false);
                if (before.IsReady) return before;
                CheckNotRunning(before);
                List<Region> movedRegions = new List<Region>();
                List<string> createdLinks = new List<string>();
                Dictionary<Region, string> aliasBackups = new Dictionary<Region, string>();
                bool stableCreated = false;
                bool stateWritten = false;
                string previousState = null;
                ActiveLinkBackup activeBackup = null;
                try
                {
                    Directory.CreateDirectory(_options.AppRoot);
                    Directory.CreateDirectory(Path.Combine(_options.AppRoot, "library"));
                    Directory.CreateDirectory(Path.GetDirectoryName(_options.ActiveLink));
                    Directory.CreateDirectory(Path.GetDirectoryName(_options.LogFile));
                    if (File.Exists(_options.StateFile)) previousState = File.ReadAllText(_options.StateFile, Encoding.UTF8);

                    string rootLegacy = Path.GetPathRoot(_options.AppRoot);
                    foreach (Region region in Regions.All)
                    {
                        RegionSnapshotInfo info = before.For(region);
                        if (!info.LauncherInstalled)
                            throw new SwitchException("未找到" + info.Name + "官方启动器：" + info.LauncherExe);
                        if (info.SnapshotExists)
                        {
                            if (info.LegacyIsRealDirectory)
                                throw new SwitchException(info.Name + "同时存在数据区和原始实体目录，无法判断哪一份有效，已停止且未改动任何文件。");
                            continue;
                        }
                        if (!info.LegacyIsRealDirectory)
                            throw new SwitchException("找不到" + info.Name + "的原始游戏目录（或它已经是链接，但没有对应的受管数据）：" + info.LegacyPath);
                        if (!File.Exists(Path.Combine(info.LegacyPath, "Wuthering Waves.exe")))
                            throw new SwitchException(info.Name + "原始目录缺少 Wuthering Waves.exe，已停止。");
                        if (!String.Equals(Path.GetPathRoot(info.LegacyPath), rootLegacy, StringComparison.OrdinalIgnoreCase))
                            throw new SwitchException("游戏目录与管理中心不在同一个磁盘卷，无法进行原子移动：" + info.LegacyPath);
                        if (!File.Exists(info.LauncherExe))
                            throw new SwitchException("未找到官方启动器：" + info.LauncherExe);
                        string existingAlias = _options.LegacyGameDir(region);
                        if (Directory.Exists(existingAlias) && !Native.IsReparsePoint(existingAlias) &&
                            !Native.SamePath(existingAlias, info.LegacyPath))
                        {
                            if (!IsHarmlessLauncherResidue(existingAlias))
                                throw new SwitchException("官方启动器的游戏位置有一个非空的独立目录，无法安全接管：" + existingAlias);
                        }
                    }

                    // A launcher can leave a tiny generated launcherDownload folder behind
                    // after its old copy was removed. Preserve it in the backup area rather
                    // than deleting it, because its sibling will become a junction.
                    foreach (Region region in Regions.All)
                    {
                        RegionSnapshotInfo info = before.For(region);
                        string existingAlias = _options.LegacyGameDir(region);
                        if (Directory.Exists(existingAlias) && !Native.IsReparsePoint(existingAlias) &&
                            !Native.SamePath(existingAlias, info.LegacyPath))
                        {
                            string backup = Path.Combine(_options.AppRoot, "backup",
                                "launcher-residue-" + info.Key + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                            Directory.CreateDirectory(Path.GetDirectoryName(backup));
                            Directory.Move(existingAlias, backup);
                            aliasBackups[region] = backup;
                            Log("MIGRATE preserved launcher residue " + existingAlias + " -> " + backup);
                        }
                    }

                    // Move only after every precondition passed.
                    foreach (Region region in Regions.All)
                    {
                        RegionSnapshotInfo info = before.For(region);
                        if (!info.SnapshotExists)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(info.SnapshotPath));
                            Directory.Move(info.LegacyPath, info.SnapshotPath);
                            movedRegions.Add(region);
                            Log("MIGRATE moved " + info.LegacyPath + " -> " + info.SnapshotPath);
                        }
                    }

                    string initialTarget = _options.SnapshotDir(initialActive);
                    if (!Directory.Exists(initialTarget))
                        throw new SwitchException("初始版本数据区不存在：" + initialTarget);
                    activeBackup = PrepareActiveLink();
                    if (Directory.Exists(_options.ActiveLink))
                        ReplaceJunction(_options.ActiveLink, initialTarget);
                    else
                    {
                        CreateJunction(_options.ActiveLink, initialTarget);
                        stableCreated = true;
                        Log("MIGRATE active -> " + initialTarget);
                    }

                    foreach (Region region in Regions.All)
                    {
                        string launcherLink = _options.LegacyGameDir(region);
                        if (Directory.Exists(launcherLink))
                        {
                            if (!Native.IsReparsePoint(launcherLink))
                                throw new SwitchException("启动器目录中出现实体目录，无法安全创建入口：" + launcherLink);
                            ReplaceJunction(launcherLink, _options.ActiveLink);
                        }
                        else
                        {
                            CreateJunction(launcherLink, _options.ActiveLink);
                            createdLinks.Add(launcherLink);
                        }
                        Log("MIGRATE launcher alias " + launcherLink + " -> " + _options.ActiveLink);
                    }
                    VerifyReady(initialActive);
                    WriteState(Regions.Key(initialActive));
                    stateWritten = true;
                    if (activeBackup != null && activeBackup.WasEmpty)
                    {
                        try { Directory.Delete(activeBackup.Path, false); } catch { }
                    }
                    Log("MIGRATE complete; initial=" + Regions.Key(initialActive));
                    return Inspect(false);
                }
                catch (Exception ex)
                {
                    Log("ERROR migrate: " + ex);
                    try
                    {
                        foreach (string link in createdLinks)
                        {
                            if (Directory.Exists(link) && Native.IsReparsePoint(link)) Directory.Delete(link, false);
                        }
                        if (stableCreated && Directory.Exists(_options.ActiveLink) && Native.IsReparsePoint(_options.ActiveLink))
                            Directory.Delete(_options.ActiveLink, false);
                        if (previousState != null) File.WriteAllText(_options.StateFile, previousState, new UTF8Encoding(false));
                        else if (!stateWritten && File.Exists(_options.StateFile)) File.Delete(_options.StateFile);
                        for (int i = movedRegions.Count - 1; i >= 0; i--)
                        {
                            Region region = movedRegions[i];
                            string oldPath = _options.LegacySourceDir(region);
                            string newPath = _options.SnapshotDir(region);
                            if (Directory.Exists(newPath) && !Directory.Exists(oldPath))
                                Directory.Move(newPath, oldPath);
                        }
                        foreach (KeyValuePair<Region, string> pair in aliasBackups)
                        {
                            string alias = _options.LegacyGameDir(pair.Key);
                            if (Directory.Exists(pair.Value) && !Directory.Exists(alias))
                                Directory.Move(pair.Value, alias);
                        }
                        if (activeBackup != null && Directory.Exists(activeBackup.Path) && !Directory.Exists(_options.ActiveLink))
                            Directory.Move(activeBackup.Path, _options.ActiveLink);
                        Log("MIGRATE rolled back");
                    }
                    catch (Exception rollbackError)
                    {
                        Log("FATAL rollback error: " + rollbackError);
                        throw new SwitchException("整理失败，且自动回滚遇到问题：" + rollbackError.Message + "；原始错误：" + ex.Message, ex);
                    }
                    throw new SwitchException("整理失败，已回滚：" + ex.Message, ex);
                }
            }
        }

        public ManagerStatus Repair()
        {
            return RepairTo(null);
        }

        public ManagerStatus RepairTo(Region? preferredRegion)
        {
            using (ManagerLock managerLock = AcquireLock())
            {
                ManagerStatus status = Inspect(false);
                if (status.IsReady) return status;
                if (!status.Regions.All(x => x.SnapshotExists))
                    throw new SwitchException("尚有两个版本的数据区，不能仅靠修复链接恢复。可先还原再重新整理。");
                CheckNotRunning(status);
                Region? preferred = preferredRegion.HasValue ? preferredRegion : TryReadStateActive();
                Region target = status.ActiveKey != null
                    ? Regions.Parse(status.ActiveKey)
                    : (preferred.HasValue ? preferred.Value :
                        (Directory.Exists(_options.SnapshotDir(Region.Global)) ? Region.Global : Region.China));
                if (!Directory.Exists(_options.SnapshotDir(target)))
                    target = target == Region.Global ? Region.China : Region.Global;
                ActiveLinkBackup activeBackup = null;
                bool createdActive = false;
                try
                {
                    string activeTarget = _options.SnapshotDir(target);
                    activeBackup = PrepareActiveLink();
                    if (Directory.Exists(_options.ActiveLink))
                        ReplaceJunction(_options.ActiveLink, activeTarget);
                    else
                    {
                        CreateJunction(_options.ActiveLink, activeTarget);
                        createdActive = true;
                    }
                    foreach (Region region in Regions.All) EnsureLauncherAlias(region);
                    VerifyReady(target);
                    WriteState(Regions.Key(target));
                    if (activeBackup != null && activeBackup.WasEmpty)
                    {
                        try { Directory.Delete(activeBackup.Path, false); } catch { }
                    }
                    Log("REPAIR complete; active=" + Regions.Key(target));
                    return Inspect(false);
                }
                catch (Exception ex)
                {
                    Log("ERROR repair: " + ex);
                    try
                    {
                        if (createdActive && Directory.Exists(_options.ActiveLink) && Native.IsReparsePoint(_options.ActiveLink))
                            Directory.Delete(_options.ActiveLink, false);
                        if (activeBackup != null && Directory.Exists(activeBackup.Path) && !Directory.Exists(_options.ActiveLink))
                            Directory.Move(activeBackup.Path, _options.ActiveLink);
                    }
                    catch (Exception rollbackError) { Log("FATAL repair rollback error: " + rollbackError); }
                    throw new SwitchException("修复未完成：" + ex.Message, ex);
                }
            }
        }

        public ManagerStatus RestoreLegacy()
        {
            using (ManagerLock managerLock = AcquireLock())
            {
                ManagerStatus status = Inspect(false);
                CheckNotRunning(status);
                if (!status.Regions.All(x => x.SnapshotExists))
                    throw new SwitchException("受管数据区不完整，不能自动还原。请查阅使用说明。");
                foreach (Region region in Regions.All)
                {
                    string source = _options.LegacySourceDir(region);
                    if (Directory.Exists(source) && !Native.IsReparsePoint(source))
                        throw new SwitchException("原始位置已有实体目录，拒绝覆盖：" + source);
                }
                List<Region> movedBack = new List<Region>();
                try
                {
                    // Remove only the junction directory entries; the snapshots stay intact.
                    foreach (Region region in Regions.All)
                    {
                        string legacy = _options.LegacyGameDir(region);
                        if (Directory.Exists(legacy) && Native.IsReparsePoint(legacy)) Directory.Delete(legacy, false);
                    }
                    if (Directory.Exists(_options.ActiveLink) && Native.IsReparsePoint(_options.ActiveLink))
                        Directory.Delete(_options.ActiveLink, false);
                    if (Directory.Exists(_options.ActiveLink) && !Native.IsReparsePoint(_options.ActiveLink))
                        throw new SwitchException("活动入口被实体目录占用，停止还原。");
                    foreach (Region region in Regions.All)
                    {
                        string legacy = _options.LegacySourceDir(region);
                        string snapshot = _options.SnapshotDir(region);
                        Directory.Move(snapshot, legacy);
                        movedBack.Add(region);
                        Log("RESTORE moved " + snapshot + " -> " + legacy);
                    }
                    if (File.Exists(_options.StateFile)) File.Delete(_options.StateFile);
                    // Put any preserved launcher stub back where it was before migration.
                    foreach (Region region in Regions.All)
                    {
                        string backup = FindLatestAliasBackup(region);
                        string alias = _options.LegacyGameDir(region);
                        if (backup != null && !Directory.Exists(alias) && !File.Exists(alias))
                            Directory.Move(backup, alias);
                    }
                    Log("RESTORE complete");
                    return Inspect(false);
                }
                catch (Exception ex)
                {
                    Log("ERROR restore: " + ex);
                    try
                    {
                        for (int i = movedBack.Count - 1; i >= 0; i--)
                        {
                            Region region = movedBack[i];
                            string legacy = _options.LegacySourceDir(region);
                            string snapshot = _options.SnapshotDir(region);
                            if (Directory.Exists(legacy) && !Directory.Exists(snapshot)) Directory.Move(legacy, snapshot);
                        }
                        if (Directory.Exists(_options.ActiveLink) == false)
                        {
                            Region preferred = status.ActiveKey != null ? Regions.Parse(status.ActiveKey) : Region.Global;
                            CreateJunction(_options.ActiveLink, _options.SnapshotDir(preferred));
                        }
                        foreach (Region region in Regions.All)
                        {
                            string legacy = _options.LegacyGameDir(region);
                            if (!Directory.Exists(legacy)) CreateJunction(legacy, _options.ActiveLink);
                        }
                        if (status.ActiveKey != null) WriteState(status.ActiveKey);
                    }
                    catch (Exception rollbackError) { Log("FATAL restore rollback error: " + rollbackError); }
                    throw new SwitchException("还原失败：" + ex.Message, ex);
                }
            }
        }

        public void WriteState(string activeKey)
        {
            Directory.CreateDirectory(_options.AppRoot);
            string json = "{\r\n  \"schema\": 1,\r\n  \"active\": \"" + activeKey +
                "\",\r\n  \"updatedAt\": \"" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz") +
                "\",\r\n  \"note\": \"Managed by WuWa Switch. This file is informational; links are verified from disk.\"\r\n}\r\n";
            string temp = _options.StateFile + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            if (File.Exists(_options.StateFile)) File.Delete(_options.StateFile);
            File.Move(temp, _options.StateFile);
        }

        public void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_options.LogFile));
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + "\r\n";
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    try
                    {
                        File.AppendAllText(_options.LogFile, line, new UTF8Encoding(false));
                        return;
                    }
                    catch (IOException)
                    {
                        Thread.Sleep(30);
                    }
                }
            }
            catch { }
        }

        private static ManagerLock AcquireLock()
        {
            return new ManagerLock();
        }

        private sealed class ActiveLinkBackup
        {
            public string Path;
            public bool WasEmpty;
        }

        /// <summary>
        /// Clears a real directory occupying the managed active entry so a junction can be
        /// created. Empty leftovers are moved aside and discarded on success; any real
        /// content is preserved under backup instead of being overwritten or deleted.
        /// </summary>
        private ActiveLinkBackup PrepareActiveLink()
        {
            string link = _options.ActiveLink;
            if (!Directory.Exists(link) || Native.IsReparsePoint(link)) return null;
            bool empty = IsEmptyDirectory(link);
            if (!empty)
            {
                string final = null;
                try { final = Native.ResolveFinalPath(link); } catch { }
                foreach (Region region in Regions.All)
                {
                    string snapshot = _options.SnapshotDir(region);
                    if (!Directory.Exists(snapshot) || final == null) continue;
                    string snapshotFinal = null;
                    try { snapshotFinal = Native.ResolveFinalPath(snapshot); } catch { }
                    if (snapshotFinal != null && Native.SamePath(final, snapshotFinal))
                        throw new SwitchException("活动入口位置被配置为" + Regions.DisplayName(region) +
                            "客户端数据目录，不能重建为联接；请先在设置中更换其中一个客户端路径。");
                }
            }
            string backup = Path.Combine(_options.AppRoot, "backup",
                "active-game-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" +
                Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(Path.GetDirectoryName(backup));
            Directory.Move(link, backup);
            Log("REPAIR preserved occupied active directory " + link + " -> " + backup);
            return new ActiveLinkBackup { Path = backup, WasEmpty = empty };
        }

        private static bool IsEmptyDirectory(string path)
        {
            try { return !Directory.EnumerateFileSystemEntries(path).Any(); }
            catch { return false; }
        }

        private Region? TryReadStateActive()
        {
            try
            {
                if (!File.Exists(_options.StateFile)) return null;
                Match match = Regex.Match(File.ReadAllText(_options.StateFile, Encoding.UTF8),
                    "\"active\"\\s*:\\s*\"([^\"]+)\"");
                if (!match.Success) return null;
                return Regions.Parse(match.Groups[1].Value);
            }
            catch { return null; }
        }

        private static void ReplaceJunction(string link, string target)
        {
            string parent = Path.GetDirectoryName(link);
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            if (!Directory.Exists(target)) throw new SwitchException("链接目标不存在：" + target);
            if (Directory.Exists(link) && !Native.IsReparsePoint(link))
                throw new SwitchException("拒绝覆盖实体目录：" + link);
            string id = Guid.NewGuid().ToString("N");
            string incoming = Path.Combine(parent, "." + Path.GetFileName(link) + ".next-" + id);
            string outgoing = Path.Combine(parent, "." + Path.GetFileName(link) + ".previous-" + id);
            if (File.Exists(incoming) || Directory.Exists(incoming) || File.Exists(outgoing) || Directory.Exists(outgoing))
                throw new SwitchException("链接暂存路径已被占用。");
            CreateJunction(incoming, target);
            bool movedOld = false;
            try
            {
                if (Directory.Exists(link))
                {
                    Directory.Move(link, outgoing);
                    movedOld = true;
                }
                try
                {
                    Directory.Move(incoming, link);
                }
                catch
                {
                    if (movedOld && !Directory.Exists(link) && Directory.Exists(outgoing)) Directory.Move(outgoing, link);
                    throw;
                }
                if (movedOld) Directory.Delete(outgoing, false);
            }
            finally
            {
                if (Directory.Exists(incoming) && Native.IsReparsePoint(incoming)) Directory.Delete(incoming, false);
            }
        }

        private static void CreateJunction(string link, string target)
        {
            if (Directory.Exists(link) || File.Exists(link)) throw new SwitchException("创建链接的位置已存在：" + link);
            string args = "/d /c mklink /J " + QuoteCmd(link) + " " + QuoteCmd(target);
            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(30000))
                {
                    try { p.Kill(); } catch { }
                    throw new SwitchException("创建目录入口超时：" + link);
                }
                if (p.ExitCode != 0 || !Directory.Exists(link))
                    throw new SwitchException("无法创建目录入口 " + link + "：" + (stderr + stdout).Trim());
            }
            if (!Native.IsReparsePoint(link)) throw new SwitchException("系统没有把入口创建为目录链接：" + link);
            string actual = Native.ResolveFinalPath(link);
            string expected = Native.ResolveFinalPath(target);
            if (!Native.SamePath(actual, expected))
                throw new SwitchException("新目录入口解析结果不正确：" + link + " -> " + actual);
        }

        private static string QuoteCmd(string value)
        {
            if (value.IndexOf('"') >= 0) throw new SwitchException("路径中不支持双引号：" + value);
            return "\"" + value + "\"";
        }

        public Process LaunchOfficial(Region region)
        {
            ManagerStatus status = Inspect(false);
            if (!status.IsReady) throw new SwitchException("环境尚未就绪，不能启动官方启动器。");
            if (!String.Equals(status.ActiveKey, Regions.Key(region), StringComparison.OrdinalIgnoreCase))
                throw new SwitchException("当前活动版本不是" + Regions.DisplayName(region) + "，已拒绝启动以避免启动到错误服务器。");
            string exe = _options.LauncherExe(region);
            if (!File.Exists(exe)) throw new SwitchException("找不到官方启动器：" + exe);
            ProcessStartInfo psi = new ProcessStartInfo(exe);
            psi.WorkingDirectory = _options.LauncherDir(region);
            psi.UseShellExecute = true;
            Log("LAUNCH " + Regions.Key(region) + " -> " + exe);
            return Process.Start(psi);
        }

        public Process LaunchGameDirect(Region region)
        {
            return LaunchGameDirect(region, null);
        }

        public Process LaunchGameDirect(Region region, string requestedTier)
        {
            ManagerStatus status = Inspect(false);
            if (!status.IsReady) throw new SwitchException("环境尚未就绪，不能直接启动游戏。");
            if (!String.Equals(status.ActiveKey, Regions.Key(region), StringComparison.OrdinalIgnoreCase))
                throw new SwitchException("当前活动版本不是" + Regions.DisplayName(region) + "，已拒绝启动以避免启动到错误服务器。");
            RegionSnapshotInfo info = status.For(region);
            string tier = ResourceTierScanner.ChooseLaunchTier(info, requestedTier);
            string dir = Path.Combine(_options.LegacyGameDir(region), "Client", "Binaries", "Win64");
            string exe = Path.Combine(dir, "Client-Win64-Shipping.exe");
            if (!File.Exists(exe)) throw new SwitchException("找不到游戏主程序：" + exe);
            string arguments = "-krqlv=" + tier;
            ProcessStartInfo psi = new ProcessStartInfo(exe, arguments);
            psi.WorkingDirectory = dir;
            psi.UseShellExecute = true;
            Log("LAUNCH-DIRECT " + Regions.Key(region) + " -> " + exe + " " + arguments);
            return Process.Start(psi);
        }

        private static List<Process> FindGameSessionProcesses()
        {
            List<Process> found = new List<Process>();
            foreach (Process process in Process.GetProcesses())
            {
                bool keep = false;
                try { keep = GameNames.Contains(process.ProcessName) || GameSessionHelperNames.Contains(process.ProcessName); }
                catch { }
                if (keep) found.Add(process);
                else process.Dispose();
            }
            return found;
        }

        private static bool AnyMainAlive(List<Process> processes)
        {
            foreach (Process process in processes)
            {
                if (GameNames.Contains(SafeProcessName(process)) && IsProcessAlive(process)) return true;
            }
            return false;
        }

        private static bool IsProcessAlive(Process process)
        {
            // Process.HasExited can itself throw "access denied" for an elevated or
            // anti-cheat protected game. A PID lookup is allowed without PROCESS_QUERY_INFORMATION.
            try
            {
                using (Process current = Process.GetProcessById(process.Id)) return !current.HasExited;
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch { return true; }
        }

        /// <summary>
        /// Ends only the game client process tree (game wrapper, Shipping executable
        /// and its per-session web/SDK helpers). Never targets official launcher,
        /// updater, anti-cheat service or unrelated user processes.
        /// </summary>
        public KillGameResult TerminateGameProcesses(int graceMilliseconds)
        {
            using (ManagerLock managerLock = AcquireLock())
            {
                KillGameResult result = new KillGameResult();
                List<Process> targets = FindGameSessionProcesses();
                bool hasMain = targets.Any(p => GameNames.Contains(SafeProcessName(p)));
                if (!hasMain)
                {
                    foreach (Process p in targets) p.Dispose();
                    throw new SwitchException("当前没有检测到正在运行的游戏客户端进程。");
                }
                Log("KILL-GAME requested; processes=" + String.Join(",", targets.Select(p => p.Id + ":" + SafeProcessName(p)).ToArray()));

                // Give the client a brief chance to close normally and flush what it can.
                foreach (Process p in targets)
                {
                    try
                    {
                        if (IsProcessAlive(p) && GameNames.Contains(SafeProcessName(p)) && p.MainWindowHandle != IntPtr.Zero)
                            p.CloseMainWindow();
                    }
                    catch { }
                }
                Stopwatch grace = Stopwatch.StartNew();
                while (graceMilliseconds > 0 && grace.ElapsedMilliseconds < graceMilliseconds && AnyMainAlive(targets))
                    Thread.Sleep(70);

                foreach (Process p in targets)
                {
                    try
                    {
                        if (!IsProcessAlive(p)) continue;
                        p.Kill();
                        result.Stopped++;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        result.AccessDenied = true;
                    }
                    catch (Win32Exception ex)
                    {
                        if (ex.NativeErrorCode == 5) result.AccessDenied = true;
                        else result.Errors.Add(SafeProcessName(p) + ": " + ex.Message);
                    }
                    catch (InvalidOperationException) { }
                    catch (Exception ex) { result.Errors.Add(SafeProcessName(p) + ": " + ex.Message); }
                }

                Stopwatch wait = Stopwatch.StartNew();
                bool anyAlive = true;
                while (wait.ElapsedMilliseconds < 5000)
                {
                    anyAlive = false;
                    foreach (Process p in targets)
                    {
                        if (IsProcessAlive(p)) { anyAlive = true; break; }
                    }
                    if (!anyAlive) break;
                    Thread.Sleep(80);
                }
                foreach (Process p in targets)
                {
                    try
                    {
                        if (!IsProcessAlive(p)) continue;
                        string name = SafeProcessName(p) + " (" + p.Id + ")";
                        if (GameNames.Contains(SafeProcessName(p)))
                        {
                            result.RemainingMain.Add(name);
                            result.AccessDenied = true;
                        }
                        else result.RemainingHelpers.Add(name);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
                Log("KILL-GAME result; gameClosed=" + result.GameClosed + "; stopped=" + result.Stopped +
                    "; accessDenied=" + result.AccessDenied + "; remainingMain=" + String.Join(",", result.RemainingMain.ToArray()) +
                    "; remainingHelpers=" + String.Join(",", result.RemainingHelpers.ToArray()));
                return result;
            }
        }

        /// <summary>
        /// Ends only the official launcher processes (launcher_main, launcher,
        /// KRInstallExternal). Never targets the game, updater, anti-cheat service
        /// or unrelated user processes. Used by the "启动/关闭启动器" toggle.
        /// </summary>
        public KillGameResult TerminateLauncherProcesses(int graceMilliseconds)
        {
            using (ManagerLock managerLock = AcquireLock())
            {
                KillGameResult result = new KillGameResult();
                List<Process> targets = new List<Process>();
                foreach (Process process in Process.GetProcesses())
                {
                    bool keep = false;
                    try { keep = LauncherNames.Contains(process.ProcessName); }
                    catch { }
                    if (keep) targets.Add(process);
                    else process.Dispose();
                }
                if (targets.Count == 0)
                    throw new SwitchException("当前没有检测到正在运行的官方启动器进程。");
                Log("KILL-LAUNCHER requested; processes=" + String.Join(",", targets.Select(p => p.Id + ":" + SafeProcessName(p)).ToArray()));

                foreach (Process p in targets)
                {
                    try
                    {
                        if (IsProcessAlive(p) && p.MainWindowHandle != IntPtr.Zero)
                            p.CloseMainWindow();
                    }
                    catch { }
                }
                Stopwatch grace = Stopwatch.StartNew();
                while (graceMilliseconds > 0 && grace.ElapsedMilliseconds < graceMilliseconds && AnyLauncherAlive(targets))
                    Thread.Sleep(70);

                foreach (Process p in targets)
                {
                    try
                    {
                        if (!IsProcessAlive(p)) continue;
                        p.Kill();
                        result.Stopped++;
                    }
                    catch (UnauthorizedAccessException) { result.AccessDenied = true; }
                    catch (Win32Exception ex)
                    {
                        if (ex.NativeErrorCode == 5) result.AccessDenied = true;
                        else result.Errors.Add(SafeProcessName(p) + ": " + ex.Message);
                    }
                    catch (InvalidOperationException) { }
                    catch (Exception ex) { result.Errors.Add(SafeProcessName(p) + ": " + ex.Message); }
                }

                Stopwatch wait = Stopwatch.StartNew();
                while (wait.ElapsedMilliseconds < 4000)
                {
                    if (!AnyLauncherAlive(targets)) break;
                    Thread.Sleep(80);
                }
                foreach (Process p in targets)
                {
                    try
                    {
                        if (!IsProcessAlive(p)) continue;
                        string name = SafeProcessName(p) + " (" + p.Id + ")";
                        result.RemainingMain.Add(name);
                        result.AccessDenied = true;
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
                foreach (Process p in targets)
                {
                    try { if (IsProcessAlive(p)) p.Dispose(); } catch { }
                }
                Log("KILL-LAUNCHER result; stopped=" + result.Stopped + "; accessDenied=" + result.AccessDenied +
                    "; remaining=" + String.Join(",", result.RemainingMain.ToArray()));
                return result;
            }
        }

        private static bool AnyLauncherAlive(List<Process> processes)
        {
            foreach (Process process in processes)
            {
                if (LauncherNames.Contains(SafeProcessName(process)) && IsProcessAlive(process)) return true;
            }
            return false;
        }

        private static string SafeProcessName(Process process)
        {
            try { return process.ProcessName; } catch { return "?"; }
        }
    }

    internal sealed class ManagerLock : IDisposable
    {
        private readonly Mutex _mutex;
        private bool _held;

        public ManagerLock()
        {
            _mutex = new Mutex(false, @"Local\WuWaSwitch.Manager.v1");
            try
            {
                _held = _mutex.WaitOne(4000);
            }
            catch (AbandonedMutexException)
            {
                _held = true;
            }
            if (!_held)
            {
                _mutex.Dispose();
                throw new SwitchException("另一个目录管理操作正在进行，请稍后重试。");
            }
        }

        public void Dispose()
        {
            if (_held)
            {
                try { _mutex.ReleaseMutex(); } catch { }
                _held = false;
            }
            _mutex.Dispose();
        }
    }

    public static class Native
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(IntPtr handle, StringBuilder buffer, uint bufferLength, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributesW(string fileName);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        public static bool IsReparsePoint(string path)
        {
            uint attributes = GetFileAttributesW(path);
            if (attributes == 0xFFFFFFFF) throw new IOException("无法读取路径属性：" + path);
            return (attributes & 0x400) != 0;
        }

        public static string ResolveFinalPath(string path)
        {
            IntPtr handle = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
            if (handle == new IntPtr(-1))
                throw new IOException("无法解析目录入口：" + path + " (Win32 " + Marshal.GetLastWin32Error() + ")");
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint length = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                if (length == 0) throw new IOException("无法解析最终路径：" + path);
                if (length >= sb.Capacity)
                {
                    sb = new StringBuilder((int)length + 1);
                    length = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                }
                string value = sb.ToString();
                if (value.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) value = @"\\" + value.Substring(8);
                else if (value.StartsWith(@"\\?\", StringComparison.Ordinal)) value = value.Substring(4);
                return Path.GetFullPath(value);
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        public static bool SamePath(string a, string b)
        {
            if (a == null || b == null) return false;
            try
            {
                return String.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }
}
