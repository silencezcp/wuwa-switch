using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace WuWaSwitch
{
    /// <summary>One file in an official gameResources.json manifest.</summary>
    public sealed class ApplyFileEntry
    {
        public string Dest = "";
        public string Md5 = "";
        public long Size;
        public string FromFolder = "";

        public bool IsDiff
        {
            get
            {
                string d = Dest.ToLowerInvariant();
                return d.EndsWith(".krpdiff", StringComparison.Ordinal) || d.EndsWith(".krdiff", StringComparison.Ordinal);
            }
        }
    }

    /// <summary>One groupInfos entry: a .krpdiff directory patch with its source and output files.</summary>
    public sealed class ApplyGroup
    {
        public string Diff = "";
        public List<ApplyFileEntry> SrcFiles = new List<ApplyFileEntry>();
        public List<ApplyFileEntry> DstFiles = new List<ApplyFileEntry>();
    }

    /// <summary>The official incremental manifest (gameResources.json), including group patches.</summary>
    public sealed class ApplyManifest
    {
        public List<ApplyFileEntry> Resources = new List<ApplyFileEntry>();
        public List<ApplyGroup> Groups = new List<ApplyGroup>();
        public List<string> DeleteFiles = new List<string>();
        public List<string> ApplyTypes = new List<string>();
        public long TotalBytes;

        public static ApplyManifest Parse(string json)
        {
            ApplyManifest manifest = new ApplyManifest();
            IDictionary<string, object> root;
            try { root = JsonCodec.Object(JsonCodec.Parse(json), "增量清单"); }
            catch (Exception ex) { throw new SwitchException("增量清单无法解析：" + ex.Message); }

            object resources;
            if (root.TryGetValue("resource", out resources))
            {
                foreach (object item in AsArray(resources))
                {
                    IDictionary<string, object> entry = AsDict(item);
                    if (entry == null) continue;
                    ApplyFileEntry file = ReadFile(entry);
                    if (file == null) continue;
                    manifest.Resources.Add(file);
                    manifest.TotalBytes += file.Size;
                }
            }
            if (manifest.Resources.Count == 0) throw new SwitchException("增量清单中没有 resource 条目。");

            object groups;
            if (root.TryGetValue("groupInfos", out groups))
            {
                foreach (object item in AsArray(groups))
                {
                    IDictionary<string, object> group = AsDict(item);
                    if (group == null) continue;
                    ApplyGroup g = new ApplyGroup();
                    g.Diff = JsonCodec.Str(group, "dest");
                    if (String.IsNullOrEmpty(g.Diff)) continue;
                    g.SrcFiles = ReadFileList(group, "srcFiles");
                    g.DstFiles = ReadFileList(group, "dstFiles");
                    if (g.DstFiles.Count == 0) continue;
                    manifest.Groups.Add(g);
                }
            }

            object delete;
            if (root.TryGetValue("deleteFiles", out delete))
            {
                foreach (object item in AsArray(delete))
                {
                    string dest = item as string;
                    if (String.IsNullOrEmpty(dest)) continue;
                    try { manifest.DeleteFiles.Add(ResourcePackPlanner.NormalizeDest(dest)); }
                    catch (SwitchException) { }
                }
            }

            object types;
            if (root.TryGetValue("applyTypes", out types))
            {
                foreach (object item in AsArray(types))
                {
                    string value = item as string;
                    if (!String.IsNullOrEmpty(value)) manifest.ApplyTypes.Add(value);
                }
            }
            return manifest;
        }

        private static List<ApplyFileEntry> ReadFileList(IDictionary<string, object> obj, string key)
        {
            List<ApplyFileEntry> result = new List<ApplyFileEntry>();
            object value;
            if (!obj.TryGetValue(key, out value)) return result;
            foreach (object item in AsArray(value))
            {
                IDictionary<string, object> entry = AsDict(item);
                if (entry == null) continue;
                ApplyFileEntry file = ReadFile(entry);
                if (file != null) result.Add(file);
            }
            return result;
        }

        private static ApplyFileEntry ReadFile(IDictionary<string, object> entry)
        {
            string dest = JsonCodec.Str(entry, "dest");
            string md5 = JsonCodec.Str(entry, "md5");
            long size = JsonCodec.Long(entry, "size", false);
            if (String.IsNullOrEmpty(dest) || String.IsNullOrEmpty(md5) || size <= 0) return null;
            try { dest = ResourcePackPlanner.NormalizeDest(dest); }
            catch (SwitchException) { return null; }
            return new ApplyFileEntry
            {
                Dest = dest,
                Md5 = md5,
                Size = size,
                FromFolder = JsonCodec.Str(entry, "fromFolder")
            };
        }

        private static IDictionary<string, object> AsDict(object value) { return value as IDictionary<string, object>; }

        private static IEnumerable<object> AsArray(object value)
        {
            if (value == null) return new object[0];
            try { return JsonCodec.Array(value, "清单数组"); }
            catch { return new object[0]; }
        }
    }

    /// <summary>Everything needed to apply one predownload pack (common / uhd / hd / sd).</summary>
    public sealed class ApplyPackPlan
    {
        public string Name = "";
        public string Version = "";
        public string FromVersion = "";
        public string ClientDir = "";
        public string CacheDir = "";
        public string StagingDir = "";
        public string CdnUrl = "";
        public string PatchBaseUrl = "";
        public string HpatchzPath = "";
        public ApplyManifest Manifest;
        public List<ApplyFileEntry> FullFiles = new List<ApplyFileEntry>();
        public List<ApplyGroup> Groups = new List<ApplyGroup>();
        public List<string> Missing = new List<string>();
        public bool OfficialOpen;
        public string Warning = "";
        public long TotalBytes;

        public string StatePath { get { return Path.Combine(CacheDir, "wuwa-switch-apply-state.json"); } }
        public string DonePath { get { return Path.Combine(CacheDir, "wuwa-switch-apply.json"); } }
        public string OutputDir(string dest) { return Path.Combine(StagingDir, "files", dest.Replace('/', Path.DirectorySeparatorChar)); }

        /// <summary>Unique output files migrated into the game directory (full files win over patch outputs).</summary>
        public List<ApplyFileEntry> MigrationTargets()
        {
            List<ApplyFileEntry> targets = new List<ApplyFileEntry>();
            targets.AddRange(FullFiles);
            HashSet<string> seen = new HashSet<string>(FullFiles.Select(x => x.Dest), StringComparer.OrdinalIgnoreCase);
            foreach (ApplyGroup group in Groups)
                foreach (ApplyFileEntry file in group.DstFiles)
                    if (seen.Add(file.Dest)) targets.Add(file);
            return targets;
        }

        /// <summary>Estimated bytes of local work (patch outputs + verification + migration).</summary>
        public long ApplyWorkBytes()
        {
            long bytes = 0;
            foreach (ApplyFileEntry file in MigrationTargets()) bytes += file.Size;
            foreach (ApplyGroup group in Groups)
            {
                foreach (ApplyFileEntry src in group.SrcFiles) bytes += src.Size;
                foreach (ApplyFileEntry dst in group.DstFiles) bytes += dst.Size;
            }
            return bytes;
        }

        public int ApplyStepCount()
        {
            return Groups.Count + MigrationTargets().Count;
        }

        public string CachePath(ApplyFileEntry file)
        {
            return Path.Combine(CacheDir, file.Dest.Replace('/', Path.DirectorySeparatorChar));
        }

        public string GamePath(string dest)
        {
            string normalized = ResourcePackPlanner.NormalizeDest(dest);
            string path = Path.GetFullPath(Path.Combine(ClientDir, normalized.Replace('/', Path.DirectorySeparatorChar)));
            string root = ClientDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new SwitchException("清单路径越出游戏目录：" + dest);
            return path;
        }

        public string ResourceUrl(ApplyFileEntry file)
        {
            string baseUrl = String.IsNullOrEmpty(file.FromFolder)
                ? PatchBaseUrl
                : CdnUrl + file.FromFolder.TrimEnd('/') + "/";
            return baseUrl + file.Dest;
        }
    }

    public static class IncrementalApplyPlanner
    {
        /// <summary>Packs recorded for the locally installed bundle that contains the tier.</summary>
        public static List<string> BundlePacks(string clientDir, string tier)
        {
            List<string> result = new List<string>();
            string file = Path.Combine(clientDir, "launcherDownloadConfig.json");
            try
            {
                if (File.Exists(file))
                {
                    IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "本地下载配置");
                    object bundles;
                    if (root.TryGetValue("bundles", out bundles))
                    {
                        IDictionary<string, object> dict = bundles as IDictionary<string, object>;
                        if (dict != null)
                        {
                            foreach (KeyValuePair<string, object> pair in dict)
                            {
                                IDictionary<string, object> bundle = pair.Value as IDictionary<string, object>;
                                if (bundle == null) continue;
                                object packs;
                                if (!bundle.TryGetValue("resourcePacks", out packs)) continue;
                                List<string> names = new List<string>();
                                foreach (object item in packs as IEnumerable<object> ?? new object[0])
                                {
                                    string name = item as string;
                                    if (!String.IsNullOrEmpty(name)) names.Add(name.ToLowerInvariant());
                                }
                                if (names.Contains(tier)) { result = names; break; }
                            }
                        }
                    }
                }
            }
            catch { }
            if (result.Count == 0)
            {
                result.Add("common");
                result.Add(tier);
            }
            return result;
        }

        /// <summary>
        /// Packs already applied (and whose downloaded cache was removed) by an interrupted
        /// multi-pack update for this tier and target version. Lets a retry apply only the
        /// remaining packs, since the finished pack's cache is already gone.
        /// </summary>
        public static HashSet<string> AppliedPacks(string clientDir, string tier, string version)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string file = AppliedPacksPath(clientDir, tier);
                if (!File.Exists(file)) return set;
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "已应用分包记录");
                if (!String.Equals(JsonCodec.Str(root, "version"), version, StringComparison.OrdinalIgnoreCase)) return set;
                object packs;
                if (root.TryGetValue("packs", out packs))
                {
                    foreach (object item in packs as IEnumerable<object> ?? new object[0])
                    {
                        string pack = item as string;
                        if (!String.IsNullOrEmpty(pack)) set.Add(pack);
                    }
                }
            }
            catch { set.Clear(); }
            return set;
        }

        public static void RecordAppliedPack(string clientDir, string tier, string pack, string version)
        {
            string name = (pack ?? "").Trim().ToLowerInvariant();
            if (String.IsNullOrEmpty(name)) return;
            HashSet<string> packs = AppliedPacks(clientDir, tier, version);
            packs.Add(name);
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["version"] = version ?? "";
            root["packs"] = packs.OrderBy(x => x, StringComparer.Ordinal).ToArray();
            string file = AppliedPacksPath(clientDir, tier);
            string temp = file + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(temp, JsonCodec.Stringify(root), new UTF8Encoding(false));
            File.Copy(temp, file, true);
            File.Delete(temp);
        }

        public static void ClearAppliedPacks(string clientDir, string tier)
        {
            try
            {
                string file = AppliedPacksPath(clientDir, tier);
                if (File.Exists(file)) File.Delete(file);
            }
            catch { }
        }

        private static string AppliedPacksPath(string clientDir, string tier)
        {
            return Path.Combine(clientDir, "wuwa-switch-applied-" + ResourcePackPlanner.NormalizeTier(tier) + ".json");
        }

        /// <summary>
        /// Marks the official launcher's own predownload config as completed so the
        /// launcher shows "predownload complete" for this region, for any quality
        /// tier (UHD / HD / SD). Mirrors the exact fields the official launcher writes
        /// (verified against a completed region): top-level state, bundleStates[...].state
        /// and isPreDownloadComplete. The launcher records the video bundle under the
        /// fixed key "UHD" regardless of the selected quality tier, so both the exact
        /// tier key and the "UHD" key are marked. Only marks state when the target
        /// version matches the configured version so a stale predownload can never be
        /// presented as complete.
        /// </summary>
        public static bool MarkPredownloadComplete(string clientDir, string tier, string targetVersion)
        {
            try
            {
                string file = Path.Combine(clientDir, "launcherDownload", "launcherDownloadConfig.json");
                if (!File.Exists(file)) return false;
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "预下载配置");
                string configured = JsonCodec.Str(root, "version");
                if (String.IsNullOrEmpty(configured) || configured != targetVersion) return false;
                string isPre = JsonCodec.Str(root, "isPreDownload");
                if (!String.Equals(isPre, "True", StringComparison.OrdinalIgnoreCase) &&
                    !String.Equals(isPre, "true", StringComparison.OrdinalIgnoreCase) &&
                    !String.Equals(isPre, "1", StringComparison.Ordinal)) return false;

                // Top-level state is shared by all quality tiers; set it unconditionally.
                root["state"] = "download_completed";

                object bundlesValue;
                IDictionary<string, object> bundles = root.TryGetValue("bundleStates", out bundlesValue)
                    ? bundlesValue as IDictionary<string, object> : null;
                if (bundles != null)
                {
                    bool marked = false;
                    // Mark the exact tier key and the fixed "UHD" video-bundle key.
                    foreach (KeyValuePair<string, object> pair in bundles)
                    {
                        bool isTier = String.Equals(pair.Key, tier, StringComparison.OrdinalIgnoreCase);
                        bool isVideoBundle = String.Equals(pair.Key, "UHD", StringComparison.OrdinalIgnoreCase);
                        if (!isTier && !isVideoBundle) continue;
                        IDictionary<string, object> bundle = pair.Value as IDictionary<string, object>;
                        if (bundle == null) continue;
                        bundle["state"] = "download_completed";
                        bundle["isPreDownload"] = true;
                        bundle["isPreDownloadComplete"] = true;
                        marked = true;
                    }
                    // Fallback for custom bundle layouts with neither the tier nor "UHD":
                    // mark every bundle so any tier's predownload shows as complete.
                    if (!marked)
                    {
                        foreach (KeyValuePair<string, object> pair in bundles)
                        {
                            IDictionary<string, object> bundle = pair.Value as IDictionary<string, object>;
                            if (bundle == null) continue;
                            bundle["state"] = "download_completed";
                            bundle["isPreDownload"] = true;
                            bundle["isPreDownloadComplete"] = true;
                            marked = true;
                        }
                    }
                }

                string temp = file + ".wuwa-mark.tmp";
                File.WriteAllText(temp, JsonCodec.Stringify(root), new UTF8Encoding(false));
                File.Copy(temp, file, true);
                File.Delete(temp);
                return true;
            }
            catch { return false; }
        }

        public static string FindHpatchz(string launcherDir)
        {
            // Prefer a private copy shipped with this tool. Once present, applying an
            // update never needs the official launcher to be installed or running.
            try
            {
                string self = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
                if (!String.IsNullOrEmpty(self))
                {
                    string[] local =
                    {
                        Path.Combine(self, "hpatchz.exe"),
                        Path.Combine(self, "tools", "hpatchz.exe")
                    };
                    foreach (string candidate in local)
                        if (File.Exists(candidate)) return candidate;
                }
            }
            catch { }
            if (String.IsNullOrEmpty(launcherDir) || !Directory.Exists(launcherDir)) return "";
            try
            {
                string[] files = Directory.GetFiles(launcherDir, "hpatchz.exe", SearchOption.AllDirectories);
                return files.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "";
            }
            catch { return ""; }
        }

        public static ApplyPackPlan BuildPack(OfficialIndex index, Region region, string name, string clientDir,
            string cacheRoot, string fromVersion, string hpatchzPath, Func<string, byte[]> fetchBytes)
        {
            name = (name ?? "").Trim().ToLowerInvariant();
            if (String.IsNullOrEmpty(name)) throw new SwitchException("分包名为空。");
            PackInfo pre;
            if (!index.PredownloadPacks.TryGetValue(name, out pre))
                throw new SwitchException("官方预下载配置中没有 " + name + " 分包。");
            if (String.IsNullOrEmpty(pre.Version)) throw new SwitchException(name + " 分包缺少目标版本。");
            if (String.IsNullOrEmpty(fromVersion))
                throw new SwitchException("无法确定 " + name + " 的增量起点版本，请用 --from-version 指定。");
            PackPatchInfo patch = pre.FindPatch(fromVersion);
            if (patch == null)
                throw new SwitchException("官方没有提供 " + fromVersion + " → " + pre.Version + " 的 " + name + " 增量补丁。");

            bool official = String.IsNullOrEmpty(cacheRoot);
            string cacheDir = official
                ? Path.GetFullPath(Path.Combine(ResourcePackPlanner.OfficialPredownloadRoot(clientDir), name, pre.Version))
                : Path.GetFullPath(Path.Combine(cacheRoot, Regions.Key(region), name));

            ApplyPackPlan plan = new ApplyPackPlan();
            plan.Name = name;
            plan.Version = pre.Version;
            plan.FromVersion = fromVersion;
            plan.ClientDir = Path.GetFullPath(clientDir);
            plan.CacheDir = cacheDir;
            plan.StagingDir = Path.Combine(cacheDir, "wuwa-switch-staging");
            plan.CdnUrl = index.CdnUrl;
            plan.PatchBaseUrl = index.CdnUrl + (patch.BaseUrl ?? "").TrimStart('/');
            plan.HpatchzPath = hpatchzPath ?? "";
            PackInfo live = index.Pack(name);
            plan.OfficialOpen = live != null && String.Equals(live.Version, pre.Version, StringComparison.OrdinalIgnoreCase);

            // Prefer the manifest the official launcher already cached locally; fall back to
            // the CDN copy and verify it against patchConfig.indexFileMd5 before trusting it.
            string localManifest = Path.Combine(cacheDir, "gameResources.json");
            string json = null;
            if (File.Exists(localManifest))
            {
                try
                {
                    byte[] cached = File.ReadAllBytes(localManifest);
                    if (String.IsNullOrEmpty(patch.IndexFileMd5) ||
                        String.Equals(ResourceHash.Md5Hex(cached), patch.IndexFileMd5, StringComparison.OrdinalIgnoreCase))
                        json = Encoding.UTF8.GetString(cached);
                }
                catch { }
            }
            if (json == null)
            {
                string url = index.CdnUrl + (patch.IndexFile ?? "").TrimStart('/');
                byte[] bytes = fetchBytes != null ? fetchBytes(url) : HttpResource.GetBytes(url);
                if (bytes == null || bytes.Length == 0) throw new SwitchException("增量清单为空：" + url);
                if (!String.IsNullOrEmpty(patch.IndexFileMd5) &&
                    !String.Equals(ResourceHash.Md5Hex(bytes), patch.IndexFileMd5, StringComparison.OrdinalIgnoreCase))
                    throw new SwitchException("增量清单 MD5 与官方 index 不一致：" + url);
                json = Encoding.UTF8.GetString(bytes);
            }
            plan.Manifest = ApplyManifest.Parse(json);
            plan.Groups = plan.Manifest.Groups;
            FillApplyPlan(plan);
            return plan;
        }

        /// <summary>
        /// Builds an apply plan purely from a predownload cache already on disk. This is used
        /// when the official index no longer carries a predownload section (maintenance is
        /// over) but the local launcherDownload cache still holds the full update payload.
        /// Returns null when this pack has no usable local predownload content.
        /// </summary>
        public static ApplyPackPlan BuildLocalPack(string clientDir, string name, string version,
            string fromVersion, string hpatchzPath)
        {
            name = (name ?? "").Trim().ToLowerInvariant();
            version = (version ?? "").Trim();
            if (String.IsNullOrEmpty(name) || String.IsNullOrEmpty(version)) return null;
            string cacheDir = Path.GetFullPath(Path.Combine(
                ResourcePackPlanner.OfficialPredownloadRoot(clientDir), name, version));
            string manifestPath = Path.Combine(cacheDir, "gameResources.json");
            if (!File.Exists(manifestPath)) return null;
            ApplyPackPlan plan = new ApplyPackPlan();
            plan.Name = name;
            plan.Version = version;
            plan.FromVersion = fromVersion ?? "";
            plan.ClientDir = Path.GetFullPath(clientDir);
            plan.CacheDir = cacheDir;
            plan.StagingDir = Path.Combine(cacheDir, "wuwa-switch-staging");
            plan.HpatchzPath = hpatchzPath ?? "";
            plan.OfficialOpen = true; // only called once the official live version matches
            try { plan.Manifest = ApplyManifest.Parse(File.ReadAllText(manifestPath, Encoding.UTF8)); }
            catch { return null; }
            plan.Groups = plan.Manifest.Groups;
            RecoverCachedUrls(plan);
            FillApplyPlan(plan);
            return plan;
        }

        /// <summary>Best-effort recovery of CDN base URLs from the cached plan for fallback downloads.</summary>
        private static void RecoverCachedUrls(ApplyPackPlan plan)
        {
            try
            {
                string file = Path.Combine(plan.CacheDir, "wuwa-switch-plan.json");
                if (!File.Exists(file)) return;
                IDictionary<string, object> root = JsonCodec.Object(
                    JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "预下载计划");
                plan.CdnUrl = JsonCodec.Str(root, "cdnUrl");
                object files;
                if (root.TryGetValue("files", out files))
                {
                    foreach (object item in files as IEnumerable<object> ?? new object[0])
                    {
                        IDictionary<string, object> entry = item as IDictionary<string, object>;
                        if (entry == null) continue;
                        string url = JsonCodec.Str(entry, "url");
                        string dest = JsonCodec.Str(entry, "dest").Replace('\\', '/');
                        if (!String.IsNullOrEmpty(url) && !String.IsNullOrEmpty(dest) &&
                            url.EndsWith(dest, StringComparison.OrdinalIgnoreCase))
                        {
                            plan.PatchBaseUrl = url.Substring(0, url.Length - dest.Length);
                            break;
                        }
                    }
                }
            }
            catch { }
            if (String.IsNullOrEmpty(plan.PatchBaseUrl)) plan.PatchBaseUrl = plan.CdnUrl;
        }

        /// <summary>Verifies every cached resource/diff against the manifest before applying.</summary>
        private static void FillApplyPlan(ApplyPackPlan plan)
        {
            HashSet<string> fullDests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ApplyFileEntry file in plan.Manifest.Resources)
            {
                if (file.IsDiff) continue;
                fullDests.Add(file.Dest);
                plan.FullFiles.Add(file);
                plan.TotalBytes += file.Size;
                string local = plan.CachePath(file);
                if (!File.Exists(local)) { plan.Missing.Add(file.Dest + "（缺失）"); continue; }
                if (new FileInfo(local).Length != file.Size) { plan.Missing.Add(file.Dest + "（大小不符）"); continue; }
                try
                {
                    if (!String.Equals(ResourceHash.Md5File(local), file.Md5, StringComparison.OrdinalIgnoreCase))
                        plan.Missing.Add(file.Dest + "（MD5 不符）");
                }
                catch { plan.Missing.Add(file.Dest + "（无法校验）"); }
            }
            // A .krpdiff is also a downloaded resource entry; verify it too.
            foreach (ApplyGroup group in plan.Groups)
            {
                ApplyFileEntry diff = plan.Manifest.Resources.FirstOrDefault(x => String.Equals(x.Dest, group.Diff, StringComparison.OrdinalIgnoreCase));
                if (diff == null) { plan.Missing.Add(group.Diff + "（清单缺差分条目）"); continue; }
                string local = plan.CachePath(diff);
                if (!File.Exists(local)) plan.Missing.Add(group.Diff + "（缺失）");
                else if (new FileInfo(local).Length != diff.Size) plan.Missing.Add(group.Diff + "（大小不符）");
                else
                {
                    try
                    {
                        if (!String.Equals(ResourceHash.Md5File(local), diff.Md5, StringComparison.OrdinalIgnoreCase))
                            plan.Missing.Add(group.Diff + "（MD5 不符）");
                    }
                    catch { plan.Missing.Add(group.Diff + "（无法校验）"); }
                }
                // Official logic: a complete file wins over a patch output for the same dest.
                group.DstFiles.RemoveAll(x => fullDests.Contains(x.Dest));
            }
            if (plan.Groups.Count > 0 && String.IsNullOrEmpty(plan.HpatchzPath))
                plan.Warning = "未找到官方 hpatchz.exe，差分组将回退为下载完整文件。";
            else if (!plan.OfficialOpen)
                plan.Warning = "官方正式版本尚未切到 " + plan.Version + "，请在维护结束后再应用。";
        }
    }

    public sealed class ApplyPackResult
    {
        public int PatchedGroups;
        public int FallbackFiles;
        public int Migrated;
        public int Deleted;
        public int Failed;
        public List<string> Errors = new List<string>();
    }

    /// <summary>Result of removing the downloaded predownload cache after a successful apply.</summary>
    public sealed class CacheCleanupResult
    {
        public int DeletedFiles;
        public long FreedBytes;
        public int FailedFiles;
        public List<string> Errors = new List<string>();
    }

    /// <summary>
    /// Applies a downloaded predownload pack to the live game folder. Every output is
    /// verified against the official size/MD5 before it replaces a game file; group
    /// patches use the launcher's own hpatchz.exe and fall back to full-file downloads.
    /// </summary>
    public static class IncrementalApplier
    {
        private static readonly HashSet<string> BlockedProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Client-Win64-Shipping", "Wuthering Waves", "launcher", "KRLauncher", "KRLauncherUpdater",
            "KRInstallExternal", "WuWaSwitch", "WuWaCli"
        };

        /// <summary>Game/launcher processes that would conflict with an in-place update.</summary>
        public static List<string> BlockingProcesses()
        {
            List<string> found = new List<string>();
            try
            {
                int self = Process.GetCurrentProcess().Id;
                foreach (Process process in Process.GetProcesses())
                {
                    if (process.Id == self) continue;
                    string name = process.ProcessName;
                    if (BlockedProcesses.Contains(name) || name.IndexOf("Kuro", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("launcher", StringComparison.OrdinalIgnoreCase) >= 0)
                        if (!found.Contains(name)) found.Add(name);
                }
            }
            catch { }
            return found;
        }

        public static ApplyPackResult Apply(ApplyPackPlan plan, bool dryRun, Action<string> log)
        {
            return Apply(plan, dryRun, log, null);
        }

        /// <summary>
        /// Applies the pack. progress(doneWork, totalWork, doneSteps, totalSteps) reports
        /// aggregate work (migration copies are reported while streaming).
        /// </summary>
        public static ApplyPackResult Apply(ApplyPackPlan plan, bool dryRun, Action<string> log,
            Action<long, long, int, int> progress)
        {
            return Apply(plan, dryRun, log, progress, true);
        }

        /// <summary>
        /// Applies the pack. When registerVersion is false the bundle version is left
        /// untouched so a multi-pack update can register the new version only after every
        /// pack has been applied (a partial update must not look like a finished one).
        /// </summary>
        public static ApplyPackResult Apply(ApplyPackPlan plan, bool dryRun, Action<string> log,
            Action<long, long, int, int> progress, bool registerVersion)
        {
            ApplyPackResult result = new ApplyPackResult();
            if (dryRun)
            {
                if (log != null)
                {
                    log("  [dry-run] " + plan.Name + " " + plan.FromVersion + " → " + plan.Version +
                        "；完整文件 " + plan.FullFiles.Count + "，差分组 " + plan.Groups.Count +
                        "，待删 " + plan.Manifest.DeleteFiles.Count + "，共 " + ResourcePackDownloader.FormatBytes(plan.TotalBytes));
                    foreach (string missing in plan.Missing.Take(8)) log("    缓存未就绪: " + missing);
                }
                return result;
            }
            if (plan.Missing.Count > 0)
                throw new SwitchException("预下载缓存未通过校验（" + plan.Missing.Count + " 项），请先完成预下载：" + plan.Missing[0]);

            Dictionary<string, object> state = ReadState(plan);
            HashSet<string> doneGroups = StringSet(state, "completedGroups");
            HashSet<string> doneDests = StringSet(state, "completedDests");
            Directory.CreateDirectory(Path.Combine(plan.StagingDir, "files"));

            List<ApplyFileEntry> targets = plan.MigrationTargets();
            long totalWork = plan.ApplyWorkBytes();
            int totalSteps = plan.Groups.Count + targets.Count;
            long doneWork = 0;
            int doneSteps = 0;
            foreach (ApplyGroup group in plan.Groups)
            {
                if (!doneGroups.Contains(group.Diff)) continue;
                doneWork += GroupWorkBytes(group);
                doneSteps++;
            }
            foreach (ApplyFileEntry file in targets)
            {
                if (!doneDests.Contains(file.Dest)) continue;
                doneWork += file.Size;
                doneSteps++;
            }
            if (doneWork > totalWork) doneWork = totalWork;
            if (doneSteps > totalSteps) doneSteps = totalSteps;

            Action<long, int> emit = delegate(long work, int steps)
            {
                if (progress == null) return;
                long w = Math.Min(totalWork, Math.Max(0L, work));
                int s = Math.Min(totalSteps, Math.Max(0, steps));
                try { progress(w, totalWork, s, totalSteps); } catch { }
            };
            emit(doneWork, doneSteps);

            foreach (ApplyGroup group in plan.Groups)
            {
                if (doneGroups.Contains(group.Diff)) continue;
                if (log != null) log("  应用差分组 " + group.Diff + "（" + group.DstFiles.Count + " 个输出）");
                long groupBase = doneWork;
                long groupWork = GroupWorkBytes(group);
                Action<long> groupPartial = null;
                if (progress != null)
                    groupPartial = delegate(long value)
                    {
                        emit(groupBase + Math.Min(groupWork, Math.Max(0L, value)), doneSteps);
                    };
                bool patched = false;
                if (!String.IsNullOrEmpty(plan.HpatchzPath) && File.Exists(plan.HpatchzPath))
                    patched = TryPatchGroup(plan, group, log, groupPartial);
                if (!patched)
                {
                    long srcBytes = 0, dstBytes = 0;
                    foreach (ApplyFileEntry src in group.SrcFiles) srcBytes += src.Size;
                    foreach (ApplyFileEntry dst in group.DstFiles) dstBytes += dst.Size;
                    long handled = 0;
                    foreach (ApplyFileEntry file in group.DstFiles)
                    {
                        string output = plan.OutputDir(file.Dest);
                        if (FileMatches(output, file))
                        {
                            handled += file.Size;
                            if (groupPartial != null) groupPartial(srcBytes + Math.Min(dstBytes, handled));
                            continue;
                        }
                        long fileBase = handled;
                        Action<long, long> fallbackProgress = null;
                        if (groupPartial != null)
                            fallbackProgress = delegate(long doneBytes, long fileTotal)
                            {
                                groupPartial(srcBytes + Math.Min(dstBytes, fileBase + doneBytes));
                            };
                        if (DownloadFull(plan, file, output, log, fallbackProgress))
                        {
                            result.FallbackFiles++;
                            handled += file.Size;
                            if (groupPartial != null) groupPartial(srcBytes + Math.Min(dstBytes, handled));
                        }
                        else { result.Failed++; result.Errors.Add(file.Dest + "：完整文件下载失败"); }
                    }
                }
                // Every output must exist and match the official MD5 before committing the group.
                bool groupOk = true;
                foreach (ApplyFileEntry file in group.DstFiles)
                    if (!FileMatches(plan.OutputDir(file.Dest), file)) { groupOk = false; result.Errors.Add(file.Dest + "：输出校验失败"); }
                if (!groupOk) { result.Failed++; SaveState(plan, doneGroups, doneDests); return result; }
                doneGroups.Add(group.Diff);
                SaveState(plan, doneGroups, doneDests);
                doneWork = Math.Min(totalWork, groupBase + groupWork);
                doneSteps++;
                emit(doneWork, doneSteps);
            }

            // Stage -> game folder. Full files stay in the predownload cache (a second
            // copy is not needed); patch outputs come from the staging directory.
            HashSet<string> groupOutputDests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ApplyGroup group in plan.Groups)
                foreach (ApplyFileEntry file in group.DstFiles)
                    groupOutputDests.Add(file.Dest);

            int pendingStateSaves = 0;
            DateTime lastStateSaveUtc = DateTime.MinValue;
            foreach (ApplyFileEntry file in targets)
            {
                if (doneDests.Contains(file.Dest)) continue;
                string staged = plan.OutputDir(file.Dest);
                string source = groupOutputDests.Contains(file.Dest) ? staged : plan.CachePath(file);
                if (!File.Exists(source))
                {
                    result.Failed++;
                    result.Errors.Add(file.Dest + "：迁移前校验失败");
                    continue;
                }
                long targetBase = doneWork;
                Action<long> copyProgress = null;
                if (progress != null)
                    copyProgress = delegate(long copied)
                    {
                        emit(targetBase + Math.Min(file.Size, Math.Max(0L, copied)), doneSteps);
                    };
                try
                {
                    // Copy + MD5 in one pass; the temp file is verified before it replaces the game file.
                    CommitFile(plan, source, file, copyProgress);
                    result.Migrated++;
                    doneDests.Add(file.Dest);
                    doneWork = Math.Min(totalWork, targetBase + file.Size);
                    doneSteps++;
                    emit(doneWork, doneSteps);
                    pendingStateSaves++;
                    DateTime saveNow = DateTime.UtcNow;
                    if (pendingStateSaves >= 20 ||
                        (lastStateSaveUtc != DateTime.MinValue && (saveNow - lastStateSaveUtc).TotalSeconds >= 2.0))
                    {
                        SaveState(plan, doneGroups, doneDests);
                        pendingStateSaves = 0;
                        lastStateSaveUtc = saveNow;
                    }
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    result.Errors.Add(file.Dest + "：" + ex.Message);
                }
            }
            SaveState(plan, doneGroups, doneDests);
            if (result.Failed > 0) return result;

            foreach (string dest in plan.Manifest.DeleteFiles)
            {
                try
                {
                    string path = plan.GamePath(dest);
                    if (File.Exists(path)) { File.Delete(path); result.Deleted++; }
                }
                catch (Exception ex) { result.Errors.Add("删除 " + dest + "：" + ex.Message); }
            }
            if (registerVersion)
            {
                try { RegisterVersion(plan); }
                catch (Exception ex) { result.Errors.Add("登记版本失败：" + ex.Message); result.Failed++; }
            }
            try
            {
                Dictionary<string, object> done = new Dictionary<string, object>();
                done["schema"] = "wuwa-switch-apply";
                done["pack"] = plan.Name;
                done["version"] = plan.Version;
                done["fromVersion"] = plan.FromVersion;
                done["migrated"] = result.Migrated;
                done["deleted"] = result.Deleted;
                done["finishedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
                File.WriteAllText(plan.DonePath, JsonCodec.Stringify(done), new UTF8Encoding(false));
            }
            catch { }
            return result;
        }

        /// <summary>
        /// Removes the predownload cache directory consumed by a finished update: downloaded
        /// .krpdiff/full files, manifests, state markers and the staged patch outputs. Only
        /// called after every pack applied successfully; partial updates keep the cache so a
        /// retry can resume. Refuses to touch the game directory or any unmarked folder.
        /// </summary>
        public static CacheCleanupResult CleanupDownloadedCache(ApplyPackPlan plan, Action<string> log)
        {
            CacheCleanupResult result = new CacheCleanupResult();
            if (plan == null) return result;
            try
            {
                if (String.IsNullOrEmpty(plan.ClientDir) || String.IsNullOrEmpty(plan.CacheDir)) return result;
                string clientDir = Path.GetFullPath(plan.ClientDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string cacheDir = Path.GetFullPath(plan.CacheDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string volumeRoot = Path.GetPathRoot(cacheDir);
                if (String.IsNullOrEmpty(cacheDir) || String.Equals(cacheDir, volumeRoot, StringComparison.OrdinalIgnoreCase))
                    return result;
                // Never allow a malformed plan to delete the game directory or one of its parents.
                if (String.Equals(cacheDir, clientDir, StringComparison.OrdinalIgnoreCase) ||
                    clientDir.StartsWith(cacheDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return result;
                if (!Directory.Exists(cacheDir)) return result;
                // Only directories that look like a pack cache (official gameResources.json or
                // one of our own plan/apply markers) are eligible; arbitrary folders are skipped.
                bool looksLikeCache =
                    File.Exists(Path.Combine(cacheDir, "gameResources.json")) ||
                    File.Exists(Path.Combine(cacheDir, "wuwa-switch-plan.json")) ||
                    File.Exists(Path.Combine(cacheDir, "wuwa-switch-complete.json")) ||
                    File.Exists(Path.Combine(cacheDir, "wuwa-switch-apply-state.json")) ||
                    File.Exists(Path.Combine(cacheDir, "wuwa-switch-apply.json"));
                if (!looksLikeCache) return result;

                if (log != null) log("  清理已下载的缓存：" + cacheDir);
                DeleteTree(cacheDir, result);
                try
                {
                    if (Directory.Exists(cacheDir) && Directory.GetFileSystemEntries(cacheDir).Length == 0)
                        Directory.Delete(cacheDir, false);
                }
                catch { }
                // Drop the now-empty <pack> folder, but keep the launcherDownload root itself.
                try
                {
                    string packDir = Path.GetDirectoryName(cacheDir);
                    if (!String.IsNullOrEmpty(packDir) && Directory.Exists(packDir) &&
                        Directory.GetFileSystemEntries(packDir).Length == 0)
                        Directory.Delete(packDir, false);
                }
                catch { }
                return result;
            }
            catch (Exception ex)
            {
                result.FailedFiles++;
                result.Errors.Add(ex.Message);
                return result;
            }
        }

        private static void DeleteTree(string dir, CacheCleanupResult result)
        {
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch (Exception ex)
            {
                result.FailedFiles++;
                result.Errors.Add(dir + "：" + ex.Message);
                return;
            }
            foreach (string file in files)
            {
                try
                {
                    long size = 0;
                    try { size = new FileInfo(file).Length; } catch { }
                    FileAttributes attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                    File.Delete(file);
                    result.DeletedFiles++;
                    result.FreedBytes += size;
                }
                catch (Exception ex)
                {
                    result.FailedFiles++;
                    result.Errors.Add(file + "：" + ex.Message);
                }
            }
            string[] dirs;
            try { dirs = Directory.GetDirectories(dir); }
            catch (Exception ex)
            {
                result.FailedFiles++;
                result.Errors.Add(dir + "：" + ex.Message);
                return;
            }
            foreach (string sub in dirs)
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(sub);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        // Remove only the link itself, never recurse into its target.
                        Directory.Delete(sub, false);
                        continue;
                    }
                    DeleteTree(sub, result);
                    if (Directory.Exists(sub) && Directory.GetFileSystemEntries(sub).Length == 0)
                        Directory.Delete(sub, false);
                }
                catch (Exception ex)
                {
                    result.FailedFiles++;
                    result.Errors.Add(sub + "：" + ex.Message);
                }
            }
        }

        private static long GroupWorkBytes(ApplyGroup group)
        {
            long bytes = 0;
            foreach (ApplyFileEntry src in group.SrcFiles) bytes += src.Size;
            foreach (ApplyFileEntry dst in group.DstFiles) bytes += dst.Size;
            return bytes;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        private static void LinkOrCopy(string source, string dest)
        {
            if (File.Exists(dest)) File.Delete(dest);
            try
            {
                if (CreateHardLink(dest, source, IntPtr.Zero)) return;
            }
            catch { }
            File.Copy(source, dest, true);
        }

        private static bool TryPatchGroup(ApplyPackPlan plan, ApplyGroup group, Action<string> log, Action<long> progress)
        {
            string oldDir = Path.Combine(plan.StagingDir, "olddir");
            string outDir = Path.Combine(plan.StagingDir, "outdir");
            long srcBytes = 0, dstBytes = 0;
            foreach (ApplyFileEntry src in group.SrcFiles) srcBytes += src.Size;
            foreach (ApplyFileEntry dst in group.DstFiles) dstBytes += dst.Size;
            long groupWork = srcBytes + dstBytes;
            Action<long> reportProduced = null;
            if (progress != null)
                reportProduced = delegate(long produced)
                {
                    long value = srcBytes + Math.Min(dstBytes, Math.Max(0L, produced));
                    progress(Math.Min(groupWork, value));
                };
            int monitorStop = 0;
            Thread monitor = null;
            try
            {
                if (Directory.Exists(oldDir)) Directory.Delete(oldDir, true);
                if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
                Directory.CreateDirectory(oldDir);
                Directory.CreateDirectory(outDir);
                foreach (ApplyFileEntry src in group.SrcFiles)
                {
                    string live = plan.GamePath(src.Dest);
                    if (!File.Exists(live) || new FileInfo(live).Length != src.Size)
                    {
                        if (log != null) log("    源文件缺失或大小不符，跳过差分：" + src.Dest);
                        return false;
                    }
                    string copy = Path.Combine(oldDir, src.Dest.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy));
                    // hpatchz only reads the inputs, so a hard link avoids copying multi-GB paks.
                    LinkOrCopy(live, copy);
                }
                if (reportProduced != null) reportProduced(0);
                string diffPath = plan.CachePath(new ApplyFileEntry { Dest = group.Diff });
                if (!File.Exists(diffPath)) return false;
                if (progress != null)
                {
                    monitor = new Thread(delegate()
                    {
                        while (Interlocked.CompareExchange(ref monitorStop, 0, 0) == 0)
                        {
                            long produced = 0;
                            try
                            {
                                if (Directory.Exists(outDir))
                                    foreach (string file in Directory.GetFiles(outDir, "*", SearchOption.AllDirectories))
                                    {
                                        try { produced += new FileInfo(file).Length; } catch { }
                                    }
                            }
                            catch { }
                            reportProduced(produced);
                            Thread.Sleep(260);
                        }
                    });
                    monitor.IsBackground = true;
                    monitor.Start();
                }
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = plan.HpatchzPath;
                psi.Arguments = "-f \"" + oldDir.TrimEnd(Path.DirectorySeparatorChar) + "/\" \"" + diffPath + "\" \"" +
                    outDir.TrimEnd(Path.DirectorySeparatorChar) + "/\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process proc = Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(60 * 60 * 1000)) { try { proc.Kill(); } catch { } return false; }
                    if (proc.ExitCode != 0)
                    {
                        if (log != null) log("    hpatchz 失败(" + proc.ExitCode + ")：" + (stderr + " " + stdout).Trim());
                        return false;
                    }
                }
                Interlocked.Exchange(ref monitorStop, 1);
                if (monitor != null) { try { monitor.Join(900); } catch { } monitor = null; }
                foreach (ApplyFileEntry file in group.DstFiles)
                {
                    string produced = Path.Combine(outDir, file.Dest.Replace('/', Path.DirectorySeparatorChar));
                    if (!FileMatches(produced, file)) return false;
                    string staged = plan.OutputDir(file.Dest);
                    Directory.CreateDirectory(Path.GetDirectoryName(staged));
                    if (File.Exists(staged)) File.Delete(staged);
                    File.Move(produced, staged);
                }
                if (progress != null) progress(groupWork);
                return true;
            }
            catch (Exception ex)
            {
                if (log != null) log("    差分应用异常：" + ex.Message);
                return false;
            }
            finally
            {
                Interlocked.Exchange(ref monitorStop, 1);
                if (monitor != null) { try { monitor.Join(900); } catch { } }
                try { if (Directory.Exists(oldDir)) Directory.Delete(oldDir, true); } catch { }
                try { if (Directory.Exists(outDir)) Directory.Delete(outDir, true); } catch { }
            }
        }

        private static bool DownloadFull(ApplyPackPlan plan, ApplyFileEntry file, string output, Action<string> log,
            Action<long, long> progress)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                if (log != null) log("    回退下载完整文件 " + file.Dest);
                HttpResource.DownloadFile(plan.ResourceUrl(file), output, file.Size, file.Md5, progress);
                return FileMatches(output, file);
            }
            catch (Exception ex)
            {
                if (log != null) log("    回退下载失败：" + ex.Message);
                try { if (File.Exists(output + ".temp")) File.Delete(output + ".temp"); } catch { }
                return false;
            }
        }

        private static void CommitFile(ApplyPackPlan plan, string source, ApplyFileEntry file, Action<long> progress)
        {
            string target = plan.GamePath(file.Dest);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string temp = target + ".wuwa-apply.tmp";
            if (File.Exists(temp)) File.Delete(temp);
            long copied = 0;
            bool verified = false;
            string actualHash = "";
            try
            {
                const int bufferSize = 1048576;
                byte[] buffer = new byte[bufferSize];
                long nextReport = 4L * 1024 * 1024;
                using (MD5 md5 = MD5.Create())
                using (FileStream input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan))
                using (FileStream dst = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, FileOptions.SequentialScan))
                {
                    int read;
                    while ((read = input.Read(buffer, 0, bufferSize)) > 0)
                    {
                        dst.Write(buffer, 0, read);
                        md5.TransformBlock(buffer, 0, read, null, 0);
                        copied += read;
                        if (progress != null && copied >= nextReport)
                        {
                            nextReport += 4L * 1024 * 1024;
                            progress(copied);
                        }
                    }
                    md5.TransformFinalBlock(new byte[0], 0, 0);
                    actualHash = ToHex(md5.Hash);
                    verified = copied == file.Size &&
                        String.Equals(actualHash, file.Md5, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
            if (!verified)
            {
                try { File.Delete(temp); } catch { }
                throw new SwitchException("临时文件校验失败：" + file.Dest);
            }
            if (File.Exists(target))
            {
                try { File.Replace(temp, target, null); }
                catch { File.Delete(target); File.Move(temp, target); }
            }
            else File.Move(temp, target);
        }

        private static string ToHex(byte[] hash)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static bool FileMatches(string path, ApplyFileEntry file)
        {
            if (!File.Exists(path)) return false;
            try
            {
                if (new FileInfo(path).Length != file.Size) return false;
                return String.Equals(ResourceHash.Md5File(path), file.Md5, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void RegisterVersion(ApplyPackPlan plan)
        {
            RegisterBundleVersion(plan.ClientDir, plan.Name, plan.Version);
        }

        /// <summary>Registers a freshly installed official version in launcherDownloadConfig.json.</summary>
        public static void RegisterBundleVersion(string clientDir, string packName, string version)
        {
            string file = Path.Combine(clientDir, "launcherDownloadConfig.json");
            if (!File.Exists(file)) return;
            string json = File.ReadAllText(file, Encoding.UTF8);
            IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(json), "本地下载配置");
            object bundles;
            if (!root.TryGetValue("bundles", out bundles)) return;
            IDictionary<string, object> dict = bundles as IDictionary<string, object>;
            if (dict == null) return;
            foreach (KeyValuePair<string, object> pair in dict)
            {
                IDictionary<string, object> bundle = pair.Value as IDictionary<string, object>;
                if (bundle == null) continue;
                object packs;
                if (!bundle.TryGetValue("resourcePacks", out packs)) continue;
                bool contains = false;
                foreach (object item in packs as IEnumerable<object> ?? new object[0])
                    if (String.Equals(item as string, packName, StringComparison.OrdinalIgnoreCase)) contains = true;
                if (contains) bundle["version"] = version;
            }
            string temp = file + ".wuwa-apply.tmp";
            File.WriteAllText(temp, JsonCodec.Stringify(root), new UTF8Encoding(false));
            File.Copy(temp, file, true);
            File.Delete(temp);
        }

        private static Dictionary<string, object> ReadState(ApplyPackPlan plan)
        {
            try
            {
                if (File.Exists(plan.StatePath))
                {
                    IDictionary<string, object> obj = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(plan.StatePath, Encoding.UTF8)), "应用状态");
                    Dictionary<string, object> state = new Dictionary<string, object>(obj);
                    if (String.Equals(JsonCodec.Str(state, "version"), plan.Version, StringComparison.OrdinalIgnoreCase)) return state;
                }
            }
            catch { }
            return new Dictionary<string, object>();
        }

        private static HashSet<string> StringSet(Dictionary<string, object> state, string key)
        {
            HashSet<string> result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object value;
            if (!state.TryGetValue(key, out value)) return result;
            foreach (object item in value as IEnumerable<object> ?? new object[0])
            {
                string s = item as string;
                if (!String.IsNullOrEmpty(s)) result.Add(s);
            }
            return result;
        }

        private static void SaveState(ApplyPackPlan plan, HashSet<string> groups, HashSet<string> dests)
        {
            try
            {
                Dictionary<string, object> state = new Dictionary<string, object>();
                state["schema"] = "wuwa-switch-apply-state";
                state["pack"] = plan.Name;
                state["version"] = plan.Version;
                state["fromVersion"] = plan.FromVersion;
                state["completedGroups"] = groups.ToList();
                state["completedDests"] = dests.ToList();
                state["updatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
                string temp = plan.StatePath + ".tmp";
                File.WriteAllText(temp, JsonCodec.Stringify(state), new UTF8Encoding(false));
                if (File.Exists(plan.StatePath)) File.Delete(plan.StatePath);
                File.Move(temp, plan.StatePath);
            }
            catch { }
        }
    }
}
