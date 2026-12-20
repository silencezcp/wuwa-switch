using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WuWaSwitch
{
    public sealed class TierRemovalItem
    {
        public string Path = "";
        public string Kind = "";
        public bool IsDirectory;
        public bool IsLink;
        public long Bytes;
        public int Files;
    }

    public sealed class TierRemovalPlan
    {
        public Region Region;
        public string Tier = "";
        public string ClientDir = "";
        public readonly List<TierRemovalItem> Items = new List<TierRemovalItem>();
        public long GameBytes;
        public long CacheBytes;
        public int GameFiles;
        public int CacheFiles;
        public bool HasRegistration;
        public bool HasGameContent;
        public bool Scanned;
        public string Error = "";

        public long TotalBytes { get { return GameBytes + CacheBytes; } }
        public int TotalFiles { get { return GameFiles + CacheFiles; } }
        public bool AnythingToRemove { get { return Items.Count > 0 || HasRegistration; } }
        public string TierUpper { get { return (Tier ?? "").ToUpperInvariant(); } }
    }

    public sealed class TierRemovalResult
    {
        public bool DryRun;
        public long RemovedBytes;
        public int RemovedFiles;
        public int RemovedEntries;
        public bool ConfigUpdated;
        public readonly List<string> Errors = new List<string>();
    }

    /// <summary>
    /// Removes one quality tier (SD / HD / UHD) from a client: its Client/Content pack folder,
    /// tier-specific optional/video resources under Client/Saved/Resources, its launcherDownload
    /// cache folder, and the matching version registrations. Shared data (Paks, common cache,
    /// base optional packs) is never touched. The caller must guard running game/launcher processes.
    /// </summary>
    public static class TierResourceRemover
    {
        public static TierRemovalPlan Plan(ManagerOptions options, Region region, string tier)
        {
            TierRemovalPlan plan = new TierRemovalPlan();
            plan.Region = region;
            plan.Scanned = true;
            try { plan.Tier = ResourcePackPlanner.NormalizeTier(tier) ?? ""; }
            catch (SwitchException) { plan.Tier = ""; }
            if (String.IsNullOrEmpty(plan.Tier))
            {
                plan.Error = "无效的画质档位，只支持 UHD、HD、SD。";
                return plan;
            }
            try
            {
                string clientDir = ResourcePackPlanner.ResolveClientDir(options, region);
                plan.ClientDir = clientDir;
                if (String.IsNullOrEmpty(clientDir) || !Directory.Exists(clientDir))
                {
                    plan.Error = "客户端文件夹不存在：" + clientDir;
                    return plan;
                }
                string root = FullPath(clientDir);
                string upper = plan.Tier.ToUpperInvariant();
                string contentDir = Path.Combine(root, "Client", "Content", upper);
                plan.HasGameContent = Directory.Exists(contentDir);
                AddDirectory(plan, contentDir, "游戏资源", false);
                string savedRoot = Path.Combine(root, "Client", "Saved", "Resources");
                if (Directory.Exists(savedRoot)) ScanSavedResources(plan, savedRoot, plan.Tier);
                AddDirectory(plan, Path.Combine(root, "launcherDownload", plan.Tier), "预下载缓存", true);
                plan.HasRegistration = HasRegistration(root, plan.Tier);
                return plan;
            }
            catch (Exception ex)
            {
                plan.Error = ex.Message;
                return plan;
            }
        }

        public static TierRemovalResult Execute(ManagerOptions options, Region region, string tier,
            TierRemovalPlan plan, bool dryRun, Action<string> progress)
        {
            TierRemovalResult result = new TierRemovalResult();
            result.DryRun = dryRun;
            if (plan == null || !plan.Scanned)
            {
                result.Errors.Add("未生成删除计划。");
                return result;
            }
            if (!String.IsNullOrEmpty(plan.Error))
            {
                result.Errors.Add(plan.Error);
                return result;
            }
            if (!Directory.Exists(plan.ClientDir))
            {
                result.Errors.Add("客户端文件夹不存在：" + plan.ClientDir);
                return result;
            }
            string root = FullPath(plan.ClientDir);
            if (dryRun)
            {
                foreach (TierRemovalItem item in plan.Items)
                {
                    result.RemovedEntries++;
                    result.RemovedBytes += item.Bytes;
                    result.RemovedFiles += item.Files;
                    if (progress != null)
                        progress("将删除 " + Relative(root, item.Path) + "（" +
                            ResourcePackDownloader.FormatBytes(item.Bytes) + "）");
                }
                if (plan.HasRegistration)
                {
                    result.ConfigUpdated = true;
                    if (progress != null) progress("将清除 " + plan.TierUpper + " 的版本登记");
                }
                return result;
            }

            foreach (TierRemovalItem item in plan.Items)
            {
                string full;
                try { full = FullPath(item.Path); }
                catch (Exception ex) { result.Errors.Add("无法解析路径 " + item.Path + "：" + ex.Message); continue; }
                if (!IsWithin(root, full))
                {
                    result.Errors.Add("拒绝删除客户端目录之外的路径：" + full);
                    continue;
                }
                try
                {
                    if (item.IsDirectory)
                    {
                        if (!Directory.Exists(full)) continue;
                        DeleteTree(full);
                    }
                    else
                    {
                        if (!File.Exists(full)) continue;
                        DeleteFile(full);
                    }
                    result.RemovedEntries++;
                    result.RemovedBytes += item.Bytes;
                    result.RemovedFiles += item.Files;
                    if (progress != null)
                        progress("已删除 " + Relative(root, full) + "（" +
                            ResourcePackDownloader.FormatBytes(item.Bytes) + "）");
                }
                catch (Exception ex)
                {
                    result.Errors.Add(Relative(root, full) + "：" + ex.Message);
                }
            }

            if (result.Errors.Count == 0)
            {
                try
                {
                    bool changed = false;
                    changed |= RemoveBundleFromRootConfig(Path.Combine(root, "launcherDownloadConfig.json"), plan.Tier);
                    changed |= RemoveTierFromDownloadConfig(
                        Path.Combine(root, "launcherDownload", "launcherDownloadConfig.json"), plan.Tier);
                    changed |= DeleteTierMarkers(root, plan.Tier);
                    result.ConfigUpdated = changed;
                    if (changed && progress != null) progress("已清除 " + plan.TierUpper + " 的版本登记");
                }
                catch (Exception ex)
                {
                    result.Errors.Add("清除版本登记失败：" + ex.Message);
                }
            }
            else if (plan.HasRegistration)
            {
                result.Errors.Add("存在未删除项，已保留 launcherDownloadConfig 中的档位登记；解除占用后可重试。");
            }
            return result;
        }

        public static string DescribePlan(TierRemovalPlan plan)
        {
            if (plan == null) return "";
            if (!String.IsNullOrEmpty(plan.Error)) return plan.Error;
            if (!plan.AnythingToRemove) return "没有可删除的资源。";
            return "游戏资源 " + ResourcePackDownloader.FormatBytes(plan.GameBytes) + "（" + plan.GameFiles + " 个文件）" +
                " · 预下载缓存 " + ResourcePackDownloader.FormatBytes(plan.CacheBytes) + "（" + plan.CacheFiles + " 个文件）" +
                " · 合计 " + ResourcePackDownloader.FormatBytes(plan.TotalBytes);
        }

        // ---- plan helpers -------------------------------------------------------------

        private static string FullPath(string path)
        {
            string full = Path.GetFullPath(path);
            if (full.Length > 3) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full;
        }

        private static bool IsWithin(string root, string full)
        {
            string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString()) ? root : root + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string Relative(string root, string full)
        {
            string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString()) ? root : root + Path.DirectorySeparatorChar;
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return full.Substring(prefix.Length);
            return full;
        }

        private static bool IsLink(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch { return false; }
        }

        private static void AddDirectory(TierRemovalPlan plan, string path, string kind, bool cache)
        {
            if (!Directory.Exists(path)) return;
            TierRemovalItem item = new TierRemovalItem();
            item.Path = path;
            item.Kind = kind;
            item.IsDirectory = true;
            item.IsLink = IsLink(path);
            long bytes = 0;
            int files = 0;
            if (!item.IsLink) MeasureDirectory(path, ref bytes, ref files);
            item.Bytes = bytes;
            item.Files = files;
            plan.Items.Add(item);
            if (cache) { plan.CacheBytes += bytes; plan.CacheFiles += files; }
            else { plan.GameBytes += bytes; plan.GameFiles += files; }
        }

        private static void AddFile(TierRemovalPlan plan, string path, string kind)
        {
            if (!File.Exists(path)) return;
            TierRemovalItem item = new TierRemovalItem();
            item.Path = path;
            item.Kind = kind;
            item.IsDirectory = false;
            item.IsLink = IsLink(path);
            try
            {
                item.Bytes = new FileInfo(path).Length;
                item.Files = 1;
            }
            catch { }
            plan.Items.Add(item);
            plan.GameBytes += item.Bytes;
            plan.GameFiles += item.Files;
        }

        private static void MeasureDirectory(string root, ref long bytes, ref int files)
        {
            Stack<string> stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                string[] dirs;
                string[] entries;
                try
                {
                    dirs = Directory.GetDirectories(dir);
                    entries = Directory.GetFiles(dir);
                }
                catch { continue; }
                foreach (string sub in dirs)
                {
                    if (IsLink(sub)) continue;
                    stack.Push(sub);
                }
                foreach (string file in entries)
                {
                    try
                    {
                        bytes += new FileInfo(file).Length;
                        files++;
                    }
                    catch { }
                }
            }
        }

        private static void ScanSavedResources(TierRemovalPlan plan, string savedRoot, string tier)
        {
            string upper = tier.ToUpperInvariant();
            Regex token = new Regex("(^|_)" + Regex.Escape(tier) + "(_|\\.)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            Stack<string> stack = new Stack<string>();
            stack.Push(savedRoot);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                string[] subDirs;
                try { subDirs = Directory.GetDirectories(dir); }
                catch { subDirs = new string[0]; }
                bool videoParent = String.Equals(Path.GetFileName(dir), "Video", StringComparison.OrdinalIgnoreCase);
                foreach (string sub in subDirs)
                {
                    string name = Path.GetFileName(sub);
                    bool tierDir = videoParent
                        ? String.Equals(name, tier, StringComparison.OrdinalIgnoreCase)
                        : name.EndsWith("_" + upper, StringComparison.OrdinalIgnoreCase);
                    if (tierDir)
                    {
                        AddDirectory(plan, sub, videoParent ? "视频资源" : "可选资源", false);
                        continue;
                    }
                    if (IsLink(sub)) continue;
                    stack.Push(sub);
                }
                string[] files;
                try { files = Directory.GetFiles(dir); }
                catch { files = new string[0]; }
                foreach (string file in files)
                {
                    string name = Path.GetFileName(file);
                    if (token.IsMatch(name)) AddFile(plan, file, "挂载/清单文件");
                }
            }
        }

        // ---- safe deletion -------------------------------------------------------------

        private static void DeleteFile(string path)
        {
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }

        private static void DeleteTree(string path)
        {
            if (IsLink(path))
            {
                // Remove only the link itself; never recurse into its target.
                try { Directory.Delete(path, false); }
                catch { Directory.Delete(path, true); }
                return;
            }
            foreach (string sub in Directory.GetDirectories(path))
            {
                if (IsLink(sub))
                {
                    try { Directory.Delete(sub, false); }
                    catch { Directory.Delete(sub, true); }
                }
                else DeleteTree(sub);
            }
            foreach (string file in Directory.GetFiles(path)) DeleteFile(file);
            Directory.Delete(path, false);
        }

        // ---- version registrations -----------------------------------------------------

        private static bool HasRegistration(string root, string tier)
        {
            if (RootConfigHasTier(Path.Combine(root, "launcherDownloadConfig.json"), tier)) return true;
            if (DownloadConfigHasTier(Path.Combine(root, "launcherDownload", "launcherDownloadConfig.json"), tier)) return true;
            return FindTierMarkers(root, tier).Count > 0;
        }

        private static List<string> FindTierMarkers(string root, string tier)
        {
            List<string> hits = new List<string>();
            string dir = Path.Combine(root, "launcherDownloadConfig");
            if (!Directory.Exists(dir)) return hits;
            try
            {
                foreach (string file in Directory.GetFiles(dir, "*.json"))
                    if (String.Equals(Path.GetFileNameWithoutExtension(file), tier, StringComparison.OrdinalIgnoreCase))
                        hits.Add(file);
            }
            catch { }
            return hits;
        }

        private static bool RootConfigHasTier(string file, string tier)
        {
            if (!File.Exists(file)) return false;
            try
            {
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "本地下载配置");
                object bundles;
                if (!root.TryGetValue("bundles", out bundles)) return false;
                IDictionary<string, object> dict = bundles as IDictionary<string, object>;
                if (dict == null) return false;
                foreach (string key in dict.Keys)
                    if (String.Equals(key, tier, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }
            return false;
        }

        private static bool DownloadConfigHasTier(string file, string tier)
        {
            if (!File.Exists(file)) return false;
            try
            {
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "下载状态配置");
                object value;
                if (root.TryGetValue("packStates", out value))
                {
                    IDictionary<string, object> dict = value as IDictionary<string, object>;
                    if (dict != null)
                        foreach (string key in dict.Keys)
                            if (String.Equals(key, tier, StringComparison.OrdinalIgnoreCase)) return true;
                }
                if (root.TryGetValue("bundleStates", out value))
                {
                    IDictionary<string, object> dict = value as IDictionary<string, object>;
                    if (dict != null)
                        foreach (string key in dict.Keys)
                            if (String.Equals(key, tier, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool RemoveKeys(IDictionary<string, object> dict, string tier)
        {
            if (dict == null) return false;
            List<string> remove = new List<string>();
            foreach (string key in dict.Keys)
                if (String.Equals(key, tier, StringComparison.OrdinalIgnoreCase)) remove.Add(key);
            foreach (string key in remove) dict.Remove(key);
            return remove.Count > 0;
        }

        private static bool RemoveBundleFromRootConfig(string file, string tier)
        {
            if (!File.Exists(file)) return false;
            IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "本地下载配置");
            object bundles;
            if (!root.TryGetValue("bundles", out bundles)) return false;
            if (!RemoveKeys(bundles as IDictionary<string, object>, tier)) return false;
            WriteJson(file, root);
            return true;
        }

        private static bool RemoveTierFromDownloadConfig(string file, string tier)
        {
            if (!File.Exists(file)) return false;
            IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "下载状态配置");
            bool changed = false;
            object value;
            if (root.TryGetValue("packStates", out value)) changed |= RemoveKeys(value as IDictionary<string, object>, tier);
            if (root.TryGetValue("bundleStates", out value)) changed |= RemoveKeys(value as IDictionary<string, object>, tier);
            if (!changed) return false;
            WriteJson(file, root);
            return true;
        }

        private static bool DeleteTierMarkers(string root, string tier)
        {
            List<string> markers = FindTierMarkers(root, tier);
            foreach (string file in markers) File.Delete(file);
            return markers.Count > 0;
        }

        private static void WriteJson(string file, object root)
        {
            string temp = file + ".wuwa-delete.tmp";
            File.WriteAllText(temp, JsonCodec.Stringify(root), new UTF8Encoding(false));
            File.Copy(temp, file, true);
            File.Delete(temp);
        }
    }
}
