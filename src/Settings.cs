using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WuWaSwitch
{
    public sealed class ResourceScanInfo
    {
        public List<string> InstalledTiers = new List<string>();
        public string PreferredTier = "";
        public string Version = "";
        public string AppId = "";
        public bool LooksLikeGame;
        public bool Exists;
        public string Error = "";
        public string TierSummary { get { return InstalledTiers.Count == 0 ? "未检测到" : String.Join(" / ", InstalledTiers.ToArray()); } }
    }

    public static class ResourceTierScanner
    {
        private static readonly string[] Priority = { "UHD", "HD", "SD" };

        public static string NormalizeTier(string value)
        {
            string tier = (value ?? "").Trim().ToLowerInvariant();
            return tier == "uhd" || tier == "hd" || tier == "sd" ? tier : null;
        }

        /// <summary>Chooses only a tier declared/installed for this client and rejects unavailable choices.</summary>
        public static string ChooseLaunchTier(RegionSnapshotInfo info, string requestedTier)
        {
            if (info == null) throw new SwitchException("无法读取客户端资源档位。");
            string preferred = NormalizeTier(info.ResourceTier);
            List<string> available = new List<string>();
            if (info.InstalledTiers != null)
                foreach (string value in info.InstalledTiers)
                {
                    string tier = NormalizeTier(value);
                    if (tier != null && !available.Contains(tier)) available.Add(tier);
                }
            if (String.IsNullOrWhiteSpace(requestedTier))
            {
                if (preferred != null) return preferred;
                if (available.Count > 0) return available[0];
                throw new SwitchException("客户端没有检测到可用的 UHD / HD / SD 资源档位，不能安全生成 -krqlv 参数。");
            }
            string requested = NormalizeTier(requestedTier);
            if (requested == null) throw new SwitchException("无效的画质档位，只支持 UHD、HD 或 SD。");
            bool allowed = available.Count > 0 ? available.Contains(requested) : preferred == requested;
            if (!allowed)
                throw new SwitchException("当前客户端未安装 " + requested.ToUpperInvariant() + " 画质资源，不能以 -krqlv=" + requested + " 启动。请先在官方启动器安装该档位，或改选已检测到的档位。");
            return requested;
        }

        public static ResourceScanInfo Scan(string clientDir)
        {
            ResourceScanInfo info = new ResourceScanInfo();
            if (String.IsNullOrWhiteSpace(clientDir)) { info.Error = "客户端文件夹为空。"; return info; }
            try
            {
                if (!Directory.Exists(clientDir)) { info.Error = "客户端文件夹不存在。"; return info; }
                info.Exists = true;
                info.LooksLikeGame = File.Exists(Path.Combine(clientDir, "Wuthering Waves.exe")) &&
                    File.Exists(Path.Combine(clientDir, "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe"));
                if (!info.LooksLikeGame) info.Error = "目录中缺少 Wuthering Waves.exe 或 Client\\Binaries\\Win64\\Client-Win64-Shipping.exe。";
                HashSet<string> configured = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string config = Path.Combine(clientDir, "launcherDownloadConfig.json");
                if (File.Exists(config))
                {
                    string text = File.ReadAllText(config, Encoding.UTF8);
                    Match app = Regex.Match(text, "\"appId\"\\s*:\\s*\"([^\"]+)\"");
                    if (app.Success) info.AppId = app.Groups[1].Value;
                    Match bundles = Regex.Match(text, "\"bundles\"\\s*:\\s*\\{([^}]*\\})");
                    if (bundles.Success)
                    {
                        foreach (Match m in Regex.Matches(bundles.Groups[1].Value, "\"(UHD|HD|SD)\"\\s*:\\s*\\{\\s*\"version\"\\s*:\\s*\"([^\"]*)\""))
                        {
                            configured.Add(m.Groups[1].Value);
                            if (String.IsNullOrEmpty(info.Version)) info.Version = m.Groups[2].Value;
                        }
                    }
                }
                HashSet<string> evidence = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string tier in Priority)
                {
                    string dir = Path.Combine(clientDir, "Client", "Content", tier);
                    if (!Directory.Exists(dir)) continue;
                    try
                    {
                        if (Directory.EnumerateFiles(dir, "*.pak", SearchOption.TopDirectoryOnly).Any()) evidence.Add(tier);
                    }
                    catch { }
                }
                // Configuration is authoritative for which tier the official launcher uses,
                // but only if that tier is actually present (package dir or config-only layout).
                foreach (string tier in Priority)
                {
                    if (evidence.Contains(tier) || configured.Contains(tier))
                    {
                        if (evidence.Contains(tier) || configured.Contains(tier)) info.InstalledTiers.Add(tier);
                    }
                }
                string preferred = "";
                foreach (string tier in Priority)
                    if (configured.Contains(tier) && evidence.Contains(tier)) { preferred = tier; break; }
                if (preferred.Length == 0)
                    foreach (string tier in Priority) if (evidence.Contains(tier)) { preferred = tier; break; }
                if (preferred.Length == 0)
                    foreach (string tier in Priority) if (configured.Contains(tier)) { preferred = tier; break; }
                info.PreferredTier = preferred;
                if (info.LooksLikeGame && info.InstalledTiers.Count == 0)
                    info.Error = "目录有效，但未在 Client\\Content 或 launcherDownloadConfig.json 中扫描到 UHD / HD / SD。";
            }
            catch (Exception ex) { info.Error = ex.Message; }
            return info;
        }
    }

    public sealed class AppSettings
    {
        public string ChinaClientDir = "";
        public string GlobalClientDir = "";
        public string ChinaLauncherDir = "";
        public string GlobalLauncherDir = "";
        public string ChinaLaunchTier = "";
        public string GlobalLaunchTier = "";

        public static AppSettings FromOptions(ManagerOptions options)
        {
            AppSettings s = new AppSettings();
            s.ChinaClientDir = options.ChinaSnapshotDirOverride ?? options.SnapshotDir(Region.China);
            s.GlobalClientDir = options.GlobalSnapshotDirOverride ?? options.SnapshotDir(Region.Global);
            s.ChinaLauncherDir = options.LauncherChinaDir;
            s.GlobalLauncherDir = options.LauncherGlobalDir;
            return s;
        }

        public ManagerOptions ToOptions()
        {
            ManagerOptions o = ManagerOptions.CreateUnconfiguredDefaults();
            o.ChinaSnapshotDirOverride = ChinaClientDir;
            o.GlobalSnapshotDirOverride = GlobalClientDir;
            o.LauncherChinaDir = ChinaLauncherDir;
            o.LauncherGlobalDir = GlobalLauncherDir;
            return o;
        }

        public AppSettings Clone()
        {
            AppSettings s = new AppSettings();
            s.ChinaClientDir = ChinaClientDir; s.GlobalClientDir = GlobalClientDir;
            s.ChinaLauncherDir = ChinaLauncherDir; s.GlobalLauncherDir = GlobalLauncherDir;
            s.ChinaLaunchTier = ChinaLaunchTier; s.GlobalLaunchTier = GlobalLaunchTier;
            return s;
        }
    }

    public static class AppSettingsStore
    {
        public const string SettingsSchema = "wuwa-switch-settings";
        public static string SettingsFile(ManagerOptions options) { return Path.Combine(options.AppRoot, "settings.json"); }

        public static AppSettings TryLoad(ManagerOptions options)
        {
            string file = SettingsFile(options);
            if (!File.Exists(file)) return null;
            try
            {
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "设置");
                if (JsonCodec.Str(root, "schema") != SettingsSchema) return null;
                AppSettings s = new AppSettings();
                s.ChinaClientDir = JsonCodec.Str(root, "chinaClientDir");
                s.GlobalClientDir = JsonCodec.Str(root, "globalClientDir");
                s.ChinaLauncherDir = JsonCodec.Str(root, "chinaLauncherDir");
                s.GlobalLauncherDir = JsonCodec.Str(root, "globalLauncherDir");
                s.ChinaLaunchTier = JsonCodec.Str(root, "chinaLaunchTier");
                s.GlobalLaunchTier = JsonCodec.Str(root, "globalLaunchTier");
                if (String.IsNullOrEmpty(s.ChinaClientDir) || String.IsNullOrEmpty(s.GlobalClientDir) ||
                    String.IsNullOrEmpty(s.ChinaLauncherDir) || String.IsNullOrEmpty(s.GlobalLauncherDir)) return null;
                return s;
            }
            catch { return null; }
        }

        public static void WriteFile(ManagerOptions options, AppSettings settings)
        {
            Directory.CreateDirectory(options.AppRoot);
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["schema"] = SettingsSchema;
            root["version"] = 1;
            root["updatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            root["chinaClientDir"] = settings.ChinaClientDir;
            root["globalClientDir"] = settings.GlobalClientDir;
            root["chinaLauncherDir"] = settings.ChinaLauncherDir;
            root["globalLauncherDir"] = settings.GlobalLauncherDir;
            root["chinaLaunchTier"] = ResourceTierScanner.NormalizeTier(settings.ChinaLaunchTier) ?? "";
            root["globalLaunchTier"] = ResourceTierScanner.NormalizeTier(settings.GlobalLaunchTier) ?? "";
            string file = SettingsFile(options);
            string temp = file + ".tmp";
            File.WriteAllText(temp, JsonCodec.Serializer().Serialize(root), new UTF8Encoding(false));
            if (File.Exists(file)) File.Delete(file);
            File.Move(temp, file);
        }

        public static void DeleteFile(ManagerOptions options)
        {
            string file = SettingsFile(options);
            if (File.Exists(file)) File.Delete(file);
        }
    }

    public sealed class SettingsApplyResult
    {
        public ManagerStatus Status;
        public bool LinksRepaired;
    }

    public static class SettingsApplier
    {
        public static SettingsApplyResult Apply(AppSettings desired)
        {
            ManagerOptions baseOptions = ManagerOptions.CreateUnconfiguredDefaults();
            Manager previousManager = new Manager(ManagerOptions.Defaults());
            ManagerStatus previousStatus = previousManager.Inspect(false);
            string previousActive = previousStatus.ActiveKey;
            string settingsFile = AppSettingsStore.SettingsFile(baseOptions);
            byte[] previousBytes = File.Exists(settingsFile) ? File.ReadAllBytes(settingsFile) : null;
            try
            {
                AppSettingsStore.WriteFile(baseOptions, desired);
                Manager next = new Manager(desired.ToOptions());
                ManagerStatus status = next.Inspect(false);
                bool repaired = false;
                if (!status.IsReady)
                {
                    if (!status.Regions.All(x => x.SnapshotExists))
                        throw new SwitchException("两套客户端文件夹都必须存在，且不能与当前活动入口形成循环。");
                    if (status.GameRunning || status.UpdaterRunning || status.LauncherRunning)
                        throw new SwitchException("路径已验证，但当前有游戏或官方启动器在运行。请先完全退出它们，再保存设置以重新连接目录入口。");
                    Region? preferred = null;
                    if (!String.IsNullOrEmpty(previousActive)) preferred = Regions.Parse(previousActive);
                    next.RepairTo(preferred);
                    status = next.Inspect(false);
                    if (!status.IsReady) throw new SwitchException("目录入口未能解析到新路径。");
                    repaired = true;
                }
                if (!String.IsNullOrEmpty(previousActive) && !String.Equals(status.ActiveKey, previousActive, StringComparison.OrdinalIgnoreCase))
                {
                    next.SwitchTo(Regions.Parse(previousActive));
                    status = next.Inspect(false);
                }
                try { previousManager.Log("SETTINGS applied cnClient=" + desired.ChinaClientDir + " globalClient=" + desired.GlobalClientDir + " active=" + status.ActiveKey); } catch { }
                SettingsApplyResult result = new SettingsApplyResult();
                result.Status = status;
                result.LinksRepaired = repaired;
                return result;
            }
            catch
            {
                try
                {
                    if (previousBytes == null) AppSettingsStore.DeleteFile(baseOptions);
                    else File.WriteAllBytes(settingsFile, previousBytes);
                }
                catch { }
                throw;
            }
        }
    }

    /// <summary>Normalizes user-entered folders without mistaking two launcher aliases for the same game snapshot.</summary>
    public static class SettingsPathResolver
    {
        public static string CleanInput(string text)
        {
            string value = Environment.ExpandEnvironmentVariables((text ?? "").Trim());
            if (value.Length >= 2 && value.StartsWith("\"") && value.EndsWith("\""))
                value = value.Substring(1, value.Length - 2);
            return value;
        }

        public static string CanonicalLauncher(string text)
        {
            return Native.ResolveFinalPath(CleanInput(text));
        }

        public static string CanonicalClient(Region region, string clientText, string canonicalLauncherDir, ManagerOptions options)
        {
            string raw = Path.GetFullPath(CleanInput(clientText));
            string final = Native.ResolveFinalPath(raw);
            // Both official launchers intentionally keep a sibling junction named
            // "Wuthering Waves Game". These junctions point at the *active* snapshot,
            // so resolving both blindly makes the China and Global entries look identical.
            // Recognize the region's own launcher junction and map it back to that region's
            // real managed snapshot instead.
            string launcherChild = Path.GetFullPath(Path.Combine(canonicalLauncherDir, "Wuthering Waves Game"));
            if (PathEquals(raw, launcherChild) && !PathEquals(raw, final))
            {
                string managed = Path.GetFullPath(Path.Combine(options.AppRoot, "library", Regions.Key(region), "game"));
                if (Directory.Exists(managed)) return Native.ResolveFinalPath(managed);
            }
            return final;
        }

        private static bool PathEquals(string a, string b)
        {
            return String.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
    }
}
