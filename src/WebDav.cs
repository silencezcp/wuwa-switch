using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace WuWaSwitch
{
    // ---------------------------------------------------------------------------
    // Configuration + credential storage
    // ---------------------------------------------------------------------------

    public sealed class WebDavSettings
    {
        public string Url = "";
        public string RemoteDir = "wuwa-gacha";
        public string Username = "";
        public string Password = "";       // app password, kept in memory only
        public bool AutoSync = false;
        public string LastSyncAt = "";

        public bool IsConfigured
        {
            get { return !String.IsNullOrWhiteSpace(Url) && !String.IsNullOrWhiteSpace(Username) && !String.IsNullOrWhiteSpace(Password); }
        }

        /// <summary>
        /// Whether a local gacha update should be pushed to WebDAV automatically:
        /// the feature is enabled, credentials are complete, and new records exist.
        /// </summary>
        public bool ShouldAutoSync(int newRecords)
        {
            return AutoSync && IsConfigured && newRecords > 0;
        }

        public WebDavSettings Clone()
        {
            WebDavSettings s = new WebDavSettings();
            s.Url = Url; s.RemoteDir = RemoteDir; s.Username = Username; s.Password = Password;
            s.AutoSync = AutoSync; s.LastSyncAt = LastSyncAt;
            return s;
        }
    }

    /// <summary>
    /// Stores WebDAV settings in the gacha folder. The password is encrypted with DPAPI
    /// bound to the current Windows user, so it is never written as plain text.
    /// Falls back to a machine/user-derived obfuscation when DPAPI is unavailable.
    /// </summary>
    public static class WebDavSettingsStore
    {
        public const string Schema = "wuwa-switch-webdav-settings";
        private static readonly byte[] Entropy = new byte[]
        {
            0x57, 0x55, 0x77, 0x41, 0x2d, 0x53, 0x77, 0x69, 0x74, 0x63, 0x68, 0x2d, 0x77, 0x65, 0x62, 0x64, 0x61, 0x76
        };

        public static string SettingsFile(string gachaRootDir) { return Path.Combine(gachaRootDir, "webdav-settings.json"); }

        public static WebDavSettings Load(string gachaRootDir)
        {
            WebDavSettings result = new WebDavSettings();
            string file = SettingsFile(gachaRootDir);
            if (!File.Exists(file)) return result;
            try
            {
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "WebDAV 设置");
                if (JsonCodec.Str(root, "schema") != Schema) return result;
                result.Url = JsonCodec.Str(root, "url");
                result.RemoteDir = JsonCodec.Str(root, "remoteDir");
                if (String.IsNullOrWhiteSpace(result.RemoteDir)) result.RemoteDir = "wuwa-gacha";
                result.Username = JsonCodec.Str(root, "username");
                result.Password = Unprotect(JsonCodec.Str(root, "password"));
                result.AutoSync = String.Equals(JsonCodec.Str(root, "autoSync"), "True", StringComparison.OrdinalIgnoreCase);
                result.LastSyncAt = JsonCodec.Str(root, "lastSyncAt");
            }
            catch { return new WebDavSettings(); }
            return result;
        }

        public static void Save(string gachaRootDir, WebDavSettings settings)
        {
            if (settings == null) throw new GachaException("WebDAV 设置为空。");
            Directory.CreateDirectory(gachaRootDir);
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["schema"] = Schema;
            root["version"] = 1;
            root["updatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            root["url"] = settings.Url ?? "";
            root["remoteDir"] = String.IsNullOrWhiteSpace(settings.RemoteDir) ? "wuwa-gacha" : settings.RemoteDir;
            root["username"] = settings.Username ?? "";
            root["password"] = Protect(settings.Password ?? "");
            root["autoSync"] = settings.AutoSync;
            root["lastSyncAt"] = settings.LastSyncAt ?? "";
            string file = SettingsFile(gachaRootDir);
            string temp = file + ".tmp";
            File.WriteAllText(temp, JsonCodec.Stringify(root), new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(temp, file, file + ".bak", true);
            else File.Move(temp, file);
        }

        public static string Protect(string plain)
        {
            if (String.IsNullOrEmpty(plain)) return "";
            try
            {
                byte[] data = new UTF8Encoding(false).GetBytes(plain);
                byte[] enc = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
                return "dpapi:" + Convert.ToBase64String(enc);
            }
            catch
            {
                return "obf:" + Convert.ToBase64String(XorBytes(new UTF8Encoding(false).GetBytes(plain)));
            }
        }

        public static string Unprotect(string stored)
        {
            if (String.IsNullOrEmpty(stored)) return "";
            try
            {
                if (stored.StartsWith("dpapi:", StringComparison.Ordinal))
                {
                    byte[] enc = Convert.FromBase64String(stored.Substring(6));
                    return new UTF8Encoding(false).GetString(ProtectedData.Unprotect(enc, Entropy, DataProtectionScope.CurrentUser));
                }
                if (stored.StartsWith("obf:", StringComparison.Ordinal))
                    return new UTF8Encoding(false).GetString(XorBytes(Convert.FromBase64String(stored.Substring(4))));
            }
            catch { }
            return "";
        }

        private static byte[] XorBytes(byte[] data)
        {
            byte[] key = new UTF8Encoding(false).GetBytes(Environment.MachineName + "|" + Environment.UserName);
            byte[] result = new byte[data.Length];
            for (int i = 0; i < data.Length; i++) result[i] = (byte)(data[i] ^ key[i % key.Length]);
            return result;
        }
    }

    // ---------------------------------------------------------------------------
    // Transport abstraction (injectable for tests)
    // ---------------------------------------------------------------------------

    public sealed class WebDavResponse
    {
        public int StatusCode;
        public string Body = "";
        public string ETag = "";
        public string LastModified = "";
    }

    public interface IWebDavTransport
    {
        WebDavResponse Send(string method, string url, string username, string password, byte[] body, string contentType, int timeoutMs);
    }

    public sealed class HttpWebDavTransport : IWebDavTransport
    {
        public WebDavResponse Send(string method, string url, string username, string password, byte[] body, string contentType, int timeoutMs)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.Timeout = timeoutMs > 0 ? timeoutMs : 30000;
            request.ReadWriteTimeout = request.Timeout;
            request.AllowAutoRedirect = true;
            request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch/1.0";
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            string auth = Convert.ToBase64String(new UTF8Encoding(false).GetBytes((username ?? "") + ":" + (password ?? "")));
            request.Headers["Authorization"] = "Basic " + auth;
            if (!String.IsNullOrEmpty(contentType)) request.ContentType = contentType;
            if (method == "PROPFIND") request.Headers["Depth"] = "0";
            if (body != null && body.Length > 0)
            {
                request.ContentLength = body.Length;
                using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
            }
            else if (method == "POST" || method == "PUT") request.ContentLength = 0;

            try
            {
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                    return ReadResponse(response);
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null)
                {
                    using (response) return ReadResponse(response);
                }
                if (ex.Status == WebExceptionStatus.Timeout)
                    throw new GachaException("连接 WebDAV 服务器超时，请检查网络与服务器地址。", ex);
                throw new GachaException("无法连接 WebDAV 服务器：" + ex.Status +
                    "。请确认使用 HTTPS、地址正确，并已生成第三方应用密码。", ex);
            }
        }

        private static WebDavResponse ReadResponse(HttpWebResponse response)
        {
            WebDavResponse result = new WebDavResponse();
            result.StatusCode = (int)response.StatusCode;
            result.ETag = response.Headers["ETag"] ?? "";
            result.LastModified = response.Headers["Last-Modified"] ?? "";
            using (Stream stream = response.GetResponseStream())
            {
                if (stream == null) return result;
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
                    result.Body = reader.ReadToEnd();
            }
            return result;
        }
    }

    // ---------------------------------------------------------------------------
    // WebDAV sync result
    // ---------------------------------------------------------------------------

    public sealed class WebDavSyncResult
    {
        public bool Success;
        public int AccountsPushed;
        public int AccountsPulled;
        public int RecordsAdded;
        public string Message = "";
        public List<string> Details = new List<string>();
    }

    /// <summary>
    /// Client-side WebDAV sync for the gacha archive. Remote layout:
    ///   &lt;dir&gt;/manifest.json            account index
    ///   &lt;dir&gt;/records/&lt;uid&gt;.json     one full copy per account (native export format)
    /// Merge is an idempotent union keyed by record identity; local data is never
    /// deleted or overwritten by remote data, only appended.
    /// </summary>
    public sealed class WebDavGachaSync
    {
        private readonly WebDavSettings _settings;
        private readonly IWebDavTransport _transport;
        private readonly GachaService _service;
        private readonly Action<string> _log;
        private readonly int _timeoutMs;

        public const string ManifestSchema = "wuwa-switch-webdav-manifest";
        public const int DefaultTimeoutMs = 30000;

        public WebDavGachaSync(WebDavSettings settings, IWebDavTransport transport, GachaService service, Action<string> log, int timeoutMs)
        {
            if (settings == null) throw new GachaException("WebDAV 设置为空。");
            if (!settings.IsConfigured) throw new GachaException("请先填写 WebDAV 服务器地址、账号与应用密码。");
            _settings = settings.Clone();
            _transport = transport ?? new HttpWebDavTransport();
            _service = service;
            _log = log ?? delegate(string s) { };
            _timeoutMs = timeoutMs > 0 ? timeoutMs : DefaultTimeoutMs;
        }

        private string BaseUrl()
        {
            string url = (_settings.Url ?? "").Trim().TrimEnd('/');
            string dir = (_settings.RemoteDir ?? "").Trim().Trim('/');
            // Reject a remote dir that is a full URL to avoid hitting a different host.
            if (Uri.IsWellFormedUriString(dir, UriKind.Absolute)) dir = "wuwa-gacha";
            return String.IsNullOrEmpty(dir) ? url : url + "/" + dir;
        }

        private WebDavResponse Send(string method, string url, byte[] body, string contentType)
        {
            return _transport.Send(method, url, _settings.Username, _settings.Password, body, contentType, _timeoutMs);
        }

        private static bool IsSuccess(int code) { return code >= 200 && code < 300; }

        private void Log(string message) { _log(message); }

        /// <summary>
        /// Verifies credentials and creates the remote directory tree. Any WebDAV
        /// server that answers PROPFIND on the base URL is accepted.
        /// </summary>
        public WebDavSyncResult TestConnection()
        {
            WebDavSyncResult result = new WebDavSyncResult();
            try
            {
                string baseUrl = BaseUrl();
                WebDavResponse response = Send("PROPFIND", baseUrl, null, null);
                if (response.StatusCode == 404 || response.StatusCode == 405)
                {
                    EnsureDirectories(baseUrl);
                    response = Send("PROPFIND", baseUrl, null, null);
                }
                if (!IsSuccess(response.StatusCode))
                {
                    result.Message = DescribeHttpError(response.StatusCode);
                    return result;
                }
                result.Success = true;
                result.Message = "连接成功，可读写远端目录：" + baseUrl;
                Log("WEBDAV test ok url=" + baseUrl);
            }
            catch (GachaException ex) { result.Message = ex.Message; }
            catch (Exception ex) { result.Message = "连接测试失败：" + ex.Message; }
            return result;
        }

        private void EnsureDirectories(string baseUrl)
        {
            // The configured server URL (e.g. https://dav.jianguoyun.com/dav/) is an
            // existing WebDAV entry point and must never be MKCOL'd. Providers such as
            // Jianguoyun reserve /dav/ and reject MKCOL on it with HTTP 403. Only the
            // path contributed by RemoteDir needs creating, one level at a time.
            string root = (_settings.Url ?? "").Trim().TrimEnd('/');
            string dir = (_settings.RemoteDir ?? "").Trim().Trim('/');
            if (Uri.IsWellFormedUriString(dir, UriKind.Absolute)) dir = "wuwa-gacha";
            if (String.IsNullOrEmpty(dir)) return;
            string current = root;
            foreach (string segment in dir.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                current += "/" + Uri.EscapeDataString(segment);
                WebDavResponse r = Send("MKCOL", current, null, null);
                // 405 means the collection already exists; 201 means created.
                if (!IsSuccess(r.StatusCode) && r.StatusCode != 405)
                    throw new GachaException("无法创建远端目录 " + current + "：" + DescribeHttpError(r.StatusCode));
            }
        }

        private static string DescribeHttpError(int code)
        {
            if (code == 401) return "认证失败（HTTP 401）：请确认用户名是注册邮箱，密码是第三方应用密码而非登录密码。";
            if (code == 403) return "没有权限（HTTP 403）：请确认坚果云网页端已为该应用密码勾选 WebDAV 权限，且授权目录包含此处路径。";
            if (code == 404) return "远端路径不存在（HTTP 404）。";
            if (code == 405) return "方法不被允许（HTTP 405）。";
            if (code == 507) return "网盘空间不足（HTTP 507）。";
            return "WebDAV 服务器返回 HTTP " + code + "。";
        }

        private static string EncodeFile(string uid) { return Uri.EscapeDataString(uid) + ".json"; }

        private string RecordUrl(string uid) { return BaseUrl() + "/records/" + EncodeFile(uid); }
        private string ManifestUrl() { return BaseUrl() + "/manifest.json"; }

        /// <summary>
        /// Pulls all remote records, merges them into the local archive (union, never
        /// overwrite), then pushes the merged local accounts back. Safe to repeat.
        /// </summary>
        public WebDavSyncResult Sync()
        {
            WebDavSyncResult result = new WebDavSyncResult();
            try
            {
                EnsureDirectories(BaseUrl());
                string manifestJson = GetText(ManifestUrl());
                List<string> remoteUids = ParseManifestUids(manifestJson);

                int added = 0;
                foreach (string uid in remoteUids)
                {
                    string json = GetText(RecordUrl(uid));
                    if (String.IsNullOrEmpty(json))
                    {
                        result.Details.Add(GachaRules.MaskUid(uid) + "：远端文件为空，已跳过");
                        continue;
                    }
                    GachaImportResult imported = _service.ImportJson(json);
                    added += imported.Added;
                    result.AccountsPulled++;
                    result.Details.Add(GachaRules.MaskUid(uid) + "：远端 " + imported.Received + " 条，新增 " + imported.Added + " 条");
                }
                result.RecordsAdded = added;

                // Re-read the archive after merging, then push every local account.
                GachaArchive archive = _service.LoadArchive();
                EnsureCollection(BaseUrl() + "/records");
                foreach (GachaAccount account in archive.Accounts.OrderBy(a => a.Uid, StringComparer.Ordinal))
                {
                    Dictionary<string, object> native = GachaService.NativeExport(account);
                    byte[] bytes = new UTF8Encoding(false).GetBytes(JsonCodec.Stringify(native));
                    WebDavResponse put = Send("PUT", RecordUrl(account.Uid), bytes, "application/json; charset=utf-8");
                    if (!IsSuccess(put.StatusCode))
                        throw new GachaException("上传 " + GachaRules.MaskUid(account.Uid) + " 失败：" + DescribeHttpError(put.StatusCode));
                    result.AccountsPushed++;
                }

                WriteManifest(archive);
                result.Success = true;
                result.Message = "同步完成：拉取 " + result.AccountsPulled + " 个账号，本地新增 " + added +
                    " 条记录，上传 " + result.AccountsPushed + " 个账号。";
                Log("WEBDAV sync ok pulled=" + result.AccountsPulled + " added=" + added + " pushed=" + result.AccountsPushed);
            }
            catch (GachaException ex) { result.Message = ex.Message; }
            catch (Exception ex) { result.Message = "WebDAV 同步失败：" + ex.Message; }
            return result;
        }

        /// <summary>
        /// Restores from the remote archive into this machine. Uses the same union
        /// merge as Sync, so existing local records are preserved.
        /// </summary>
        public WebDavSyncResult Restore()
        {
            WebDavSyncResult result = new WebDavSyncResult();
            try
            {
                string manifestJson = GetText(ManifestUrl());
                if (String.IsNullOrEmpty(manifestJson))
                {
                    result.Message = "远端没有可恢复的抽卡档案（manifest.json 不存在）。";
                    return result;
                }
                List<string> uids = ParseManifestUids(manifestJson);
                if (uids.Count == 0)
                {
                    result.Message = "远端档案中没有账号记录。";
                    return result;
                }
                int added = 0;
                foreach (string uid in uids)
                {
                    string json = GetText(RecordUrl(uid));
                    if (String.IsNullOrEmpty(json)) continue;
                    GachaImportResult imported = _service.ImportJson(json);
                    added += imported.Added;
                    result.AccountsPulled++;
                    result.Details.Add(GachaRules.MaskUid(uid) + "：新增 " + imported.Added + " 条");
                }
                result.RecordsAdded = added;
                result.Success = true;
                result.Message = "恢复完成：从远端读取 " + result.AccountsPulled + " 个账号，本地新增 " + added + " 条记录（原有记录已保留）。";
                Log("WEBDAV restore ok accounts=" + result.AccountsPulled + " added=" + added);
            }
            catch (GachaException ex) { result.Message = ex.Message; }
            catch (Exception ex) { result.Message = "WebDAV 恢复失败：" + ex.Message; }
            return result;
        }

        private void EnsureCollection(string url)
        {
            WebDavResponse r = Send("MKCOL", url, null, null);
            if (!IsSuccess(r.StatusCode) && r.StatusCode != 405)
            {
                // Some servers reject MKCOL with 409 when a parent is missing; make sure
                // the whole tree exists, then retry once.
                EnsureDirectories(BaseUrl());
                r = Send("MKCOL", url, null, null);
                if (!IsSuccess(r.StatusCode) && r.StatusCode != 405)
                    throw new GachaException("无法创建远端 records 目录：" + DescribeHttpError(r.StatusCode));
            }
        }

        private string GetText(string url)
        {
            WebDavResponse r = Send("GET", url, null, null);
            if (r.StatusCode == 404) return "";
            if (!IsSuccess(r.StatusCode)) throw new GachaException("读取 " + url + " 失败：" + DescribeHttpError(r.StatusCode));
            return r.Body;
        }

        private static List<string> ParseManifestUids(string manifestJson)
        {
            List<string> result = new List<string>();
            if (String.IsNullOrWhiteSpace(manifestJson)) return result;
            IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(manifestJson), "远端清单");
            foreach (object item in JsonCodec.Array(root.ContainsKey("accounts") ? root["accounts"] : null, "远端账号"))
            {
                IDictionary<string, object> obj = item as IDictionary<string, object>;
                if (obj == null) continue;
                string uid = JsonCodec.Str(obj, "uid");
                if (!String.IsNullOrWhiteSpace(uid) && !result.Contains(uid)) result.Add(uid);
            }
            return result;
        }

        private void WriteManifest(GachaArchive archive)
        {
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["schema"] = ManifestSchema;
            root["version"] = 1;
            root["updatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            root["app"] = "WuWa Switch";
            List<object> accounts = new List<object>();
            foreach (GachaAccount account in archive.Accounts.OrderBy(a => a.Uid, StringComparer.Ordinal))
            {
                Dictionary<string, object> entry = new Dictionary<string, object>();
                entry["uid"] = account.Uid;
                entry["records"] = account.Records.Count;
                entry["file"] = "records/" + EncodeFile(account.Uid);
                accounts.Add(entry);
            }
            root["accounts"] = accounts;
            byte[] bytes = new UTF8Encoding(false).GetBytes(JsonCodec.Stringify(root));
            WebDavResponse r = Send("PUT", ManifestUrl(), bytes, "application/json; charset=utf-8");
            if (!IsSuccess(r.StatusCode))
                throw new GachaException("上传 manifest.json 失败：" + DescribeHttpError(r.StatusCode));
        }
    }
}
