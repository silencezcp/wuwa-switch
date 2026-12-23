using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace WuWaSwitch
{
    /// <summary>One redemption code published for a WuWa server, with its official expiry (when known).</summary>
    public sealed class RedeemCodeEntry
    {
        public string Code = "";
        /// <summary>"cn", "global", or "all".</summary>
        public string Servers = "all";
        /// <summary>Epoch milliseconds UTC, or null when the source gives no deadline (permanent / unknown).</summary>
        public long? ExpiresUtcMs;
        public string PublishedDate = "";
        public string SourceUrl = "";
        public string ExpiryText = "";
        public int Order;

        public DateTime? ExpiresUtc
        {
            get
            {
                if (!ExpiresUtcMs.HasValue) return null;
                try
                {
                    return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                        .AddMilliseconds(ExpiresUtcMs.Value);
                }
                catch { return null; }
            }
        }

        public bool AppliesTo(Region region)
        {
            string s = (Servers ?? "all").ToLowerInvariant();
            return s == "all" || (region == Region.China ? s == "cn" : s == "global");
        }
    }

    public sealed class RedeemCodeSnapshot
    {
        public List<RedeemCodeEntry> Codes = new List<RedeemCodeEntry>();
        public DateTime FetchedUtc = DateTime.MinValue;
        public string Source = "";
        public string Error = "";
    }

    public interface IRedeemCodeTransport
    {
        string Get(string url, int timeoutMilliseconds);
    }

    public sealed class HttpRedeemCodeTransport : IRedeemCodeTransport
    {
        public string Get(string url, int timeoutMilliseconds)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Accept = "text/html,application/xhtml+xml";
            request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch/1.0";
            request.Timeout = timeoutMilliseconds;
            request.ReadWriteTimeout = timeoutMilliseconds;
            request.AllowAutoRedirect = true;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            using (Stream stream = response.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }
    }

    /// <summary>
    /// Reads the official-source code table from wuwawiki.com/codes (separate CN / Global lists
    /// with exact UTC expiry timestamps), keeps an offline cache, and applies the display rule:
    /// hide codes with no deadline and codes expired for 3 days or longer.
    /// </summary>
    public static class RedeemCodeCatalog
    {
        public const string SourceUrl = "https://wuwawiki.com/codes/";
        public const string Schema = "wuwa-switch-redeem-codes";
        private static readonly TimeSpan HideAfterExpiry = TimeSpan.FromDays(3);
        private static readonly Regex StatusAttr = new Regex("data-codes-status=\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CodeTag = new Regex("<code\\s+class=\"cd-code\"[^>]*>([^<]*)</code>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ValidCode = new Regex("^[A-Z0-9_-]{4,40}$", RegexOptions.Compiled);

        public static string CachePath(ManagerOptions options)
        {
            return Path.Combine(options.AppRoot, "redeem-codes.json");
        }

        public static string UnescapeHtml(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            return value.Replace("&quot;", "\"").Replace("&#39;", "'")
                .Replace("&#x27;", "'").Replace("&lt;", "<")
                .Replace("&gt;", ">").Replace("&amp;", "&");
        }

        /// <summary>Parses the page's 1:1 aligned code elements and data-codes-status JSON array.</summary>
        public static RedeemCodeSnapshot ParsePage(string html, DateTime fetchedUtc)
        {
            RedeemCodeSnapshot snap = new RedeemCodeSnapshot();
            snap.FetchedUtc = fetchedUtc;
            snap.Source = SourceUrl;
            if (String.IsNullOrEmpty(html)) { snap.Error = "页面为空。"; return snap; }

            Match attr = StatusAttr.Match(html);
            if (!attr.Success) { snap.Error = "页面未找到兑换码状态数据。"; return snap; }
            List<object> statuses;
            try
            {
                object parsed = JsonCodec.Parse(UnescapeHtml(attr.Groups[1].Value));
                statuses = JsonCodec.Array(parsed, "兑换码状态").ToList();
            }
            catch (Exception ex) { snap.Error = "兑换码状态 JSON 解析失败：" + ex.Message; return snap; }

            List<string> codes = new List<string>();
            foreach (Match codeMatch in CodeTag.Matches(html))
                codes.Add(UnescapeHtml(codeMatch.Groups[1].Value).Trim().ToUpperInvariant());

            int count = Math.Min(codes.Count, statuses.Count);
            for (int i = 0; i < count; i++)
            {
                string code = codes[i];
                if (!ValidCode.IsMatch(code)) continue;
                IDictionary<string, object> row = statuses[i] as IDictionary<string, object>;
                if (row == null) continue;
                RedeemCodeEntry entry = new RedeemCodeEntry();
                entry.Code = code;
                entry.Order = i;
                entry.PublishedDate = JsonCodec.Str(row, "date");
                entry.SourceUrl = JsonCodec.Str(row, "url");
                entry.ExpiryText = JsonCodec.Str(row, "noZone");

                object rawServers;
                if (row.TryGetValue("servers", out rawServers) && rawServers is System.Collections.IEnumerable)
                {
                    List<string> servers = new List<string>();
                    foreach (object item in (System.Collections.IEnumerable)rawServers)
                    {
                        string s = Convert.ToString(item, CultureInfo.InvariantCulture).Trim().ToLowerInvariant();
                        if (s == "cn" || s == "global") servers.Add(s);
                    }
                    entry.Servers = servers.Count == 0 ? "all" :
                        (servers.Contains("cn") && servers.Contains("global") ? "all" : servers[0]);
                }

                object rawExpires;
                if (row.TryGetValue("expires", out rawExpires) && rawExpires != null &&
                    !(rawExpires is string && ((string)rawExpires).Trim().Length == 0))
                {
                    long ms;
                    try { ms = Convert.ToInt64(rawExpires, CultureInfo.InvariantCulture); }
                    catch { ms = 0; }
                    if (ms > 0) entry.ExpiresUtcMs = ms;
                }
                snap.Codes.Add(entry);
            }
            if (snap.Codes.Count == 0) snap.Error = "页面没有可识别的兑换码。";
            return snap;
        }

        public static RedeemCodeSnapshot Fetch(string url, IRedeemCodeTransport transport)
        {
            transport = transport ?? new HttpRedeemCodeTransport();
            return Fetch(url, transport, 12000);
        }

        public static RedeemCodeSnapshot Fetch(string url, IRedeemCodeTransport transport, int timeoutMilliseconds)
        {
            transport = transport ?? new HttpRedeemCodeTransport();
            try
            {
                string html = transport.Get(url, timeoutMilliseconds);
                return ParsePage(html, DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                RedeemCodeSnapshot snap = new RedeemCodeSnapshot();
                snap.FetchedUtc = DateTime.UtcNow;
                snap.Source = url;
                snap.Error = "无法获取兑换码：" + ex.Message;
                return snap;
            }
        }

        public static void Save(string path, RedeemCodeSnapshot snap)
        {
            if (snap == null || snap.Codes.Count == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            List<object> rows = new List<object>();
            foreach (RedeemCodeEntry c in snap.Codes)
            {
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["code"] = c.Code;
                row["servers"] = c.Servers;
                row["expiresUtcMs"] = c.ExpiresUtcMs.HasValue ? (object)c.ExpiresUtcMs.Value : null;
                row["date"] = c.PublishedDate;
                row["url"] = c.SourceUrl;
                row["noZone"] = c.ExpiryText;
                rows.Add(row);
            }
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["schema"] = Schema;
            root["fetchedUtc"] = snap.FetchedUtc.ToString("o", CultureInfo.InvariantCulture);
            root["source"] = snap.Source;
            root["codes"] = rows;
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonCodec.Stringify(root), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        public static RedeemCodeSnapshot Load(string path)
        {
            RedeemCodeSnapshot snap = new RedeemCodeSnapshot();
            if (!File.Exists(path)) return snap;
            try
            {
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(path, Encoding.UTF8)), "兑换码缓存");
                if (JsonCodec.Str(root, "schema") != Schema) return snap;
                DateTime fetched;
                if (DateTime.TryParse(JsonCodec.Str(root, "fetchedUtc"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out fetched))
                    snap.FetchedUtc = fetched;
                snap.Source = JsonCodec.Str(root, "source");
                foreach (object item in JsonCodec.Array(root["codes"], "兑换码列表"))
                {
                    IDictionary<string, object> row = item as IDictionary<string, object>;
                    if (row == null) continue;
                    RedeemCodeEntry entry = new RedeemCodeEntry();
                    entry.Code = JsonCodec.Str(row, "code").Trim().ToUpperInvariant();
                    if (!ValidCode.IsMatch(entry.Code)) continue;
                    entry.Servers = JsonCodec.Str(row, "servers");
                    entry.PublishedDate = JsonCodec.Str(row, "date");
                    entry.SourceUrl = JsonCodec.Str(row, "url");
                    entry.ExpiryText = JsonCodec.Str(row, "noZone");
                    object rawExpires;
                    if (row.TryGetValue("expiresUtcMs", out rawExpires) && rawExpires != null &&
                        !(rawExpires is string && ((string)rawExpires).Trim().Length == 0))
                    {
                        long ms;
                        if (long.TryParse(Convert.ToString(rawExpires, CultureInfo.InvariantCulture), out ms) && ms > 0)
                            entry.ExpiresUtcMs = ms;
                    }
                    snap.Codes.Add(entry);
                }
            }
            catch { }
            return snap;
        }

        /// <summary>User rule: hide permanent / no-deadline codes and codes expired for 3 days or longer.</summary>
        public static bool IsVisible(RedeemCodeEntry entry, DateTime nowUtc)
        {
            if (entry == null) return false;
            DateTime? expires = entry.ExpiresUtc;
            if (!expires.HasValue) return false;
            return (nowUtc - expires.Value) < HideAfterExpiry;
        }

        /// <summary>The most recently published visible code for a server.</summary>
        public static RedeemCodeEntry LatestVisible(RedeemCodeSnapshot snap, Region region, DateTime nowUtc)
        {
            if (snap == null || snap.Codes.Count == 0) return null;
            return snap.Codes
                .Where(c => c != null && c.AppliesTo(region) && IsVisible(c, nowUtc))
                .OrderByDescending(c => c.PublishedDate, StringComparer.Ordinal)
                .ThenByDescending(c => c.ExpiresUtcMs.HasValue ? c.ExpiresUtcMs.Value : 0L)
                .ThenBy(c => c.Order)
                .FirstOrDefault();
        }

        public static string FormatExpiry(RedeemCodeEntry entry, DateTime nowLocal)
        {
            if (entry == null || !entry.ExpiresUtc.HasValue) return "长期有效";
            DateTime deadline = entry.ExpiresUtc.Value.ToLocalTime();
            string when = deadline.ToString("MM-dd HH:mm", CultureInfo.CurrentCulture);
            TimeSpan remaining = deadline - nowLocal;
            if (remaining.TotalSeconds > 0)
            {
                if (remaining.TotalDays >= 1)
                    return "至 " + when + " · 剩" + (int)Math.Floor(remaining.TotalDays) + "天";
                return "至 " + when + " · 剩" + Math.Max(1, (int)Math.Ceiling(remaining.TotalHours)) + "小时";
            }
            int days = (int)Math.Floor((nowLocal - deadline).TotalDays);
            return "已过期" + days + "天 · " + when;
        }
    }
}
