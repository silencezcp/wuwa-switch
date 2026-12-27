using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace WuWaSwitch
{
    /// <summary>Official launcher channel config decoded from Assets/KRApp.conf (base64 + XOR 0x63).</summary>
    public sealed class OfficialChannel
    {
        public string AppId = "";
        public string GameId = "";
        public string ServerCode = "";
        public string AppKey = "";
        public string ConfigUrl = "";
        public string BackupConfigUrl = "";
        public string SourcePath = "";
    }

    public static class OfficialChannelReader
    {
        public static byte[] DecodeKrApp(byte[] raw)
        {
            if (raw == null) throw new SwitchException("KRApp.conf 内容为空。");
            string text = Encoding.ASCII.GetString(raw).Trim();
            text = text.Replace("\r", "").Replace("\n", "").Replace(" ", "");
            int pad = text.Length % 4;
            if (pad != 0) text += new string('=', 4 - pad);
            byte[] decoded;
            try { decoded = Convert.FromBase64String(text); }
            catch (Exception ex) { throw new SwitchException("KRApp.conf 不是合法的 base64：" + ex.Message); }
            for (int i = 0; i < decoded.Length; i++) decoded[i] = (byte)(decoded[i] ^ 0x63);
            return decoded;
        }

        public static OfficialChannel Read(string launcherDir, string appId)
        {
            if (String.IsNullOrWhiteSpace(launcherDir) || !Directory.Exists(launcherDir))
                throw new SwitchException("找不到启动器目录：" + launcherDir);
            List<string> files = new List<string>();
            try
            {
                foreach (string versionDir in Directory.GetDirectories(launcherDir).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    string candidate = Path.Combine(versionDir, "Assets", "KRApp.conf");
                    if (File.Exists(candidate)) files.Add(candidate);
                }
            }
            catch (Exception ex) { throw new SwitchException("无法扫描启动器配置：" + ex.Message); }
            if (files.Count == 0) throw new SwitchException("启动器目录中没有找到 KRApp.conf：" + launcherDir);
            foreach (string file in files)
            {
                try
                {
                    string json = Encoding.UTF8.GetString(DecodeKrApp(File.ReadAllBytes(file)));
                    IDictionary<string, object> root = AsDict(JsonCodec.Parse(json));
                    if (root == null) continue;
                    object games;
                    if (!root.TryGetValue("games", out games)) continue;
                    foreach (object item in AsArray(games))
                    {
                        IDictionary<string, object> game = AsDict(item);
                        if (game == null) continue;
                        if (!String.Equals(JsonCodec.Str(game, "resId"), appId, StringComparison.OrdinalIgnoreCase)) continue;
                        OfficialChannel channel = new OfficialChannel();
                        channel.AppId = appId;
                        channel.GameId = JsonCodec.Str(game, "gameId");
                        channel.ServerCode = JsonCodec.Str(game, "serverCode");
                        channel.AppKey = JsonCodec.Str(game, "appKey");
                        channel.ConfigUrl = JsonCodec.Str(game, "configUrl");
                        channel.BackupConfigUrl = JsonCodec.Str(game, "backUpConfigUrl");
                        channel.SourcePath = file;
                        if (!String.IsNullOrEmpty(channel.ConfigUrl)) return channel;
                    }
                }
                catch { }
            }
            throw new SwitchException("KRApp.conf 中没有找到 AppID " + appId + " 对应的官方 index 地址。");
        }

        private static IDictionary<string, object> AsDict(object value)
        {
            return value as IDictionary<string, object>;
        }

        private static IEnumerable<object> AsArray(object value)
        {
            if (value == null) return new object[0];
            try { return JsonCodec.Array(value, "配置数组"); }
            catch { return new object[0]; }
        }
    }

    public sealed class PackPatchInfo
    {
        public string Version = "";
        public string IndexFile = "";
        public string IndexFileMd5 = "";
        public string BaseUrl = "";
        public long Size;
        public long UnCompressSize;
    }

    public sealed class PackInfo
    {
        public string Name = "";
        public string Version = "";
        public string IndexFile = "";
        public string IndexFileMd5 = "";
        public string BaseUrl = "";
        public long Size;
        public long UnCompressSize;
        public string PatchType = "";
        public List<PackPatchInfo> Patches = new List<PackPatchInfo>();

        public PackPatchInfo FindPatch(string fromVersion)
        {
            foreach (PackPatchInfo patch in Patches)
                if (String.Equals(patch.Version, fromVersion, StringComparison.OrdinalIgnoreCase)) return patch;
            return null;
        }
    }

    public sealed class OfficialIndex
    {
        public string ConfigUrl = "";
        public string CdnUrl = "";
        public Dictionary<string, PackInfo> Packs = new Dictionary<string, PackInfo>(StringComparer.OrdinalIgnoreCase);
        public List<string> Bundles = new List<string>();
        public bool PredownloadSwitch;
        public Dictionary<string, PackInfo> PredownloadPacks = new Dictionary<string, PackInfo>(StringComparer.OrdinalIgnoreCase);
        public string PredownloadSource = "";
        public string BackgroundFunctionCode = "";

        public PackInfo Pack(string name)
        {
            PackInfo value;
            return Packs.TryGetValue(name, out value) ? value : null;
        }

        public bool HasPredownload { get { return PredownloadSwitch && PredownloadPacks.Count > 0; } }

        public static OfficialIndex Parse(string json, string configUrl)
        {
            OfficialIndex index = new OfficialIndex();
            index.ConfigUrl = configUrl;
            IDictionary<string, object> root;
            try { root = JsonCodec.Object(JsonCodec.Parse(json), "官方 index"); }
            catch (Exception ex) { throw new SwitchException("官方 index.json 无法解析：" + ex.Message); }

            object cdnList;
            long bestPriority = Int64.MinValue;
            if (root.TryGetValue("cdnList", out cdnList))
            {
                foreach (object item in AsArray(cdnList))
                {
                    IDictionary<string, object> node = AsDict(item);
                    if (node == null) continue;
                    if (JsonCodec.Int(node, "K1", false) != 1 || JsonCodec.Int(node, "K2", false) != 1) continue;
                    string url = JsonCodec.Str(node, "url");
                    long priority = JsonCodec.Long(node, "P", false);
                    if (String.IsNullOrEmpty(url)) continue;
                    if (priority > bestPriority) { bestPriority = priority; index.CdnUrl = url.TrimEnd('/') + "/"; }
                }
            }
            if (String.IsNullOrEmpty(index.CdnUrl)) throw new SwitchException("官方 index.json 中没有可用的 CDN 节点。");

            object packs;
            if (root.TryGetValue("resourcePacks", out packs)) index.Packs = ParsePacks(packs);
            object bundles;
            if (root.TryGetValue("bundles", out bundles))
            {
                IDictionary<string, object> bundleDict = AsDict(bundles);
                if (bundleDict != null) index.Bundles.AddRange(bundleDict.Keys);
            }
            object config;
            if (root.TryGetValue("config", out config))
            {
                IDictionary<string, object> configDict = AsDict(config);
                if (configDict != null)
                {
                    index.PredownloadSwitch = ParseSwitch(JsonCodec.Str(configDict, "predownloadSwitch"));
                    object functionCode;
                    if (configDict.TryGetValue("functionCode", out functionCode))
                    {
                        IDictionary<string, object> codes = AsDict(functionCode);
                        if (codes != null) index.BackgroundFunctionCode = JsonCodec.Str(codes, "background");
                    }
                }
            }
            else index.PredownloadSwitch = ParseSwitch(JsonCodec.Str(root, "predownloadSwitch"));

            object predownload;
            if (root.TryGetValue("predownload", out predownload))
            {
                IDictionary<string, object> pre = AsDict(predownload);
                if (pre != null)
                {
                    object prePacks;
                    if (pre.TryGetValue("resourcePacks", out prePacks))
                    {
                        index.PredownloadPacks = ParsePacks(prePacks);
                        index.PredownloadSource = "predownload.resourcePacks";
                    }
                    else if (pre.Count > 0 && pre.ContainsKey("version"))
                    {
                        index.PredownloadSource = "predownload";
                    }
                }
            }
            if (index.Packs.Count == 0) throw new SwitchException("官方 index.json 中没有 resourcePacks（可能是冻结的旧版 3.7 结构）。");
            return index;
        }

        private static bool ParseSwitch(string value)
        {
            string v = (value ?? "").Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        private static Dictionary<string, PackInfo> ParsePacks(object value)
        {
            Dictionary<string, PackInfo> result = new Dictionary<string, PackInfo>(StringComparer.OrdinalIgnoreCase);
            IDictionary<string, object> dict = AsDict(value);
            if (dict == null) return result;
            foreach (KeyValuePair<string, object> pair in dict)
            {
                IDictionary<string, object> pack = AsDict(pair.Value);
                if (pack == null) continue;
                PackInfo info = new PackInfo();
                info.Name = pair.Key;
                info.Version = JsonCodec.Str(pack, "version");
                info.IndexFile = JsonCodec.Str(pack, "indexFile");
                info.IndexFileMd5 = JsonCodec.Str(pack, "indexFileMd5");
                info.BaseUrl = JsonCodec.Str(pack, "baseUrl");
                info.Size = JsonCodec.Long(pack, "size", false);
                info.UnCompressSize = JsonCodec.Long(pack, "unCompressSize", false);
                info.PatchType = JsonCodec.Str(pack, "patchType");
                object patches;
                if (pack.TryGetValue("patchConfig", out patches))
                {
                    foreach (object item in AsArray(patches))
                    {
                        IDictionary<string, object> patch = AsDict(item);
                        if (patch == null) continue;
                        PackPatchInfo pi = new PackPatchInfo();
                        pi.Version = JsonCodec.Str(patch, "version");
                        pi.IndexFile = JsonCodec.Str(patch, "indexFile");
                        pi.IndexFileMd5 = JsonCodec.Str(patch, "indexFileMd5");
                        pi.BaseUrl = JsonCodec.Str(patch, "baseUrl");
                        pi.Size = JsonCodec.Long(patch, "size", false);
                        pi.UnCompressSize = JsonCodec.Long(patch, "unCompressSize", false);
                        info.Patches.Add(pi);
                    }
                }
                result[pair.Key] = info;
            }
            return result;
        }

        private static IDictionary<string, object> AsDict(object value) { return value as IDictionary<string, object>; }

        private static IEnumerable<object> AsArray(object value)
        {
            if (value == null) return new object[0];
            try { return JsonCodec.Array(value, "index 数组"); }
            catch { return new object[0]; }
        }
    }

    public sealed class ManifestEntry
    {
        public string Dest = "";
        public string Md5 = "";
        public long Size;
        // Official 4.0 predownload manifests mix full files (fromFolder points at the
        // zip/ directory) with .krpdiff patches (no fromFolder; use the patch baseUrl).
        public string FromFolder = "";
    }

    public sealed class ResourceManifest
    {
        public List<ManifestEntry> Entries = new List<ManifestEntry>();
        public long TotalBytes;

        public static ResourceManifest Parse(string json)
        {
            ResourceManifest manifest = new ResourceManifest();
            IDictionary<string, object> root;
            try { root = JsonCodec.Object(JsonCodec.Parse(json), "资源清单"); }
            catch (Exception ex) { throw new SwitchException("资源清单无法解析：" + ex.Message); }
            object resources;
            if (!root.TryGetValue("resource", out resources)) throw new SwitchException("资源清单缺少 resource 数组。");
            foreach (object item in AsArray(resources))
            {
                IDictionary<string, object> entry = AsDict(item);
                if (entry == null) continue;
                string dest = JsonCodec.Str(entry, "dest");
                string md5 = JsonCodec.Str(entry, "md5");
                string fromFolder = JsonCodec.Str(entry, "fromFolder");
                long size = JsonCodec.Long(entry, "size", false);
                if (String.IsNullOrEmpty(dest) || String.IsNullOrEmpty(md5) || size <= 0) continue;
                manifest.Entries.Add(new ManifestEntry { Dest = dest, Md5 = md5, Size = size, FromFolder = fromFolder });
                manifest.TotalBytes += size;
            }
            return manifest;
        }

        private static IDictionary<string, object> AsDict(object value) { return value as IDictionary<string, object>; }

        private static IEnumerable<object> AsArray(object value)
        {
            if (value == null) return new object[0];
            try { return JsonCodec.Array(value, "清单数组"); }
            catch { return new object[0]; }
        }
    }

    public sealed class DownloadItem
    {
        public ManifestEntry Entry;
        public string Url = "";
        public string LocalPath = "";
        public string Reason = "";
    }

    public sealed class ResourcePlan
    {
        public Region Region;
        public string Tier = "";
        public string Version = "";
        public string FromVersion = "";
        public string RootDir = "";
        public string ClientDir = "";
        public string CdnUrl = "";
        public bool IsPredownload;
        // True when the predownload target is the official launcher's own
        // <game>/launcherDownload/<tier>/<version> layout instead of an isolated cache.
        public bool OfficialLayout;
        public string PatchIndexMd5 = "";
        public List<DownloadItem> Items = new List<DownloadItem>();
        public long TotalBytes;
        public int FileCount;
        public int Existing;
        public int Missing;
        public int SizeMismatch;
        public int Md5Mismatch;
        public string Warning = "";
    }

    public static class ResourceHash
    {
        public static string Md5Hex(byte[] data)
        {
            using (MD5 md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(data);
                StringBuilder sb = new StringBuilder();
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        public static string Md5File(string path)
        {
            using (MD5 md5 = MD5.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = md5.ComputeHash(fs);
                StringBuilder sb = new StringBuilder();
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }

    public static class HttpResource
    {
        // Large files are split into several Range connections so the Akamai/Xbox CDN can
        // fill the whole local link instead of being limited by one TCP stream.
        private const long ParallelThreshold = 4L * 1024 * 1024;
        private const int MaxSegments = 8;
        private const long MinSegmentBytes = 2L * 1024 * 1024;
        private const int BufferSize = 524288;
        private const int SegmentAttempts = 3;

        private sealed class RangeUnsupportedException : Exception { }

        static HttpResource()
        {
            try
            {
                ServicePointManager.DefaultConnectionLimit = 128;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            }
            catch { }
        }

        public static int ParallelSegments(long expectedSize)
        {
            if (expectedSize < ParallelThreshold) return 1;
            long bySize = expectedSize / MinSegmentBytes;
            if (bySize < 2) return 1;
            if (bySize > MaxSegments) bySize = MaxSegments;
            return (int)bySize;
        }

        public static void SplitRange(long size, int segments, out long[] starts, out long[] ends)
        {
            if (segments < 1) segments = 1;
            long chunk = (size + segments - 1) / segments;
            if (chunk <= 0) chunk = 1;
            starts = new long[segments];
            ends = new long[segments];
            for (int i = 0; i < segments; i++)
            {
                starts[i] = chunk * i;
                long end = chunk * (i + 1) - 1;
                if (end > size - 1) end = size - 1;
                ends[i] = end;
            }
        }

        private static string PartPath(string temp, int index)
        {
            return temp + ".part" + index;
        }

        private static void CleanupParts(string temp)
        {
            for (int i = 0; i < 32; i++)
            {
                try
                {
                    string part = PartPath(temp, i);
                    if (File.Exists(part)) File.Delete(part);
                }
                catch { }
            }
        }

        public static void CleanupTemp(string temp)
        {
            CleanupParts(temp);
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }

        public static byte[] GetBytes(string url)
        {
            HttpWebRequest request = Create(url);
            using (WebResponse response = request.GetResponse())
            using (Stream input = response.GetResponseStream())
            using (MemoryStream output = new MemoryStream())
            {
                byte[] buffer = new byte[65536];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0) output.Write(buffer, 0, read);
                return output.ToArray();
            }
        }

        public static string GetText(string url)
        {
            return Encoding.UTF8.GetString(GetBytes(url));
        }

        /// <summary>Streams a small auxiliary asset (e.g. the official background clip) to disk.</summary>
        public static void DownloadToFile(string url, string path, Action<long, long> progress)
        {
            string temp = path + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            try
            {
                HttpWebRequest request = Create(url, false);
                request.Timeout = 60000;
                using (WebResponse response = request.GetResponse())
                using (Stream input = response.GetResponseStream())
                using (FileStream output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                {
                    long total = response.ContentLength;
                    byte[] buffer = new byte[65536];
                    long done = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        done += read;
                        if (progress != null) progress(done, total > 0 ? total : done);
                    }
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }

        public static void DownloadFile(string url, string path, long expectedSize, string expectedMd5, Action<long, long> progress)
        {
            string temp = path + ".temp";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            long existing = File.Exists(temp) ? new FileInfo(temp).Length : 0;
            if (expectedSize > 0 && existing >= expectedSize)
            {
                // A previous run may have finished this file but stopped before the
                // atomic rename. Reuse it when its MD5 matches instead of re-requesting.
                bool complete = String.IsNullOrEmpty(expectedMd5) ||
                    String.Equals(ResourceHash.Md5File(temp), expectedMd5, StringComparison.OrdinalIgnoreCase);
                if (complete)
                {
                    CleanupParts(temp);
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(temp, path);
                    return;
                }
                CleanupTemp(temp);
                existing = 0;
            }
            int segments = ParallelSegments(expectedSize);
            if (segments > 1)
            {
                try
                {
                    DownloadParallel(url, temp, expectedSize, segments, progress);
                }
                catch (RangeUnsupportedException)
                {
                    CleanupTemp(temp);
                    DownloadSingle(url, temp, expectedSize, 0, progress);
                }
            }
            else DownloadSingle(url, temp, expectedSize, existing, progress);

            if (expectedSize > 0 && new FileInfo(temp).Length != expectedSize)
            {
                CleanupTemp(temp);
                throw new SwitchException("下载后文件大小不符：" + path);
            }
            if (!String.IsNullOrEmpty(expectedMd5) && !String.Equals(ResourceHash.Md5File(temp), expectedMd5, StringComparison.OrdinalIgnoreCase))
            {
                CleanupTemp(temp);
                throw new SwitchException("下载后 MD5 校验失败：" + path);
            }
            CleanupParts(temp);
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        private static void DownloadParallel(string url, string temp, long expectedSize, int segments, Action<long, long> progress)
        {
            // A legacy partial .temp cannot be split across ranges; start clean segment parts.
            CleanupTemp(temp);
            long[] starts, ends;
            SplitRange(expectedSize, segments, out starts, out ends);
            int count = starts.Length;
            long[] doneBytes = new long[count];
            long totalDone = 0;
            for (int i = 0; i < count; i++)
            {
                string part = PartPath(temp, i);
                long len = File.Exists(part) ? new FileInfo(part).Length : 0;
                long need = ends[i] - starts[i] + 1;
                if (len > need) { try { File.Delete(part); } catch { } len = 0; }
                if (len < 0) len = 0;
                doneBytes[i] = len;
                totalDone += len;
            }
            if (progress != null) progress(totalDone, expectedSize);
            Exception failure = null;
            bool unsupported = false;
            object gate = new object();
            Thread[] threads = new Thread[count];
            for (int i = 0; i < count; i++)
            {
                int slot = i;
                threads[i] = new Thread(delegate()
                {
                    try
                    {
                        DownloadSegment(url, PartPath(temp, slot), starts[slot], ends[slot], expectedSize,
                            delegate(long done)
                            {
                                long previous = Interlocked.Exchange(ref doneBytes[slot], done);
                                long delta = done - previous;
                                if (delta == 0) return;
                                long now = Interlocked.Add(ref totalDone, delta);
                                if (progress != null) progress(now, expectedSize);
                            });
                    }
                    catch (RangeUnsupportedException)
                    {
                        lock (gate) unsupported = true;
                    }
                    catch (Exception ex)
                    {
                        lock (gate) { if (failure == null) failure = ex; }
                    }
                });
                threads[i].IsBackground = true;
                threads[i].Start();
            }
            foreach (Thread t in threads) t.Join();
            if (unsupported) throw new RangeUnsupportedException();
            if (failure != null)
            {
                // Keep part files so the next attempt resumes where each segment stopped.
                throw new SwitchException("分段下载中断：" + failure.Message);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(temp));
            byte[] buffer = new byte[1048576];
            using (FileStream output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1048576))
            {
                output.SetLength(expectedSize);
                for (int i = 0; i < count; i++)
                {
                    using (FileStream input = new FileStream(PartPath(temp, i), FileMode.Open, FileAccess.Read, FileShare.Read, 1048576))
                    {
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0) output.Write(buffer, 0, read);
                    }
                }
            }
            CleanupParts(temp);
        }

        private static void DownloadSegment(string url, string part, long start, long end, long totalSize, Action<long> progress)
        {
            long need = end - start + 1;
            for (int attempt = 0; attempt < SegmentAttempts; attempt++)
            {
                long local = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (local > need) { try { File.Delete(part); } catch { } local = 0; }
                if (local == need) { if (progress != null) progress(need); return; }
                try
                {
                    long from = start + local;
                    HttpWebRequest request = Create(url, false);
                    request.AddRange(from, end);
                    using (WebResponse response = request.GetResponse())
                    {
                        HttpWebResponse http = response as HttpWebResponse;
                        if (http != null && http.StatusCode != HttpStatusCode.PartialContent)
                            throw new RangeUnsupportedException();
                        using (Stream input = response.GetResponseStream())
                        using (FileStream output = new FileStream(part, local > 0 ? FileMode.Append : FileMode.Create,
                            FileAccess.Write, FileShare.Read, BufferSize))
                        {
                            byte[] buffer = new byte[BufferSize];
                            long done = local;
                            int read;
                            while (done < need && (read = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                if (done + read > need) read = (int)(need - done);
                                output.Write(buffer, 0, read);
                                done += read;
                                if (progress != null) progress(done);
                            }
                        }
                    }
                    local = File.Exists(part) ? new FileInfo(part).Length : 0;
                    if (local == need) return;
                    if (local > need) { try { File.Delete(part); } catch { } }
                }
                catch (RangeUnsupportedException) { throw; }
                catch (WebException ex)
                {
                    HttpWebResponse http = ex.Response as HttpWebResponse;
                    if (http != null && http.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        try { if (File.Exists(part)) File.Delete(part); } catch { }
                        continue;
                    }
                    if (attempt == SegmentAttempts - 1) throw;
                    Thread.Sleep(350 * (attempt + 1));
                }
                catch (IOException)
                {
                    if (attempt == SegmentAttempts - 1) throw;
                    Thread.Sleep(350 * (attempt + 1));
                }
            }
            throw new SwitchException("分段下载重试耗尽：" + Path.GetFileName(part));
        }

        private static void DownloadSingle(string url, string temp, long expectedSize, long existing, Action<long, long> progress)
        {
            if (expectedSize > 0 && existing > expectedSize) existing = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    HttpWebRequest request = Create(url, false);
                    if (existing > 0) request.AddRange(existing);
                    using (WebResponse response = request.GetResponse())
                    {
                        HttpWebResponse http = response as HttpWebResponse;
                        if (existing > 0 && http != null && http.StatusCode == HttpStatusCode.OK)
                        {
                            // Server ignored the resume range: restart the file from zero.
                            existing = 0;
                            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                            continue;
                        }
                        using (Stream input = response.GetResponseStream())
                        using (FileStream output = new FileStream(temp, existing > 0 ? FileMode.Append : FileMode.Create,
                            FileAccess.Write, FileShare.Read, BufferSize))
                        {
                            byte[] buffer = new byte[BufferSize];
                            long done = existing;
                            int read;
                            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                output.Write(buffer, 0, read);
                                done += read;
                                if (progress != null) progress(done, expectedSize > 0 ? expectedSize : done);
                            }
                        }
                    }
                    break;
                }
                catch (WebException ex)
                {
                    HttpWebResponse http = ex.Response as HttpWebResponse;
                    if (http != null && http.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        existing = 0;
                        try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                        continue;
                    }
                    if (attempt == 2) throw;
                    existing = File.Exists(temp) ? new FileInfo(temp).Length : 0;
                    Thread.Sleep(350 * (attempt + 1));
                }
                catch (IOException)
                {
                    if (attempt == 2) throw;
                    existing = File.Exists(temp) ? new FileInfo(temp).Length : 0;
                    Thread.Sleep(350 * (attempt + 1));
                }
            }
        }

        private static HttpWebRequest Create(string url)
        {
            return Create(url, true);
        }

        // Binary pack downloads opt out of automatic decompression: sending
        // Accept-Encoding on multi-GB archives only adds overhead (and some CDNs then
        // refuse or mis-handle Range on encoded responses). Manifests keep gzip.
        private static HttpWebRequest Create(string url, bool decompress)
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
            catch { }
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "WuWaSwitch/1.0 (+local resource manager)";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 120000;
            request.KeepAlive = true;
            if (decompress)
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return request;
        }
    }

    public static class ResourcePackPlanner
    {
        public static string NormalizeTier(string tier)
        {
            string value = (tier ?? "").Trim().ToLowerInvariant();
            if (value != "uhd" && value != "hd" && value != "sd")
                throw new SwitchException("画质档位只支持 UHD、HD、SD。");
            return value;
        }

        public static OfficialIndex FetchIndex(OfficialChannel channel)
        {
            List<string> urls = new List<string>();
            if (!String.IsNullOrEmpty(channel.ConfigUrl)) urls.Add(channel.ConfigUrl);
            if (!String.IsNullOrEmpty(channel.BackupConfigUrl) && !urls.Contains(channel.BackupConfigUrl)) urls.Add(channel.BackupConfigUrl);
            if (urls.Count == 0) throw new SwitchException("启动器配置中没有官方 index 地址。");
            string lastError = "";
            foreach (string url in urls)
            {
                try { return OfficialIndex.Parse(HttpResource.GetText(url), url); }
                catch (Exception ex) { lastError = ex.Message; }
            }
            throw new SwitchException("无法读取官方 index.json：" + lastError);
        }

        public static string ResolveClientDir(ManagerOptions options, Region region)
        {
            string configured = options.SnapshotDir(region);
            if (File.Exists(Path.Combine(configured, "launcherDownloadConfig.json"))) return configured;
            string fallback = options.LegacyGameDir(region);
            if (File.Exists(Path.Combine(fallback, "launcherDownloadConfig.json"))) return fallback;
            return configured;
        }

        public static string LocalAppId(string clientDir)
        {
            string file = Path.Combine(clientDir, "launcherDownloadConfig.json");
            if (!File.Exists(file)) return "";
            try
            {
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "本地下载配置");
                return JsonCodec.Str(root, "appId");
            }
            catch { return ""; }
        }

        public static string LocalBundleVersion(string clientDir, string tier)
        {
            string file = Path.Combine(clientDir, "launcherDownloadConfig.json");
            if (!File.Exists(file)) return ReadTierVersionMarker(clientDir, tier);
            try
            {
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "本地下载配置");
                object bundles;
                if (!root.TryGetValue("bundles", out bundles)) return ReadTierVersionMarker(clientDir, tier);
                IDictionary<string, object> dict = bundles as IDictionary<string, object>;
                if (dict == null) return ReadTierVersionMarker(clientDir, tier);
                foreach (KeyValuePair<string, object> pair in dict)
                {
                    if (!String.Equals(pair.Key, tier, StringComparison.OrdinalIgnoreCase)) continue;
                    IDictionary<string, object> bundle = pair.Value as IDictionary<string, object>;
                    if (bundle != null) return JsonCodec.Str(bundle, "version");
                }
            }
            catch { }
            return ReadTierVersionMarker(clientDir, tier);
        }

        // Older launcher/writer records a single pack's version in
        // launcherDownloadConfig/<tier>.json next to the root config.
        private static string ReadTierVersionMarker(string clientDir, string tier)
        {
            try
            {
                string marker = Path.Combine(clientDir, "launcherDownloadConfig", tier + ".json");
                if (File.Exists(marker))
                {
                    IDictionary<string, object> obj = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(marker, Encoding.UTF8)), "档位版本记录");
                    return JsonCodec.Str(obj, "version");
                }
            }
            catch { }
            return "";
        }

        // When launcherDownloadConfig.json only registers the active bundle, other tiers
        // still have their version cached by the official launcher as
        // launcherDownload/<tier>/<version>/gameResources.json. Only accept a version that
        // the official index actually offers a patch for, and never the target version.
        public static string InferPatchSourceVersion(string clientDir, string tier, PackInfo pack)
        {
            string dir = Path.Combine(clientDir, "launcherDownload", tier);
            if (!Directory.Exists(dir)) return "";
            try
            {
                foreach (string versionDir in Directory.GetDirectories(dir).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    string version = Path.GetFileName(versionDir);
                    if (String.IsNullOrEmpty(version) || String.Equals(version, pack.Version, StringComparison.OrdinalIgnoreCase)) continue;
                    if (pack.FindPatch(version) == null) continue;
                    if (File.Exists(Path.Combine(versionDir, "gameResources.json")) ||
                        File.Exists(Path.Combine(versionDir, "OriginResource.json"))) return version;
                }
            }
            catch { }
            return "";
        }

        public static ResourcePlan BuildInstallPlan(OfficialIndex index, Region region, string tier, string clientDir,
            bool forceMd5, bool allowUntested, Func<string, byte[]> fetchBytes)
        {
            tier = NormalizeTier(tier);
            if (region == Region.Global && tier != "hd" && !allowUntested)
                throw new SwitchException("国际服官方仅验证 HD 档；下载 UHD/SD 需显式加 --allow-untested（复用官方清单，但不保证兼容）。");
            PackInfo pack = index.Pack(tier);
            if (pack == null) throw new SwitchException("官方 index.json 中没有 " + tier.ToUpperInvariant() + " 分包。");
            ResourcePlan plan = new ResourcePlan();
            plan.Region = region;
            plan.Tier = tier;
            plan.Version = pack.Version;
            plan.RootDir = Path.GetFullPath(clientDir);
            plan.ClientDir = plan.RootDir;
            plan.CdnUrl = index.CdnUrl;
            plan.Warning = region == Region.Global && tier != "hd" ? "国际服非 HD 档为实验性档位" : "";
            string manifestUrl = JoinUrl(index.CdnUrl, pack.IndexFile);
            byte[] bytes = Fetch(fetchBytes, manifestUrl);
            VerifyManifest(bytes, pack.IndexFileMd5, manifestUrl);
            ResourceManifest manifest = ResourceManifest.Parse(Encoding.UTF8.GetString(bytes));
            string baseUrl = JoinUrl(index.CdnUrl, pack.BaseUrl);
            Fill(plan, manifest, baseUrl, index.CdnUrl,
                delegate(string dest) { return IsAllowedInstallDest(dest, tier, pack.Version); }, forceMd5, null);
            return plan;
        }

        /// <summary>
        /// Structural destination guard for install plans: a tier pack may only write into a
        /// tier-scoped folder under Client (a directory component equal to the tier, such as
        /// Client/Content/UHD or Client/Saved/Resources/Video/UHD, or a Client/Saved/Resources
        /// directory suffixed with _TIER / -TIER), or the pack's versioned optional-pack
        /// directory Client/Saved/Resources/&lt;version&gt;/. New resource directories added by
        /// future game versions (3.7 added versioned optional packs, 4.0 added Video/&lt;tier&gt;)
        /// are accepted without relaxing the cross-tier or out-of-client guards.
        /// </summary>
        private static bool IsAllowedInstallDest(string normalized, string tier, string version)
        {
            const string root = "Client/";
            if (!normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
            string[] segments = normalized.Substring(root.Length).Split('/');
            if (segments.Length < 3) return false;
            bool savedResources = segments.Length >= 3 &&
                String.Equals(segments[0], "Saved", StringComparison.OrdinalIgnoreCase) &&
                String.Equals(segments[1], "Resources", StringComparison.OrdinalIgnoreCase);
            if (savedResources && !String.IsNullOrEmpty(version) &&
                String.Equals(segments[2], version, StringComparison.OrdinalIgnoreCase))
                return true;
            string token = tier.ToUpperInvariant();
            string underscore = "_" + token;
            string dash = "-" + token;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                string segment = segments[i];
                if (String.Equals(segment, token, StringComparison.OrdinalIgnoreCase)) return true;
                if (savedResources && i >= 2 &&
                    (segment.EndsWith(underscore, StringComparison.OrdinalIgnoreCase) ||
                     segment.EndsWith(dash, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            return false;
        }

        /// <summary>Official launcher predownload root: &lt;game dir&gt;/launcherDownload.</summary>
        public static string OfficialPredownloadRoot(string clientDir)
        {
            return Path.GetFullPath(Path.Combine(Path.GetFullPath(clientDir), "launcherDownload"));
        }

        public static ResourcePlan BuildPredownloadPlan(OfficialIndex index, Region region, string tier, string clientDir,
            string cacheRoot, Func<string, byte[]> fetchBytes)
        {
            return BuildPredownloadPlan(index, region, tier, clientDir, cacheRoot, null, fetchBytes);
        }

        public static ResourcePlan BuildPredownloadPlan(OfficialIndex index, Region region, string tier, string clientDir,
            string cacheRoot, string fromVersionOverride, Func<string, byte[]> fetchBytes)
        {
            return BuildPredownloadPack(index, region, NormalizeTier(tier), clientDir, cacheRoot, fromVersionOverride, fetchBytes);
        }

        /// <summary>
        /// Builds a predownload plan for any official pack name, including "common",
        /// which is part of every bundle but is not a quality tier.
        /// </summary>
        public static ResourcePlan BuildPredownloadPack(OfficialIndex index, Region region, string packName, string clientDir,
            string cacheRoot, string fromVersionOverride, Func<string, byte[]> fetchBytes,
            bool forceMd5 = false, Action<string> progress = null)
        {
            packName = (packName ?? "").Trim().ToLowerInvariant();
            if (String.IsNullOrEmpty(packName)) throw new SwitchException("分包名为空。");
            if (!index.HasPredownload)
                throw new SwitchException("官方当前没有开放预下载（index.json 的 predownload 段为空或开关未开启）。");
            PackInfo pack;
            if (!index.PredownloadPacks.TryGetValue(packName, out pack))
                throw new SwitchException("预下载配置中没有 " + packName.ToUpperInvariant() + " 分包。");
            string fromVersion = String.IsNullOrEmpty(fromVersionOverride) ? LocalBundleVersion(clientDir, packName) : fromVersionOverride;
            if (String.IsNullOrEmpty(fromVersion)) fromVersion = InferPatchSourceVersion(clientDir, packName, pack);
            if (String.IsNullOrEmpty(fromVersion))
                throw new SwitchException("无法确定当前 " + packName.ToUpperInvariant() + " 版本，不能确定增量起点；可用 --from-version <版本> 显式指定。");
            PackPatchInfo patch = pack.FindPatch(fromVersion);
            if (patch == null)
                throw new SwitchException("官方没有提供 " + fromVersion + " → " + pack.Version + " 的 " + packName.ToUpperInvariant() + " 增量补丁。");
            // Default (cacheRoot == null): mirror the official launcher layout, which
            // caches predownload packs under <game>/launcherDownload/<pack>/<version>/
            // and scans that tree when the update goes live. An explicit cacheRoot keeps
            // the old isolated cache for users who do not want to touch the game folder.
            bool official = String.IsNullOrEmpty(cacheRoot);
            string cacheDir = official
                ? Path.GetFullPath(Path.Combine(OfficialPredownloadRoot(clientDir), packName, pack.Version))
                : Path.GetFullPath(Path.Combine(cacheRoot, Regions.Key(region), packName));
            ResourcePlan plan = new ResourcePlan();
            plan.Region = region;
            plan.Tier = packName;
            plan.Version = pack.Version;
            plan.FromVersion = fromVersion;
            plan.RootDir = cacheDir;
            plan.ClientDir = Path.GetFullPath(clientDir);
            plan.CdnUrl = index.CdnUrl;
            plan.IsPredownload = true;
            plan.OfficialLayout = official;
            plan.Warning = official
                ? "官方同款预下载目录：<游戏目录>\\launcherDownload\\" + packName + "\\" + pack.Version
                : "隔离缓存：" + cacheDir;
            plan.PatchIndexMd5 = patch.IndexFileMd5;
            if (progress != null) progress("正在读取" + packName.ToUpperInvariant() + "资源清单…");
            // A predownload that is already complete has the official manifest cached
            // next to its files. Trust it after checking indexFileMd5, so opening the
            // window again never stalls on a network round trip.
            byte[] bytes = null;
            string localManifest = Path.Combine(cacheDir, "gameResources.json");
            if (File.Exists(localManifest))
            {
                try
                {
                    byte[] cached = File.ReadAllBytes(localManifest);
                    if (String.IsNullOrEmpty(patch.IndexFileMd5) ||
                        String.Equals(ResourceHash.Md5Hex(cached), patch.IndexFileMd5, StringComparison.OrdinalIgnoreCase))
                        bytes = cached;
                }
                catch { }
            }
            if (bytes == null)
            {
                string manifestUrl = JoinUrl(index.CdnUrl, patch.IndexFile);
                bytes = Fetch(fetchBytes, manifestUrl);
                VerifyManifest(bytes, patch.IndexFileMd5, manifestUrl);
            }
            ResourceManifest manifest = ResourceManifest.Parse(Encoding.UTF8.GetString(bytes));
            // Official patch baseUrls are inconsistent: most end with "/", while the
            // international common 3.8.0 baseUrl ends with ".../resources" (no slash).
            // JoinUrl guarantees exactly one separator so ".../resources" + file resolves.
            string baseUrl = JoinUrl(index.CdnUrl, patch.BaseUrl);
            // Default is a size-based check: MD5 of every cached file (tens of GiB) is
            // only requested explicitly with --force-md5. Downloads are always verified.
            Fill(plan, manifest, baseUrl, index.CdnUrl, null, forceMd5, progress);
            return plan;
        }

        /// <summary>Joins a CDN prefix and relative path with exactly one slash; tolerates missing trailing slashes in index.json baseUrls.</summary>
        public static string JoinUrl(string prefix, string relative)
        {
            string left = (prefix ?? "").TrimEnd('/');
            string right = (relative ?? "").TrimStart('/');
            if (right.Length == 0) return left;
            return left + "/" + right;
        }

        private static byte[] Fetch(Func<string, byte[]> fetchBytes, string url)
        {
            byte[] bytes = fetchBytes != null ? fetchBytes(url) : HttpResource.GetBytes(url);
            if (bytes == null || bytes.Length == 0) throw new SwitchException("清单为空：" + url);
            return bytes;
        }

        private static void VerifyManifest(byte[] bytes, string expectedMd5, string url)
        {
            if (String.IsNullOrEmpty(expectedMd5)) return;
            string actual = ResourceHash.Md5Hex(bytes);
            if (!String.Equals(actual, expectedMd5, StringComparison.OrdinalIgnoreCase))
                throw new SwitchException("清单 MD5 与官方 index 不一致：" + url);
        }

        private static void Fill(ResourcePlan plan, ResourceManifest manifest, string baseUrl, string cdnUrl,
            Func<string, bool> allowedDest, bool forceMd5, Action<string> progress)
        {
            string root = plan.RootDir;
            int count = 0;
            foreach (ManifestEntry entry in manifest.Entries)
            {
                count++;
                if (progress != null && (count % 12 == 0 || count == manifest.Entries.Count))
                    progress("正在校验本地缓存 " + count + "/" + manifest.Entries.Count + " 项…");
                string normalized = NormalizeDest(entry.Dest);
                // 4.0 video packs under Client/Saved/Resources/Video are maintained by the
                // game/launcher's own video manifest, which can be newer than the quality
                // pack's indexFile. Owning or overwriting them here made the game detect
                // "outdated" videos and re-download hundreds of MiB after every launch.
                if (IsGameManagedVideoDest(normalized)) continue;
                if (allowedDest != null && !allowedDest(normalized))
                    throw new SwitchException("清单路径越界到未授权目录：" + entry.Dest);
                string local = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
                if (!local.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new SwitchException("清单路径越出目标目录：" + entry.Dest);
                // An entry with fromFolder lives in a different CDN directory than the
                // patch baseUrl (official 4.0 predownload mixes full zips and .krpdiff).
                string url = String.IsNullOrEmpty(entry.FromFolder)
                    ? JoinUrl(baseUrl, normalized)
                    : JoinUrl(cdnUrl + entry.FromFolder, normalized);
                string reason = "";
                bool exists = File.Exists(local);
                if (!exists) { reason = "缺失"; plan.Missing++; }
                else if (new FileInfo(local).Length != entry.Size) { reason = "大小不符"; plan.SizeMismatch++; }
                else
                {
                    plan.Existing++;
                    if (forceMd5)
                    {
                        try
                        {
                            if (!String.Equals(ResourceHash.Md5File(local), entry.Md5, StringComparison.OrdinalIgnoreCase))
                            { reason = "MD5不符"; plan.Md5Mismatch++; }
                        }
                        catch { reason = "无法校验"; plan.Md5Mismatch++; }
                    }
                }
                plan.FileCount++;
                if (reason.Length == 0) continue;
                DownloadItem item = new DownloadItem();
                item.Entry = entry;
                item.Url = url;
                item.LocalPath = local;
                item.Reason = reason;
                plan.Items.Add(item);
                plan.TotalBytes += entry.Size;
            }
        }

        /// <summary>
        /// Tier cutscene videos live under Client/Saved/Resources/Video/ and are hot-updated
        /// by the official game/launcher outside the quality pack manifest. Plans must leave
        /// them untouched so a stale pack manifest never overwrites newer game files.
        /// </summary>
        public static bool IsGameManagedVideoDest(string normalized)
        {
            const string videoRoot = "Client/Saved/Resources/Video/";
            return !String.IsNullOrEmpty(normalized) &&
                normalized.StartsWith(videoRoot, StringComparison.OrdinalIgnoreCase);
        }

        public static string NormalizeDest(string dest)
        {
            string value = (dest ?? "").Replace('\\', '/').Trim();
            if (String.IsNullOrEmpty(value)) throw new SwitchException("清单中出现空路径。");
            if (value.StartsWith("/") || Path.IsPathRooted(dest) || value.IndexOf(':') >= 0 || value.IndexOf('\0') >= 0)
                throw new SwitchException("清单中出现绝对路径或非法字符：" + dest);
            string[] parts = value.Split('/');
            foreach (string part in parts)
                if (part == ".." || part == ".") throw new SwitchException("清单中出现相对穿越路径：" + dest);
            return value;
        }
    }

    /// <summary>
    /// Caches official per-tier manifests by expected content MD5. Background integrity
    /// checks run repeatedly; reusing a verified local copy keeps them fast and makes the
    /// result independent of a slow or temporarily unreachable CDN.
    /// </summary>
    public static class ResourceManifestCache
    {
        public static byte[] FetchOrLoad(string cacheDir, string url, string expectedMd5, Func<string, byte[]> fetch)
        {
            string key = null;
            if (!String.IsNullOrEmpty(expectedMd5))
            {
                string trimmed = expectedMd5.Trim().ToLowerInvariant();
                if (IsHex(trimmed)) key = trimmed;
            }
            if (key == null) key = ResourceHash.Md5Hex(Encoding.UTF8.GetBytes(url ?? "")).ToLowerInvariant();
            string path = String.IsNullOrEmpty(cacheDir) ? null : Path.Combine(cacheDir, key + ".manifest");
            if (path != null && File.Exists(path))
            {
                try
                {
                    byte[] cached = File.ReadAllBytes(path);
                    if (cached.Length > 0 &&
                        (String.IsNullOrEmpty(expectedMd5) ||
                         String.Equals(ResourceHash.Md5Hex(cached), expectedMd5, StringComparison.OrdinalIgnoreCase)))
                        return cached;
                }
                catch { }
            }
            byte[] data = fetch != null ? fetch(url) : HttpResource.GetBytes(url);
            if (path != null && data != null && data.Length > 0)
            {
                try
                {
                    Directory.CreateDirectory(cacheDir);
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllBytes(temp, data);
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(temp, path);
                }
                catch { }
            }
            return data;
        }

        private static bool IsHex(string value)
        {
            if (String.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }
    }

    public sealed class ResourceDownloadResult
    {
        public int Downloaded;
        public int Skipped;
        public int Failed;
        public long Bytes;
        public List<string> Errors = new List<string>();
    }

    public static class ResourcePackDownloader
    {
        // Several files are downloaded at once; each large file additionally fans out into
        // Range segments (see HttpResource), so the CDN can fill the user's full bandwidth.
        private const int MaxFileWorkers = 8;

        private sealed class DownloadShared
        {
            public long CompletedBytes;
            public int CompletedItems;
            public int Started;
            public long[] SlotBytes;
            public readonly object Sync = new object();
            public Action<long, long, int, int> Progress;
            public Action<string> Log;
            public long TotalBytes;
            public int TotalItems;

            public void Report()
            {
                Action<long, long, int, int> callback = Progress;
                if (callback == null) return;
                lock (Sync)
                {
                    long done = Interlocked.Read(ref CompletedBytes);
                    for (int i = 0; i < SlotBytes.Length; i++) done += Interlocked.Read(ref SlotBytes[i]);
                    try { callback(done, TotalBytes, CompletedItems, TotalItems); }
                    catch { }
                }
            }
        }

        public static ResourceDownloadResult Execute(ResourcePlan plan, bool dryRun, Action<string> log)
        {
            return Execute(plan, dryRun, log, null);
        }

        // progress(doneBytes, totalBytes, doneItems, totalItems) fires both inside a file
        // (as bytes arrive) and after each item completes, so a UI can show real throughput.
        // Callbacks are serialized; callers do not need their own locking.
        public static ResourceDownloadResult Execute(ResourcePlan plan, bool dryRun, Action<string> log,
            Action<long, long, int, int> progress)
        {
            ResourceDownloadResult result = new ResourceDownloadResult();
            int itemCount = plan.Items.Count;
            if (itemCount == 0) return result;
            if (dryRun)
            {
                long dryBytes = 0;
                for (int i = 0; i < itemCount; i++)
                {
                    DownloadItem item = plan.Items[i];
                    if (log != null) log("  [dry-run] " + item.Reason + " " + item.Entry.Dest + " " + FormatBytes(item.Entry.Size));
                    result.Skipped++;
                    if (progress != null) progress(dryBytes, plan.TotalBytes, i + 1, itemCount);
                }
                return result;
            }

            int workers = Math.Min(MaxFileWorkers, itemCount);
            DownloadShared shared = new DownloadShared();
            shared.TotalBytes = plan.TotalBytes;
            shared.TotalItems = itemCount;
            shared.SlotBytes = new long[workers];
            shared.Progress = progress;
            shared.Log = delegate(string line)
            {
                if (log == null) return;
                lock (shared.Sync)
                {
                    try { log(line); }
                    catch { }
                }
            };
            int nextIndex = -1;
            Thread[] threads = new Thread[workers];
            for (int w = 0; w < workers; w++)
            {
                int slot = w;
                threads[w] = new Thread(delegate()
                {
                    while (true)
                    {
                        int index = Interlocked.Increment(ref nextIndex);
                        if (index >= itemCount) break;
                        DownloadOne(plan.Items[index], slot, shared, result);
                    }
                });
                threads[w].IsBackground = true;
                threads[w].Start();
            }
            foreach (Thread t in threads) t.Join();
            shared.Report();
            return result;
        }

        private static void DownloadOne(DownloadItem item, int slot, DownloadShared shared, ResourceDownloadResult result)
        {
            bool ok = false;
            string last = "";
            for (int attempt = 0; attempt < 3 && !ok; attempt++)
            {
                int sequence = Interlocked.Increment(ref shared.Started);
                shared.Log("  下载 " + sequence + "/" + shared.TotalItems +
                    (attempt > 0 ? "（第 " + (attempt + 1) + " 次尝试）" : "") +
                    "：" + item.Entry.Dest + " " + FormatBytes(item.Entry.Size));
                try
                {
                    HttpResource.DownloadFile(item.Url, item.LocalPath, item.Entry.Size, item.Entry.Md5,
                        delegate(long fileDone, long fileTotal)
                        {
                            Interlocked.Exchange(ref shared.SlotBytes[slot], fileDone);
                            shared.Report();
                        });
                    ok = true;
                }
                catch (Exception ex)
                {
                    last = ex.Message;
                    Interlocked.Exchange(ref shared.SlotBytes[slot], 0L);
                    HttpResource.CleanupTemp(item.LocalPath + ".temp");
                }
            }
            // Move the finished file's bytes from the worker slot to CompletedBytes while
            // holding Sync, so progress never dips or briefly double-counts at a file switch
            // (that sawtooth made the displayed speed jump between high and low values).
            string failure = null;
            lock (shared.Sync)
            {
                if (ok)
                {
                    Interlocked.Add(ref shared.CompletedBytes, item.Entry.Size);
                    shared.SlotBytes[slot] = 0L;
                    result.Downloaded++;
                    result.Bytes += item.Entry.Size;
                }
                else
                {
                    shared.SlotBytes[slot] = 0L;
                    failure = item.Entry.Dest + "：" + last;
                    result.Failed++;
                    result.Errors.Add(failure);
                }
                Interlocked.Increment(ref shared.CompletedItems);
            }
            if (failure != null) shared.Log("  失败 " + failure);
            shared.Report();
        }

        public static void WritePlanFile(ResourcePlan plan, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["schema"] = "wuwa-switch-resource-plan";
            root["region"] = Regions.Key(plan.Region);
            root["tier"] = plan.Tier;
            root["version"] = plan.Version;
            root["fromVersion"] = plan.FromVersion;
            root["isPredownload"] = plan.IsPredownload;
            root["officialLayout"] = plan.OfficialLayout;
            root["cdnUrl"] = plan.CdnUrl;
            root["rootDir"] = plan.RootDir;
            root["createdAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            List<object> files = new List<object>();
            foreach (DownloadItem item in plan.Items)
            {
                Dictionary<string, object> f = new Dictionary<string, object>();
                f["dest"] = item.Entry.Dest;
                f["size"] = item.Entry.Size;
                f["md5"] = item.Entry.Md5;
                f["url"] = item.Url;
                files.Add(f);
            }
            root["files"] = files;
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonCodec.Stringify(root), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes >= 1073741824L) return (bytes / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " GiB";
            if (bytes >= 1048576L) return (bytes / 1048576.0).ToString("0.00", CultureInfo.InvariantCulture) + " MiB";
            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        }

        /// <summary>Throughput with an automatically chosen unit: B/s → KB/s → MB/s → GB/s.</summary>
        public static string FormatSpeed(double bytesPerSecond)
        {
            if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond < 0) bytesPerSecond = 0;
            if (bytesPerSecond < 1024d) return bytesPerSecond.ToString("0", CultureInfo.InvariantCulture) + " B/s";
            if (bytesPerSecond < 1048576d) return (bytesPerSecond / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KB/s";
            if (bytesPerSecond < 1073741824d) return (bytesPerSecond / 1048576d).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
            return (bytesPerSecond / 1073741824d).ToString("0.00", CultureInfo.InvariantCulture) + " GB/s";
        }

        /// <summary>Estimated remaining download time as HH:MM:SS from remaining bytes and smoothed speed.</summary>
        public static string FormatEta(long remainingBytes, double bytesPerSecond)
        {
            if (remainingBytes <= 0) return "预计剩余 00:00:00";
            if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond <= 2048) return "预计剩余 --:--:--";
            double seconds = remainingBytes / bytesPerSecond;
            if (seconds > 359999.0) seconds = 359999.0;
            TimeSpan value = TimeSpan.FromSeconds(seconds);
            return "预计剩余 " + ((int)value.TotalHours).ToString("00", CultureInfo.InvariantCulture) + ":" +
                value.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
                value.Seconds.ToString("00", CultureInfo.InvariantCulture);
        }

        /// <summary>Transferred amount with an automatically chosen unit: B → KB → MB → GB.</summary>
        public static string FormatSize(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024L) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            if (bytes < 1048576L) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            if (bytes < 1073741824L) return (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            return (bytes / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }
    }

    public sealed class TierIntegrity
    {
        public string Tier = "";
        public bool Checked;
        public bool Complete;
        public int Total;
        public int Existing;
        public int Missing;
        public int SizeMismatch;
        public int Md5Mismatch;
        public long MissingBytes;
        public string Error = "";
        public DateTime CheckedUtc;

        public string Summary
        {
            get
            {
                if (!Checked) return "未校验";
                if (Complete) return "完整";
                return "缺 " + Missing + " / 大小不符 " + SizeMismatch + " / MD5 不符 " + Md5Mismatch;
            }
        }
    }

    // Verifies every quality tier against the official per-tier manifest. Checking only
    // for a .pak directory is not enough: a partially downloaded tier must never be
    // offered as a launch option.
    public static class ResourceIntegrityChecker
    {
        public static readonly string[] Tiers = { "uhd", "hd", "sd" };

        // A background check that finished recently can be reused when starting the game
        // instead of repeating a synchronous network verification on every launch.
        public const double LaunchReuseSeconds = 300.0;

        public static string Key(Region region, string tier)
        {
            return Regions.Key(region) + ":" + ResourcePackPlanner.NormalizeTier(tier);
        }

        public static bool IsFreshForLaunch(TierIntegrity report, DateTime verifiedUtc, DateTime nowUtc)
        {
            if (report == null || !report.Checked) return false;
            if (verifiedUtc == DateTime.MinValue) return false;
            double age = (nowUtc - verifiedUtc).TotalSeconds;
            return age >= 0 && age <= LaunchReuseSeconds;
        }

        public static TierIntegrity CheckTier(OfficialIndex index, Region region, string tier, string clientDir,
            bool forceMd5, Func<string, byte[]> fetchBytes)
        {
            TierIntegrity report = new TierIntegrity();
            report.Tier = ResourcePackPlanner.NormalizeTier(tier);
            report.CheckedUtc = DateTime.UtcNow;
            try
            {
                // allowUntested: verification only reads local files, never downloads.
                ResourcePlan plan = ResourcePackPlanner.BuildInstallPlan(index, region, report.Tier, clientDir,
                    forceMd5, true, fetchBytes);
                report.Checked = true;
                report.Total = plan.FileCount;
                report.Existing = plan.Existing;
                report.Missing = plan.Missing;
                report.SizeMismatch = plan.SizeMismatch;
                report.Md5Mismatch = plan.Md5Mismatch;
                report.MissingBytes = plan.TotalBytes;
                report.Complete = plan.FileCount > 0 && plan.Items.Count == 0;
            }
            catch (Exception ex) { report.Error = ex.Message; }
            return report;
        }

        public static List<TierIntegrity> Check(OfficialIndex index, Region region, string clientDir,
            bool forceMd5, Func<string, byte[]> fetchBytes)
        {
            List<TierIntegrity> reports = new List<TierIntegrity>();
            foreach (string tier in Tiers) reports.Add(CheckTier(index, region, tier, clientDir, forceMd5, fetchBytes));
            return reports;
        }
    }

    public sealed class IntegrityFlagSnapshot
    {
        public int Version;
        public DateTime VerifiedUtc;
        public Dictionary<string, string> Fingerprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, TierIntegrity> Reports = new Dictionary<string, TierIntegrity>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Persists the last successful completeness pass as a "verified" flag so restarting
    /// the tool shows the known results immediately instead of scanning every tier again.
    /// The flag is bound to a fingerprint of each region's client directory, game version
    /// and per-tier bundle versions; local mutations invalidate or rewrite it.
    /// </summary>
    public static class ResourceIntegrityFlagStore
    {
        public const int FormatVersion = 1;

        public static string PathFor(string appRoot)
        {
            if (String.IsNullOrEmpty(appRoot)) return null;
            return Path.Combine(appRoot, "cache", "integrity-verified.json");
        }

        public static string Fingerprint(ManagerOptions options, Region region, string gameVersion)
        {
            string clientDir = "";
            try { clientDir = ResourcePackPlanner.ResolveClientDir(options, region) ?? ""; }
            catch { }
            StringBuilder builder = new StringBuilder();
            builder.Append(Directory.Exists(clientDir) ? "1" : "0");
            builder.Append('|').Append((clientDir ?? "").TrimEnd('\\', '/').ToLowerInvariant());
            builder.Append('|').Append((gameVersion ?? "").Trim());
            foreach (string tier in ResourceIntegrityChecker.Tiers)
            {
                builder.Append('|');
                try { builder.Append(ResourcePackPlanner.LocalBundleVersion(clientDir, tier) ?? ""); }
                catch { }
            }
            return builder.ToString();
        }

        public static void Save(string appRoot, IDictionary<string, TierIntegrity> reports,
            IDictionary<string, string> fingerprints, DateTime verifiedUtc)
        {
            string path = PathFor(appRoot);
            if (path == null || reports == null || fingerprints == null) return;
            try
            {
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["version"] = FormatVersion;
                root["verifiedUtcTicks"] = verifiedUtc.ToUniversalTime().Ticks;
                Dictionary<string, object> fp = new Dictionary<string, object>();
                foreach (KeyValuePair<string, string> pair in fingerprints) fp[pair.Key] = pair.Value ?? "";
                root["fingerprints"] = fp;
                List<object> entries = new List<object>();
                foreach (KeyValuePair<string, TierIntegrity> pair in reports)
                {
                    TierIntegrity report = pair.Value;
                    if (report == null || !report.Checked) continue;
                    Dictionary<string, object> item = new Dictionary<string, object>();
                    item["key"] = pair.Key;
                    item["tier"] = report.Tier ?? "";
                    item["complete"] = report.Complete;
                    item["total"] = report.Total;
                    item["existing"] = report.Existing;
                    item["missing"] = report.Missing;
                    item["sizeMismatch"] = report.SizeMismatch;
                    item["md5Mismatch"] = report.Md5Mismatch;
                    item["missingBytes"] = report.MissingBytes;
                    item["checkedUtcTicks"] = report.CheckedUtc.ToUniversalTime().Ticks;
                    entries.Add(item);
                }
                root["reports"] = entries;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, JsonCodec.Stringify(root), new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch { }
        }

        public static IntegrityFlagSnapshot Load(string appRoot)
        {
            string path = PathFor(appRoot);
            if (path == null || !File.Exists(path)) return null;
            try
            {
                IDictionary<string, object> root = JsonCodec.Parse(File.ReadAllText(path, Encoding.UTF8)) as IDictionary<string, object>;
                if (root == null || JsonCodec.Int(root, "version", false) != FormatVersion) return null;
                long verifiedTicks = JsonCodec.Long(root, "verifiedUtcTicks", false);
                if (verifiedTicks <= 0 || verifiedTicks > DateTime.MaxValue.Ticks) return null;
                IntegrityFlagSnapshot snapshot = new IntegrityFlagSnapshot();
                snapshot.Version = FormatVersion;
                snapshot.VerifiedUtc = new DateTime(verifiedTicks, DateTimeKind.Utc);

                object fpObject;
                IDictionary<string, object> fp = root.TryGetValue("fingerprints", out fpObject)
                    ? fpObject as IDictionary<string, object> : null;
                if (fp == null) return null;
                foreach (KeyValuePair<string, object> pair in fp)
                {
                    if (!(pair.Value is string)) return null;
                    snapshot.Fingerprints[pair.Key] = (string)pair.Value;
                }

                object reportsObject;
                if (!root.TryGetValue("reports", out reportsObject)) return null;
                foreach (object itemObject in JsonCodec.Array(reportsObject, "校验标记"))
                {
                    IDictionary<string, object> item = itemObject as IDictionary<string, object>;
                    if (item == null) return null;
                    string key = JsonCodec.Str(item, "key");
                    string tier = JsonCodec.Str(item, "tier");
                    if (String.IsNullOrEmpty(key) || String.IsNullOrEmpty(tier)) return null;
                    TierIntegrity report = new TierIntegrity();
                    report.Tier = tier;
                    report.Checked = true;
                    object completeValue;
                    report.Complete = item.TryGetValue("complete", out completeValue) && completeValue is bool && (bool)completeValue;
                    report.Total = JsonCodec.Int(item, "total", false);
                    report.Existing = JsonCodec.Int(item, "existing", false);
                    report.Missing = JsonCodec.Int(item, "missing", false);
                    report.SizeMismatch = JsonCodec.Int(item, "sizeMismatch", false);
                    report.Md5Mismatch = JsonCodec.Int(item, "md5Mismatch", false);
                    report.MissingBytes = JsonCodec.Long(item, "missingBytes", false);
                    long checkedTicks = JsonCodec.Long(item, "checkedUtcTicks", false);
                    if (checkedTicks > 0 && checkedTicks <= DateTime.MaxValue.Ticks)
                        report.CheckedUtc = new DateTime(checkedTicks, DateTimeKind.Utc);
                    snapshot.Reports[key] = report;
                }
                return snapshot.Reports.Count > 0 ? snapshot : null;
            }
            catch { return null; }
        }

        public static void Delete(string appRoot)
        {
            string path = PathFor(appRoot);
            if (path == null) return;
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
        }
    }
}
