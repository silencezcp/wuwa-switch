using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace WuWaSwitch
{
    public class GachaException : Exception
    {
        public GachaException(string message) : base(message) { }
        public GachaException(string message, Exception inner) : base(message, inner) { }
    }

    public sealed class GachaApiException : GachaException
    {
        public int Code;
        public GachaApiException(int code, string message) : base(message) { Code = code; }
    }

    internal static class JsonCodec
    {
        public static JavaScriptSerializer Serializer()
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = Int32.MaxValue;
            serializer.RecursionLimit = 80;
            return serializer;
        }

        public static object Parse(string json)
        {
            try { return Serializer().DeserializeObject(json); }
            catch (Exception ex) { throw new GachaException("JSON 格式无法解析：" + ex.Message, ex); }
        }

        public static string Stringify(object value)
        {
            return Serializer().Serialize(value);
        }

        public static IDictionary<string, object> Object(object value, string what)
        {
            IDictionary<string, object> obj = value as IDictionary<string, object>;
            if (obj == null) throw new GachaException(what + "不是 JSON 对象。");
            return obj;
        }

        public static IEnumerable<object> Array(object value, string what)
        {
            if (value == null) return new object[0];
            IEnumerable enumerable = value as IEnumerable;
            if (enumerable == null || value is string || value is IDictionary<string, object>)
                throw new GachaException(what + "不是 JSON 数组。");
            List<object> list = new List<object>();
            foreach (object item in enumerable) list.Add(item);
            return list;
        }

        public static bool Has(IDictionary<string, object> obj, string key)
        {
            return obj.ContainsKey(key) && obj[key] != null;
        }

        public static string Str(IDictionary<string, object> obj, string key)
        {
            object value;
            if (!obj.TryGetValue(key, out value) || value == null) return "";
            if (value is string) return (string)value;
            if (value is IDictionary<string, object> || value is IEnumerable) return "";
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        public static long Long(IDictionary<string, object> obj, string key, bool required)
        {
            object value;
            if (!obj.TryGetValue(key, out value) || value == null || (value is string && ((string)value).Trim().Length == 0))
            {
                if (required) throw new GachaException("记录缺少字段 " + key + "。");
                return 0;
            }
            try
            {
                if (value is string) return Int64.Parse(((string)value).Trim(), CultureInfo.InvariantCulture);
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                if (required) throw new GachaException("字段 " + key + " 不是有效整数。");
                return 0;
            }
        }

        public static int Int(IDictionary<string, object> obj, string key, bool required)
        {
            long value = Long(obj, key, required);
            if (value < Int32.MinValue || value > Int32.MaxValue) throw new GachaException("字段 " + key + " 超出整数范围。");
            return (int)value;
        }
    }

    public static class GachaPools
    {
        private static readonly Dictionary<int, string> ApiNameById = new Dictionary<int, string>
        {
            {1,"角色精准调谐"},{2,"武器精准调谐"},{3,"角色常驻调谐"},{4,"武器常驻调谐"},
            {5,"新手调谐"},{6,"新手自选调谐"},{7,"新手自选调谐（感恩定向调谐）"},
            {8,"角色新旅调谐"},{9,"武器新旅调谐"},{10,"角色联动调谐"},{11,"武器联动调谐"},
            {12,"角色忆旅调谐"},{13,"武器忆旅调谐"}
        };
        private static readonly Dictionary<int, string> DisplayById = new Dictionary<int, string>
        {
            {1,"角色活动唤取"},{2,"武器活动唤取"},{3,"角色常驻唤取"},{4,"武器常驻唤取"},
            {5,"新手唤取"},{6,"新手自选唤取"},{7,"新手自选唤取"},
            {8,"角色新旅唤取"},{9,"武器新旅唤取"},{10,"角色联动唤取"},{11,"武器联动唤取"},
            {12,"角色忆旅唤取"},{13,"武器忆旅唤取"}
        };
        private static readonly Dictionary<string, int> IdByName = BuildNameIndex();
        public const int MinimumPoolId = 1;
        public const int MaximumPoolId = 13;

        private static Dictionary<string, int> BuildNameIndex()
        {
            Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<int, string> pair in ApiNameById)
            {
                map[pair.Value] = pair.Key;
                map[DisplayById[pair.Key]] = pair.Key;
            }
            // Older official responses used these names for the permanent banners.
            map["角色调谐（常驻池）"] = 3;
            map["武器调谐（常驻池）"] = 4;
            map["角色精准调谐（活动池）"] = 1;
            map["武器精准调谐（活动池）"] = 2;
            return map;
        }

        public static bool IsKnown(int id) { return id >= MinimumPoolId && id <= MaximumPoolId; }
        public static string ApiName(int id) { string n; return ApiNameById.TryGetValue(id, out n) ? n : "未知卡池"; }
        public static string DisplayName(int id) { string n; return DisplayById.TryGetValue(id, out n) ? n : "未知卡池"; }
        public static string DisplayNameForRecord(GachaRecord record)
        {
            int id;
            if (Int32.TryParse(record.PoolId, out id) && DisplayById.ContainsKey(id)) return DisplayById[id];
            return String.IsNullOrEmpty(record.PoolName) ? "未知卡池" : record.PoolName;
        }

        public static int ResolveName(string rawName, int fallbackId)
        {
            string key = (rawName ?? "").Trim();
            int id;
            if (IdByName.TryGetValue(key, out id)) return id;
            return IsKnown(fallbackId) ? fallbackId : 0;
        }
    }

    public sealed class GachaRecord
    {
        public string PoolId;
        public string PoolName;
        public long ResourceId;
        public int Quality;
        public string ResourceType;
        public string Name;
        public int Count;
        public string Time;
        public int Occurrence;
        public string Fingerprint;
    }

    public sealed class GachaAccount
    {
        public string Uid;
        public string Region;
        public List<GachaRecord> Records = new List<GachaRecord>();
        public string LastSyncAt;
        public string LastAttemptAt;
        public string LastSyncStatus;
        public string LastError;
    }

    public sealed class GachaArchive
    {
        public List<GachaAccount> Accounts = new List<GachaAccount>();
        public GachaAccount Find(string uid)
        {
            return Accounts.FirstOrDefault(a => String.Equals(a.Uid, uid, StringComparison.Ordinal));
        }
        public GachaAccount GetOrCreate(string uid)
        {
            GachaAccount account = Find(uid);
            if (account == null)
            {
                account = new GachaAccount();
                account.Uid = uid;
                account.Region = GachaRules.RegionFromUid(uid);
                Accounts.Add(account);
            }
            return account;
        }
    }

    public static class GachaRules
    {
        public static string RegionFromUid(string uid)
        {
            return !String.IsNullOrEmpty(uid) && uid[0] == '1' ? "cn" : "global";
        }
        public static string RegionName(string region) { return region == "cn" ? "国服" : "国际服"; }
        public static string MaskUid(string uid)
        {
            if (String.IsNullOrEmpty(uid) || uid.Length <= 3) return uid ?? "";
            return "***" + uid.Substring(uid.Length - 3);
        }
    }

    public static class GachaRecords
    {
        public static string Fingerprint(string uid, GachaRecord record)
        {
            string source = uid + "|" + record.PoolId + "|" + record.Time + "|" + record.ResourceId + "|" +
                record.Quality + "|" + record.Count;
            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(source));
                StringBuilder text = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        public static List<GachaRecord> Prepare(string uid, IEnumerable<GachaRecord> records)
        {
            List<GachaRecord> list = new List<GachaRecord>();
            Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (GachaRecord record in records)
            {
                Validate(record);
                record.Fingerprint = Fingerprint(uid, record);
                int occurrence;
                seen.TryGetValue(record.Fingerprint, out occurrence);
                record.Occurrence = occurrence;
                seen[record.Fingerprint] = occurrence + 1;
                list.Add(record);
            }
            return list;
        }

        private static void Validate(GachaRecord record)
        {
            if (record == null) throw new GachaException("记录为空。");
            int poolId;
            if (String.IsNullOrEmpty(record.PoolId) || !Int32.TryParse(record.PoolId, out poolId) || !GachaPools.IsKnown(poolId))
                throw new GachaException("记录包含未知卡池：" + (record.PoolId ?? ""));
            if (record.ResourceId <= 0) throw new GachaException("记录缺少有效资源 ID。");
            if (record.Quality < 1 || record.Quality > 5) throw new GachaException("记录星级不在 1–5 范围内。");
            if (record.Count <= 0) throw new GachaException("记录数量必须大于 0。");
            if (String.IsNullOrWhiteSpace(record.Name)) throw new GachaException("记录缺少名称。");
            DateTime parsed;
            if (!DateTime.TryParseExact(record.Time, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                throw new GachaException("记录时间格式无效：" + (record.Time ?? ""));
            if (record.PoolName == null) record.PoolName = GachaPools.ApiName(poolId);
            if (record.ResourceType == null) record.ResourceType = "";
        }

        public static int Merge(GachaAccount account, IEnumerable<GachaRecord> incoming)
        {
            List<GachaRecord> prepared = Prepare(account.Uid, incoming);
            Dictionary<string, int> existing = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (GachaRecord record in account.Records)
            {
                if (String.IsNullOrEmpty(record.Fingerprint)) record.Fingerprint = Fingerprint(account.Uid, record);
                int count;
                existing.TryGetValue(record.Fingerprint, out count);
                if (record.Occurrence + 1 > count) existing[record.Fingerprint] = record.Occurrence + 1;
            }
            int added = 0;
            foreach (IGrouping<string, GachaRecord> group in prepared.GroupBy(r => r.Fingerprint, StringComparer.Ordinal))
            {
                int have;
                existing.TryGetValue(group.Key, out have);
                int wanted = group.Max(r => r.Occurrence) + 1;
                if (wanted > have)
                {
                    foreach (GachaRecord record in group.Where(r => r.Occurrence >= have))
                    {
                        account.Records.Add(record);
                        added++;
                    }
                    existing[group.Key] = wanted;
                }
            }
            Sort(account.Records);
            return added;
        }

        public static void Sort(List<GachaRecord> records)
        {
            records.Sort(delegate(GachaRecord a, GachaRecord b)
            {
                int c = String.CompareOrdinal(a.Time, b.Time);
                if (c != 0) return c;
                int pa, pb;
                Int32.TryParse(a.PoolId, out pa); Int32.TryParse(b.PoolId, out pb);
                c = pa.CompareTo(pb);
                if (c != 0) return c;
                c = a.ResourceId.CompareTo(b.ResourceId);
                if (c != 0) return c;
                return a.Occurrence.CompareTo(b.Occurrence);
            });
        }
    }

    public sealed class GachaAccountStats
    {
        public int TotalPulls;
        public int FiveStars;
        public int FourStars;
        public string Earliest;
        public string Latest;
        public Dictionary<int, int> ByPool = new Dictionary<int, int>();
        public List<GachaRecord> RecentFiveStars = new List<GachaRecord>();
        public double FiveStarPercent { get { return TotalPulls == 0 ? 0 : FiveStars * 100.0 / TotalPulls; } }

        public static GachaAccountStats Compute(GachaAccount account)
        {
            GachaAccountStats stats = new GachaAccountStats();
            if (account == null) return stats;
            foreach (GachaRecord record in account.Records)
            {
                stats.TotalPulls += record.Count;
                if (record.Quality == 5) stats.FiveStars += record.Count;
                if (record.Quality == 4) stats.FourStars += record.Count;
                int pool;
                if (Int32.TryParse(record.PoolId, out pool))
                {
                    int count;
                    stats.ByPool.TryGetValue(pool, out count);
                    stats.ByPool[pool] = count + record.Count;
                }
                if (stats.Earliest == null || String.CompareOrdinal(record.Time, stats.Earliest) < 0) stats.Earliest = record.Time;
                if (stats.Latest == null || String.CompareOrdinal(record.Time, stats.Latest) > 0) stats.Latest = record.Time;
            }
            stats.RecentFiveStars = account.Records.Where(r => r.Quality == 5)
                .OrderByDescending(r => r.Time, StringComparer.Ordinal).ThenByDescending(r => r.ResourceId).Take(8).ToList();
            return stats;
        }
    }

    public sealed class GachaOwnedFiveStar
    {
        public string Name;
        public string ResourceType;
        public long ResourceId;
        public int Count;
        public string FirstTime;
        public string LastTime;
        internal int Order;
        public bool IsWeapon { get { return GachaIcons.IsWeapon(ResourceType); } }
    }

    public sealed class GachaFiveStarPull
    {
        public GachaRecord Record;
        public int PoolId;
        public int Pity;
        /// <summary>0 = all, 1 = event character, 2 = event weapon, 3 = permanent, 4 = novice / other.</summary>
        public int Category;
        public bool IsLoss;
        public bool IsUp;
        public bool IsWeapon { get { return GachaIcons.IsWeapon(Record.ResourceType); } }
    }

    /// <summary>Current pad (unspent pity) of one pool plus the time of that pool's newest record.</summary>
    public sealed class GachaPoolPad
    {
        public int PoolId;
        public int Pulls;
        public string LastTime;
    }

    /// <summary>
    /// Derived pull analysis for the archive UI: per-pool pity counters reset on each
    /// five star, 50/50 loss tracking (a lost 50/50 guarantees the next event five star),
    /// and owned character / weapon aggregation for the artwork gallery.
    /// </summary>
    public sealed class GachaInsights
    {
        public const int CategoryAll = 0;
        public const int CategoryEventCharacter = 1;
        public const int CategoryEventWeapon = 2;
        public const int CategoryPermanent = 3;
        public const int CategoryOther = 4;

        public GachaAccountStats Basic = new GachaAccountStats();
        public readonly List<GachaFiveStarPull> FiveStarPulls = new List<GachaFiveStarPull>();
        public readonly List<GachaOwnedFiveStar> Owned = new List<GachaOwnedFiveStar>();
        /// <summary>Current unspent pity per pool: pulls made since the newest five star in that pool.</summary>
        public readonly Dictionary<int, int> CurrentPity = new Dictionary<int, int>();
        /// <summary>Every pool with records, ordered by newest record first (ties: larger pad first).</summary>
        public readonly List<GachaPoolPad> PoolPads = new List<GachaPoolPad>();
        /// <summary>Pool of the newest record (any quality); 0 when the account has no records.</summary>
        public int LatestPoolId;
        /// <summary>Current pity of the newest record's pool (0 when that record is itself a five star).</summary>
        public int LatestPity;
        public double AveragePity;
        public int MinPity;
        public int MaxPity;
        public int UpCount;
        public int LossCount;
        public int Up5050Count;
        /// <summary>50/50 win rate percent; -1 when no 50/50 attempts can be identified.</summary>
        public double UpRatePercent = -1;
        public double AverageUpCharacterPulls = -1;
        public double AverageUpWeaponPulls = -1;
        public string RankTitle = "尚未出金";

        public GachaFiveStarPull Latest { get { return FiveStarPulls.Count == 0 ? null : FiveStarPulls[FiveStarPulls.Count - 1]; } }
        public int OwnedCharacters { get { return Owned.Count(o => !o.IsWeapon); } }
        public int OwnedWeapons { get { return Owned.Count(o => o.IsWeapon); } }

        /// <summary>
        /// Pick the pool whose current pad represents a history category tab: the most recently
        /// pulled pool in that category that still has unspent pity, falling back to the newest pool.
        /// CategoryAll considers every pool. Returns null when the category has no records.
        /// </summary>
        public GachaPoolPad PadForCategory(int category)
        {
            GachaPoolPad fallback = null;
            foreach (GachaPoolPad pad in PoolPads)
            {
                if (category != CategoryAll && CategoryOf(pad.PoolId) != category) continue;
                if (fallback == null) fallback = pad;
                if (pad.Pulls > 0) return pad;
            }
            return fallback;
        }

        private static readonly HashSet<string> StandardCharacters = new HashSet<string>(StringComparer.Ordinal)
        {
            "卡卡罗", "鉴心", "安可", "维里奈", "凌阳"
        };
        private static readonly HashSet<string> StandardWeapons = new HashSet<string>(StringComparer.Ordinal)
        {
            "千古洑流", "停驻之烟", "浩境粼光", "擎渊怒涛", "漪澜浮录"
        };

        public static bool IsStandardName(string name)
        {
            string key = NameKey(name);
            return StandardCharacters.Contains(key) || StandardWeapons.Contains(key);
        }

        private static string NameKey(string name)
        {
            if (String.IsNullOrEmpty(name)) return "";
            StringBuilder text = new StringBuilder(name.Length);
            foreach (char raw in name.Trim())
            {
                char ch = raw;
                switch (ch)
                {
                    case '羅': ch = '罗'; break;
                    case '鑒': ch = '鉴'; break;
                    case '維': ch = '维'; break;
                    case '淵': ch = '渊'; break;
                    case '濤': ch = '涛'; break;
                    case '錄': ch = '录'; break;
                    case '駐': ch = '驻'; break;
                    case '煙': ch = '烟'; break;
                }
                if (Char.IsWhiteSpace(ch) || ch == '·' || ch == '•' || ch == '・' || ch == '-' || ch == '_' ||
                    ch == '「' || ch == '」' || ch == '『' || ch == '』')
                    continue;
                text.Append(ch);
            }
            return text.ToString();
        }

        /// <summary>Maps a pool id to the filter tabs used by the archive (all/role/weapon/permanent/other).</summary>
        public static int CategoryOf(int poolId)
        {
            switch (poolId)
            {
                case 1: case 8: case 10: case 12: return CategoryEventCharacter;
                case 2: case 9: case 11: case 13: return CategoryEventWeapon;
                case 3: case 4: return CategoryPermanent;
                case 5: case 6: case 7: return CategoryOther;
                default: return CategoryOther;
            }
        }

        public static GachaInsights Compute(GachaAccount account)
        {
            GachaInsights insights = new GachaInsights();
            insights.Basic = GachaAccountStats.Compute(account);
            if (account == null) return insights;

            Dictionary<int, int> pity = new Dictionary<int, int>();
            Dictionary<int, string> lastTime = new Dictionary<int, string>();
            Dictionary<int, bool> guaranteed = new Dictionary<int, bool>();
            Dictionary<string, GachaOwnedFiveStar> owned = new Dictionary<string, GachaOwnedFiveStar>(StringComparer.Ordinal);
            int ownedOrder = 0;
            int latestPool = 0;
            List<GachaOwnedFiveStar> ownedOrderList = new List<GachaOwnedFiveStar>();

            IEnumerable<GachaRecord> ordered = account.Records
                .OrderBy(r => r.Time, StringComparer.Ordinal)
                .ThenBy(r => { int p; return Int32.TryParse(r.PoolId, out p) ? p : 99; })
                .ThenBy(r => r.Occurrence)
                .ThenBy(r => r.ResourceId);
            foreach (GachaRecord record in ordered)
            {
                int pool;
                if (!Int32.TryParse(record.PoolId, out pool)) pool = 0;
                int count = Math.Max(1, record.Count);
                int current;
                pity.TryGetValue(pool, out current);
                current += count;
                pity[pool] = current;
                lastTime[pool] = record.Time ?? "";
                latestPool = pool;
                if (record.Quality != 5) continue;

                GachaFiveStarPull pull = new GachaFiveStarPull();
                pull.Record = record;
                pull.PoolId = pool;
                pull.Pity = current;
                pull.Category = CategoryOf(pool);
                bool standard = IsStandardName(record.Name);
                bool eventPool = pull.Category == CategoryEventCharacter || pull.Category == CategoryEventWeapon;
                pull.IsLoss = pull.Category == CategoryEventCharacter && standard;
                pull.IsUp = eventPool && !standard;
                if (eventPool)
                {
                    // Only character event banners use the 50/50 rule; weapon event
                    // banners guarantee the featured weapon and never count as a loss.
                    if (pull.Category == CategoryEventCharacter)
                    {
                        bool wasGuaranteed;
                        guaranteed.TryGetValue(pool, out wasGuaranteed);
                        if (wasGuaranteed)
                        {
                            guaranteed[pool] = false;
                        }
                        else if (standard)
                        {
                            guaranteed[pool] = true;
                            insights.LossCount++;
                        }
                        else
                        {
                            guaranteed[pool] = false;
                            insights.Up5050Count++;
                        }
                    }
                    if (!standard) insights.UpCount++;
                }
                insights.FiveStarPulls.Add(pull);
                pity[pool] = 0;

                string key = (record.Name ?? "") + "\u0001" + (record.ResourceType ?? "");
                GachaOwnedFiveStar item;
                if (!owned.TryGetValue(key, out item))
                {
                    item = new GachaOwnedFiveStar();
                    item.Name = record.Name;
                    item.ResourceType = record.ResourceType ?? "";
                    item.ResourceId = record.ResourceId;
                    item.Count = 0;
                    item.FirstTime = record.Time;
                    item.LastTime = record.Time;
                    item.Order = ownedOrder++;
                    owned[key] = item;
                    ownedOrderList.Add(item);
                }
                item.Count += record.Count;
                if (String.CompareOrdinal(record.Time, item.FirstTime) < 0) item.FirstTime = record.Time;
                if (String.CompareOrdinal(record.Time, item.LastTime) > 0) item.LastTime = record.Time;
            }

            insights.Owned.AddRange(ownedOrderList.OrderByDescending(o => o.LastTime, StringComparer.Ordinal)
                .ThenBy(o => o.Order));
            insights.LatestPoolId = latestPool;
            int latestPity;
            if (pity.TryGetValue(latestPool, out latestPity)) insights.LatestPity = latestPity;
            foreach (KeyValuePair<int, int> pair in pity)
            {
                if (pair.Value > 0) insights.CurrentPity[pair.Key] = pair.Value;
                GachaPoolPad pad = new GachaPoolPad();
                pad.PoolId = pair.Key;
                pad.Pulls = pair.Value;
                string last;
                lastTime.TryGetValue(pair.Key, out last);
                pad.LastTime = last ?? "";
                insights.PoolPads.Add(pad);
            }
            insights.PoolPads.Sort(delegate(GachaPoolPad a, GachaPoolPad b)
            {
                int byTime = String.CompareOrdinal(b.LastTime, a.LastTime);
                if (byTime != 0) return byTime;
                int byPulls = b.Pulls.CompareTo(a.Pulls);
                return byPulls != 0 ? byPulls : a.PoolId.CompareTo(b.PoolId);
            });
            if (insights.FiveStarPulls.Count > 0)
            {
                int sum = 0, min = Int32.MaxValue, max = 0;
                int upCharSum = 0, upCharCount = 0, upWeaponSum = 0, upWeaponCount = 0;
                foreach (GachaFiveStarPull pull in insights.FiveStarPulls)
                {
                    sum += pull.Pity;
                    if (pull.Pity < min) min = pull.Pity;
                    if (pull.Pity > max) max = pull.Pity;
                    if (pull.IsUp && pull.Category == CategoryEventCharacter) { upCharSum += pull.Pity; upCharCount++; }
                    if (pull.IsUp && pull.Category == CategoryEventWeapon) { upWeaponSum += pull.Pity; upWeaponCount++; }
                }
                insights.AveragePity = sum / (double)insights.FiveStarPulls.Count;
                insights.MinPity = min;
                insights.MaxPity = max;
                if (upCharCount > 0) insights.AverageUpCharacterPulls = upCharSum / (double)upCharCount;
                if (upWeaponCount > 0) insights.AverageUpWeaponPulls = upWeaponSum / (double)upWeaponCount;
                double avg = insights.AveragePity;
                if (avg <= 45) insights.RankTitle = "万里挑一至尊欧皇";
                else if (avg <= 52) insights.RankTitle = "天选欧皇";
                else if (avg <= 60) insights.RankTitle = "小欧皇";
                else if (avg <= 68) insights.RankTitle = "平稳漂泊者";
                else if (avg <= 75) insights.RankTitle = "小非酋";
                else insights.RankTitle = "非酋本酋";
            }
            int attempts = insights.Up5050Count + insights.LossCount;
            insights.UpRatePercent = attempts > 0 ? insights.Up5050Count * 100.0 / attempts : -1;
            return insights;
        }
    }

    public sealed class GachaArchiveStore
    {
        public const string ArchiveSchema = "wuwa-switch-gacha-archive";
        public readonly string RootDir;
        public readonly string DataFile;
        public readonly string BackupDir;

        public GachaArchiveStore(string rootDir)
        {
            RootDir = rootDir;
            DataFile = Path.Combine(rootDir, "gacha-data.json");
            BackupDir = Path.Combine(rootDir, "backups");
        }

        public GachaArchive Load()
        {
            if (!File.Exists(DataFile)) return new GachaArchive();
            string raw;
            try { raw = File.ReadAllText(DataFile, Encoding.UTF8); }
            catch (Exception ex) { throw new GachaException("无法读取抽卡档案：" + ex.Message, ex); }
            IDictionary<string, object> root;
            try { root = JsonCodec.Object(JsonCodec.Parse(raw), "抽卡档案"); }
            catch (GachaException ex) { throw new GachaException("抽卡档案已损坏或不是有效 JSON。请保留 gacha-data.json 并从 backups 恢复。", ex); }
            if (JsonCodec.Str(root, "schema") != ArchiveSchema)
                throw new GachaException("文件不是本工具的抽卡档案。普通导出 JSON 请使用“导入 JSON”。");
            GachaArchive archive = new GachaArchive();
            foreach (object item in JsonCodec.Array(root.ContainsKey("accounts") ? root["accounts"] : null, "accounts"))
            {
                IDictionary<string, object> obj = JsonCodec.Object(item, "账号记录");
                GachaAccount account = new GachaAccount();
                account.Uid = JsonCodec.Str(obj, "uid");
                if (String.IsNullOrEmpty(account.Uid)) throw new GachaException("抽卡档案中存在缺少 UID 的账号。");
                account.Region = JsonCodec.Str(obj, "region");
                if (String.IsNullOrEmpty(account.Region)) account.Region = GachaRules.RegionFromUid(account.Uid);
                account.LastSyncAt = JsonCodec.Str(obj, "lastSyncAt");
                account.LastAttemptAt = JsonCodec.Str(obj, "lastAttemptAt");
                account.LastSyncStatus = JsonCodec.Str(obj, "lastSyncStatus");
                account.LastError = JsonCodec.Str(obj, "lastError");
                List<GachaRecord> rawRecords = new List<GachaRecord>();
                foreach (object row in JsonCodec.Array(obj.ContainsKey("records") ? obj["records"] : null, "records"))
                {
                    IDictionary<string, object> r = JsonCodec.Object(row, "抽卡记录");
                    GachaRecord rec = new GachaRecord();
                    rec.PoolId = JsonCodec.Str(r, "poolId");
                    rec.PoolName = JsonCodec.Str(r, "poolName");
                    rec.ResourceId = JsonCodec.Long(r, "resourceId", true);
                    rec.Quality = JsonCodec.Int(r, "qualityLevel", true);
                    rec.ResourceType = JsonCodec.Str(r, "resourceType");
                    rec.Name = JsonCodec.Str(r, "name");
                    rec.Count = JsonCodec.Int(r, "count", true);
                    rec.Time = JsonCodec.Str(r, "time");
                    rawRecords.Add(rec);
                }
                // Rebuild deterministic occurrence indexes from the restored multiset.
                account.Records = GachaRecords.Prepare(account.Uid, rawRecords);
                GachaRecords.Sort(account.Records);
                archive.Accounts.Add(account);
            }
            return archive;
        }

        public string Save(GachaArchive archive)
        {
            Directory.CreateDirectory(RootDir);
            List<object> accounts = new List<object>();
            foreach (GachaAccount account in archive.Accounts.OrderBy(a => a.Uid, StringComparer.Ordinal))
            {
                Dictionary<string, object> a = new Dictionary<string, object>();
                a["uid"] = account.Uid;
                a["region"] = account.Region;
                a["lastSyncAt"] = account.LastSyncAt ?? "";
                a["lastAttemptAt"] = account.LastAttemptAt ?? "";
                a["lastSyncStatus"] = account.LastSyncStatus ?? "";
                a["lastError"] = account.LastError ?? "";
                List<object> rows = new List<object>();
                foreach (GachaRecord rec in account.Records.OrderBy(r => r.Time, StringComparer.Ordinal)
                    .ThenBy(r => r.PoolId, StringComparer.Ordinal).ThenBy(r => r.ResourceId).ThenBy(r => r.Occurrence))
                {
                    Dictionary<string, object> row = new Dictionary<string, object>();
                    row["poolId"] = rec.PoolId;
                    row["poolName"] = rec.PoolName ?? "";
                    row["resourceId"] = rec.ResourceId;
                    row["qualityLevel"] = rec.Quality;
                    row["resourceType"] = rec.ResourceType ?? "";
                    row["name"] = rec.Name ?? "";
                    row["count"] = rec.Count;
                    row["time"] = rec.Time ?? "";
                    row["occurrence"] = rec.Occurrence;
                    row["fingerprint"] = rec.Fingerprint ?? "";
                    rows.Add(row);
                }
                a["records"] = rows;
                accounts.Add(a);
            }
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["schema"] = ArchiveSchema;
            root["version"] = 1;
            root["updatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            root["accounts"] = accounts;
            string json = JsonCodec.Stringify(root);
            string temp = DataFile + ".tmp";
            byte[] bytes = new UTF8Encoding(false).GetBytes(json);
            using (FileStream fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            string backup = null;
            if (File.Exists(DataFile))
            {
                Directory.CreateDirectory(BackupDir);
                backup = Path.Combine(BackupDir, "gacha-data-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4) + ".json");
                File.Replace(temp, DataFile, backup, true);
                PruneBackups(15);
            }
            else File.Move(temp, DataFile);
            return backup;
        }

        private void PruneBackups(int keep)
        {
            try
            {
                List<FileInfo> files = new DirectoryInfo(BackupDir).GetFiles("gacha-data-*.json")
                    .OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(keep).ToList();
                foreach (FileInfo file in files) file.Delete();
            }
            catch { }
        }
    }

    public sealed class GachaLink
    {
        public string PlayerId;
        public string RecordId;
        public string ServerId;
        public string CardPoolId;
        public string Language;
        public string GachaId;
        public string Region;
        public string RawUrl;
        public string ApiUrl { get { return Region == "cn" ? GachaProtocol.CnApiUrl : GachaProtocol.GlobalApiUrl; } }

        public static GachaLink Parse(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new GachaException("抽卡链接为空。");
            string raw = text.Trim();
            Match match = Regex.Match(raw, @"https?://[^\s""'<>]+", RegexOptions.IgnoreCase);
            if (!match.Success) throw new GachaException("没有找到有效的抽卡链接。请粘贴官方唤取记录网页的完整 URL。");
            raw = match.Value.TrimEnd(')', ']', '}', ',', ';', '。', '，');
            Uri uri;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out uri)) throw new GachaException("抽卡链接格式无效。");
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ParsePairs(values, uri.Query);
            string fragment = uri.Fragment ?? "";
            int question = fragment.IndexOf('?');
            // Cloud links carry a copy in both the ordinary query and the hash; hash wins.
            if (question >= 0) ParsePairs(values, fragment.Substring(question + 1));
            GachaLink link = new GachaLink();
            link.PlayerId = Take(values, "player_id");
            link.RecordId = Take(values, "record_id");
            link.ServerId = Take(values, "svr_id");
            link.CardPoolId = Take(values, "resources_id");
            link.Language = Take(values, "lang");
            link.GachaId = Take(values, "gacha_id");
            if (String.IsNullOrEmpty(link.Language)) link.Language = "zh-Hans";
            if (String.IsNullOrEmpty(link.PlayerId) || String.IsNullOrEmpty(link.RecordId) ||
                String.IsNullOrEmpty(link.ServerId) || String.IsNullOrEmpty(link.CardPoolId))
                throw new GachaException("链接缺少必要参数（player_id、record_id、svr_id、resources_id）。请重新复制完整链接。");
            link.Region = GachaRules.RegionFromUid(link.PlayerId);
            return link;
        }

        private static void ParsePairs(Dictionary<string, string> values, string query)
        {
            if (String.IsNullOrEmpty(query)) return;
            string q = query.TrimStart('?');
            foreach (string piece in q.Split('&'))
            {
                if (piece.Length == 0) continue;
                int eq = piece.IndexOf('=');
                string key = eq < 0 ? piece : piece.Substring(0, eq);
                string value = eq < 0 ? "" : piece.Substring(eq + 1);
                key = Uri.UnescapeDataString(key.Replace("+", " "));
                value = Uri.UnescapeDataString(value.Replace("+", " "));
                values[key] = value;
            }
        }

        private static string Take(Dictionary<string, string> values, string key)
        {
            string v;
            return values.TryGetValue(key, out v) ? v.Trim() : "";
        }
    }

    public interface IGachaTransport
    {
        string Post(string url, string jsonBody, int timeoutMilliseconds);
    }

    public sealed class HttpGachaTransport : IGachaTransport
    {
        public string Post(string url, string jsonBody, int timeoutMilliseconds)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Accept = "application/json";
            request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch/1.0";
            request.Timeout = timeoutMilliseconds;
            request.ReadWriteTimeout = timeoutMilliseconds;
            request.AllowAutoRedirect = true;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            byte[] body = Encoding.UTF8.GetBytes(jsonBody);
            request.ContentLength = body.Length;
            try
            {
                using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream responseStream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(responseStream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null)
                {
                    int status = (int)response.StatusCode;
                    response.Close();
                    throw new GachaException("官方抽卡接口返回 HTTP " + status + "。请稍后重试。", ex);
                }
                if (ex.Status == WebExceptionStatus.Timeout) throw new GachaException("访问官方抽卡接口超时，请检查网络后重试。", ex);
                throw new GachaException("无法连接官方抽卡接口：" + ex.Status, ex);
            }
        }
    }

    public static class GachaProtocol
    {
        public const string CnApiUrl = "https://gmserver-api.aki-game2.com/gacha/record/query";
        public const string GlobalApiUrl = "https://gmserver-api.aki-game2.net/gacha/record/query";

        public static string BuildRequest(GachaLink link, int poolId)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["playerId"] = link.PlayerId;
            body["recordId"] = link.RecordId;
            body["cardPoolId"] = link.CardPoolId;
            body["serverId"] = link.ServerId;
            body["languageCode"] = link.Language;
            body["cardPoolType"] = poolId.ToString(CultureInfo.InvariantCulture);
            return JsonCodec.Stringify(body);
        }

        public static List<GachaRecord> ParseResponse(string json, int requestedPoolId)
        {
            IDictionary<string, object> root;
            try { root = JsonCodec.Object(JsonCodec.Parse(json), "官方接口响应"); }
            catch (GachaException ex) { throw new GachaException("官方接口返回了无法解析的数据。", ex); }
            if (!root.ContainsKey("code")) throw new GachaException("官方接口响应缺少 code。");
            int code = JsonCodec.Int(root, "code", true);
            string message = JsonCodec.Str(root, "message");
            if (code != 0)
            {
                if (code == -1) throw new GachaApiException(code, "抽卡记录链接已失效。请先在游戏内重新打开「唤取 → 唤取记录」，再回来扫描同步。");
                throw new GachaApiException(code, "官方抽卡接口错误 " + code + (message.Length > 0 ? "：" + message : "") + "。");
            }
            List<GachaRecord> records = new List<GachaRecord>();
            IEnumerable<object> rows = JsonCodec.Array(root.ContainsKey("data") ? root["data"] : null, "官方接口 data");
            foreach (object item in rows)
            {
                IDictionary<string, object> r = JsonCodec.Object(item, "官方抽卡记录");
                GachaRecord rec = new GachaRecord();
                rec.PoolName = JsonCodec.Str(r, "cardPoolType");
                rec.PoolId = GachaPools.ResolveName(rec.PoolName, requestedPoolId).ToString(CultureInfo.InvariantCulture);
                rec.ResourceId = JsonCodec.Long(r, "resourceId", true);
                rec.Quality = JsonCodec.Int(r, "qualityLevel", true);
                rec.ResourceType = JsonCodec.Str(r, "resourceType");
                rec.Name = JsonCodec.Str(r, "name");
                rec.Count = JsonCodec.Int(r, "count", true);
                rec.Time = JsonCodec.Str(r, "time");
                if (String.IsNullOrEmpty(rec.PoolName)) rec.PoolName = GachaPools.ApiName(requestedPoolId);
                records.Add(rec);
            }
            return records;
        }
    }

    public sealed class GachaSyncResult
    {
        public string Uid;
        public string Region;
        public int Received;
        public int Added;
        public int Total;
        public bool Partial;
        public List<string> Warnings = new List<string>();
        public string LastSyncAt;
    }

    public sealed class GachaImportResult
    {
        public int Received;
        public int Added;
        public List<string> Accounts = new List<string>();
        public List<string> Details = new List<string>();
    }

    public sealed class GachaService
    {
        private readonly GachaArchiveStore _store;
        private readonly IGachaTransport _transport;
        private readonly Action<string> _logger;
        public GachaService(GachaArchiveStore store, IGachaTransport transport, Action<string> logger)
        {
            _store = store;
            _transport = transport ?? new HttpGachaTransport();
            _logger = logger;
        }
        public GachaArchiveStore Store { get { return _store; } }
        public GachaArchive LoadArchive() { return _store.Load(); }

        private void Log(string message)
        {
            if (_logger != null) { try { _logger(message); } catch { } }
        }

        public GachaSyncResult SyncFromUrl(string urlText, Action<int, int> progress)
        {
            GachaLink link = GachaLink.Parse(urlText);
            List<GachaRecord> all = new List<GachaRecord>();
            List<string> errors = new List<string>();
            for (int pool = GachaPools.MinimumPoolId; pool <= GachaPools.MaximumPoolId; pool++)
            {
                if (progress != null) progress(pool, GachaPools.MaximumPoolId);
                try
                {
                    string request = GachaProtocol.BuildRequest(link, pool);
                    string response = _transport.Post(link.ApiUrl, request, 15000);
                    List<GachaRecord> rows = GachaProtocol.ParseResponse(response, pool);
                    all.AddRange(rows);
                }
                catch (GachaApiException ex)
                {
                    if (ex.Code == -1) throw new GachaException(ex.Message, ex);
                    errors.Add(GachaPools.DisplayName(pool) + "：" + ex.Message);
                }
                catch (GachaException ex)
                {
                    errors.Add(GachaPools.DisplayName(pool) + "：" + ex.Message);
                }
                if (pool < GachaPools.MaximumPoolId) Thread.Sleep(70);
            }
            if (all.Count == 0 && errors.Count > 0)
                throw new GachaException("未能获取任何抽卡记录。\n" + errors[0]);

            GachaArchive archive = _store.Load();
            GachaAccount account = archive.GetOrCreate(link.PlayerId);
            account.Region = link.Region;
            int added = GachaRecords.Merge(account, all);
            string now = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            account.LastAttemptAt = now;
            if (errors.Count == 0)
            {
                account.LastSyncAt = now;
                account.LastSyncStatus = "complete";
                account.LastError = "";
            }
            else
            {
                account.LastSyncStatus = "partial";
                account.LastError = String.Join("；", errors.Take(4).ToArray());
            }
            _store.Save(archive);
            GachaSyncResult result = new GachaSyncResult();
            result.Uid = link.PlayerId;
            result.Region = link.Region;
            result.Received = all.Count;
            result.Added = added;
            result.Total = account.Records.Count;
            result.Partial = errors.Count > 0;
            result.Warnings.AddRange(errors);
            result.LastSyncAt = account.LastSyncAt;
            Log("GACHA sync " + GachaRules.MaskUid(link.PlayerId) + " region=" + link.Region + " received=" + all.Count +
                " added=" + added + " total=" + account.Records.Count + " partial=" + result.Partial);
            return result;
        }

        public GachaSyncResult SyncLatestFromGameLogs(Action<string> status, Action<int, int> progress)
        {
            if (status != null) status("正在读取并解密游戏日志…");
            List<GachaLogCandidate> candidates = GachaLogScanner.Scan(ManagerOptions.Defaults());
            if (candidates.Count == 0)
                throw new GachaException("未在游戏日志中找到抽卡记录链接。\n\n请先进入游戏，打开「唤取 → 唤取记录」并等页面加载一次，再点击同步（游戏可以保持运行）；如果刚打开过仍失败，可尝试直接粘贴链接同步。");
            GachaLogCandidate newest = candidates[0];
            if (status != null) status("已找到最新链接，正在从官方接口同步卡池…");
            Log("GACHA log link found; sourceRegion=" + newest.Region + " log=" + Path.GetFileName(newest.LogPath));
            return SyncFromUrl(newest.Link.RawUrl, progress);
        }

        public GachaImportResult ImportJson(string json)
        {
            List<GachaImportAccount> parsed = GachaImportParser.Parse(json);
            if (parsed.Count == 0) throw new GachaException("文件中没有可导入的抽卡记录。");
            GachaArchive archive = _store.Load();
            GachaImportResult result = new GachaImportResult();
            foreach (GachaImportAccount incoming in parsed)
            {
                GachaAccount account = archive.GetOrCreate(incoming.Uid);
                account.Region = incoming.Region ?? account.Region;
                int added = GachaRecords.Merge(account, incoming.Records);
                if (account.LastSyncStatus == null) account.LastSyncStatus = "";
                result.Received += incoming.Records.Count;
                result.Added += added;
                result.Accounts.Add(incoming.Uid);
                result.Details.Add(GachaRules.MaskUid(incoming.Uid) + "：读取 " + incoming.Records.Count + "，新增 " + added + "，现有 " + account.Records.Count);
            }
            _store.Save(archive);
            Log("GACHA import received=" + result.Received + " added=" + result.Added + " accounts=" + result.Accounts.Count);
            return result;
        }

        public string BuildAccountExport(string uid)
        {
            GachaArchive archive = _store.Load();
            GachaAccount account = archive.Find(uid);
            if (account == null) throw new GachaException("档案中没有该 UID。");
            Dictionary<string, object> root = NativeExport(account);
            return JsonCodec.Stringify(root);
        }

        public string BuildBundleExport()
        {
            GachaArchive archive = _store.Load();
            if (archive.Accounts.Count == 0) throw new GachaException("还没有可导出的抽卡记录。");
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["schema"] = "wuwa-switch-gacha-bundle";
            root["version"] = 1;
            root["exportedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            root["note"] = "Portable pull records. Contains UID and pull data only; never contains login tokens or gacha URLs.";
            List<object> accounts = new List<object>();
            foreach (GachaAccount account in archive.Accounts.OrderBy(a => a.Uid, StringComparer.Ordinal))
                accounts.Add(NativeExport(account));
            root["accounts"] = accounts;
            return JsonCodec.Stringify(root);
        }

        public int ExportAccount(string uid, string path)
        {
            GachaArchive archive = _store.Load();
            GachaAccount account = archive.Find(uid);
            if (account == null) throw new GachaException("档案中没有该 UID。");
            WriteExport(path, JsonCodec.Stringify(NativeExport(account)));
            Log("GACHA export account " + GachaRules.MaskUid(uid) + " records=" + account.Records.Count);
            return account.Records.Count;
        }

        public int ExportAll(string path)
        {
            string json = BuildBundleExport();
            WriteExport(path, json);
            GachaArchive archive = LoadArchive();
            int total = archive.Accounts.Sum(a => a.Records.Count);
            Log("GACHA export bundle accounts=" + archive.Accounts.Count + " records=" + total);
            return total;
        }

        private static void WriteExport(string path, string json)
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch (Exception ex) { throw new GachaException("无法写入导出文件：" + ex.Message, ex); }
        }

        public static Dictionary<string, object> NativeExport(GachaAccount account)
        {
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["uid"] = account.Uid;
            for (int pool = GachaPools.MinimumPoolId; pool <= GachaPools.MaximumPoolId; pool++)
            {
                List<object> rows = new List<object>();
                foreach (GachaRecord record in account.Records.Where(r => r.PoolId == pool.ToString(CultureInfo.InvariantCulture))
                    .OrderBy(r => r.Time, StringComparer.Ordinal).ThenBy(r => r.ResourceId).ThenBy(r => r.Occurrence))
                {
                    Dictionary<string, object> row = new Dictionary<string, object>();
                    row["cardPoolType"] = String.IsNullOrEmpty(record.PoolName) ? GachaPools.ApiName(pool) : record.PoolName;
                    row["resourceId"] = record.ResourceId;
                    row["qualityLevel"] = record.Quality;
                    row["resourceType"] = record.ResourceType ?? "";
                    row["name"] = record.Name;
                    row["count"] = record.Count;
                    row["time"] = record.Time;
                    rows.Add(row);
                }
                root[pool.ToString(CultureInfo.InvariantCulture)] = rows;
            }
            return root;
        }
    }

    internal sealed class GachaImportAccount
    {
        public string Uid;
        public string Region;
        public List<GachaRecord> Records = new List<GachaRecord>();
    }

    internal static class GachaImportParser
    {
        public static List<GachaImportAccount> Parse(string json)
        {
            if (String.IsNullOrWhiteSpace(json)) throw new GachaException("导入内容为空。");
            object parsed = JsonCodec.Parse(json);
            List<GachaImportAccount> result = new List<GachaImportAccount>();
            IDictionary<string, object> root = JsonCodec.Object(parsed, "导入文件");
            string schema = JsonCodec.Str(root, "schema");
            if (schema == "wuwa-switch-gacha-bundle" || schema == GachaArchiveStore.ArchiveSchema)
            {
                IEnumerable<object> accounts = JsonCodec.Array(root.ContainsKey("accounts") ? root["accounts"] : null, "accounts");
                foreach (object a in accounts)
                {
                    IDictionary<string, object> obj = JsonCodec.Object(a, "账号");
                    if (schema == GachaArchiveStore.ArchiveSchema)
                        result.Add(ParseArchiveAccount(obj));
                    else
                        result.Add(ParseNative(obj));
                }
                return result;
            }
            if (root.ContainsKey("info") && root.ContainsKey("list"))
                return new List<GachaImportAccount> { ParseWaveTools(root) };
            if (root.ContainsKey("uid"))
                return new List<GachaImportAccount> { ParseNative(root) };
            throw new GachaException("无法识别的 JSON 格式。支持本工具导出、wuwa-gacha-tool 原生格式 {uid,\"1\":[...]}、WaveTools {info:{uid},list:[...]}。");
        }

        private static GachaImportAccount ParseArchiveAccount(IDictionary<string, object> obj)
        {
            GachaImportAccount account = new GachaImportAccount();
            account.Uid = JsonCodec.Str(obj, "uid");
            account.Region = JsonCodec.Str(obj, "region");
            ValidateUid(account.Uid);
            foreach (object row in JsonCodec.Array(obj.ContainsKey("records") ? obj["records"] : null, "records"))
            {
                IDictionary<string, object> r = JsonCodec.Object(row, "抽卡记录");
                GachaRecord rec = new GachaRecord();
                rec.PoolId = JsonCodec.Str(r, "poolId");
                rec.PoolName = JsonCodec.Str(r, "poolName");
                rec.ResourceId = JsonCodec.Long(r, "resourceId", true);
                rec.Quality = JsonCodec.Int(r, "qualityLevel", true);
                rec.ResourceType = JsonCodec.Str(r, "resourceType");
                rec.Name = JsonCodec.Str(r, "name");
                rec.Count = JsonCodec.Int(r, "count", true);
                rec.Time = JsonCodec.Str(r, "time");
                account.Records.Add(rec);
            }
            return account;
        }

        private static GachaImportAccount ParseNative(IDictionary<string, object> root)
        {
            GachaImportAccount account = new GachaImportAccount();
            account.Uid = JsonCodec.Str(root, "uid");
            ValidateUid(account.Uid);
            foreach (KeyValuePair<string, object> pair in root)
            {
                if (String.Equals(pair.Key, "uid", StringComparison.OrdinalIgnoreCase)) continue;
                int keyPool;
                if (!Int32.TryParse(pair.Key, out keyPool) || !GachaPools.IsKnown(keyPool))
                    throw new GachaException("原生导出中包含未知卡池键：" + pair.Key);
                foreach (object row in JsonCodec.Array(pair.Value, "卡池 " + pair.Key))
                {
                    IDictionary<string, object> r = JsonCodec.Object(row, "抽卡记录");
                    GachaRecord rec = new GachaRecord();
                    rec.PoolName = JsonCodec.Str(r, "cardPoolType");
                    rec.PoolId = GachaPools.ResolveName(rec.PoolName, keyPool).ToString(CultureInfo.InvariantCulture);
                    rec.ResourceId = JsonCodec.Long(r, "resourceId", true);
                    rec.Quality = JsonCodec.Int(r, "qualityLevel", true);
                    rec.ResourceType = JsonCodec.Str(r, "resourceType");
                    rec.Name = JsonCodec.Str(r, "name");
                    rec.Count = JsonCodec.Int(r, "count", true);
                    rec.Time = JsonCodec.Str(r, "time");
                    account.Records.Add(rec);
                }
            }
            return account;
        }

        private static GachaImportAccount ParseWaveTools(IDictionary<string, object> root)
        {
            IDictionary<string, object> info = JsonCodec.Object(root["info"], "info");
            GachaImportAccount account = new GachaImportAccount();
            account.Uid = JsonCodec.Str(info, "uid");
            ValidateUid(account.Uid);
            foreach (object item in JsonCodec.Array(root["list"], "list"))
            {
                IDictionary<string, object> row = JsonCodec.Object(item, "WaveTools 记录");
                int pool;
                if (!Int32.TryParse(JsonCodec.Str(row, "gacha_id"), out pool) || !GachaPools.IsKnown(pool))
                    throw new GachaException("WaveTools 记录包含未知 gacha_id：" + JsonCodec.Str(row, "gacha_id"));
                GachaRecord rec = new GachaRecord();
                rec.PoolId = pool.ToString(CultureInfo.InvariantCulture);
                rec.PoolName = JsonCodec.Str(row, "gacha_type");
                if (String.IsNullOrEmpty(rec.PoolName)) rec.PoolName = GachaPools.ApiName(pool);
                rec.ResourceId = JsonCodec.Long(row, "item_id", true);
                rec.Quality = JsonCodec.Int(row, "rank_type", true);
                rec.ResourceType = JsonCodec.Str(row, "item_type");
                rec.Name = JsonCodec.Str(row, "name");
                rec.Count = JsonCodec.Int(row, "count", true);
                rec.Time = JsonCodec.Str(row, "time");
                account.Records.Add(rec);
            }
            return account;
        }

        private static void ValidateUid(string uid)
        {
            if (String.IsNullOrWhiteSpace(uid) || !Regex.IsMatch(uid, @"^\d{5,20}$"))
                throw new GachaException("导入文件缺少有效 uid。");
        }
    }

    public sealed class GachaLogCandidate
    {
        public string LogPath;
        public DateTime LogWriteTime;
        public string Region;
        public GachaLink Link;
    }

    public static class GachaLogScanner
    {
        private static readonly Regex UrlPattern = new Regex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool LooksPlain(byte[] data)
        {
            if (data == null || data.Length == 0) return true;
            int start = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
            if (data.Length - start >= 2 && data[start] == (byte)'[' && data[start + 1] == (byte)'2') return true;
            return Ascii(data, start, 16).StartsWith("Log file open", StringComparison.Ordinal);
        }

        private static string Ascii(byte[] data, int start, int count)
        {
            StringBuilder s = new StringBuilder();
            for (int i = start; i < data.Length && i < start + count; i++) s.Append(data[i] < 128 ? (char)data[i] : '?');
            return s.ToString();
        }

        public static byte[] Decrypt(byte[] data)
        {
            if (data == null || data.Length < 3 || LooksPlain(data)) return data ?? new byte[0];
            byte[] output = new byte[data.Length - 3];
            for (int i = 0; i < output.Length; i++)
            {
                byte b = data[i + 3];
                output[i] = (byte)(b ^ ((b & 1) == 1 ? 0xA5 : 0xEF));
            }
            return output;
        }

        public static List<GachaLink> ExtractLinks(string logText)
        {
            List<GachaLink> result = new List<GachaLink>();
            foreach (Match m in UrlPattern.Matches(logText ?? ""))
            {
                string candidate = m.Value.TrimEnd(')', ']', '}', ',', ';');
                if (candidate.IndexOf("/aki/gacha/index.html", StringComparison.OrdinalIgnoreCase) < 0 &&
                    candidate.IndexOf("record_id=", StringComparison.OrdinalIgnoreCase) < 0) continue;
                try
                {
                    GachaLink link = GachaLink.Parse(candidate);
                    link.RawUrl = candidate;
                    result.Add(link);
                }
                catch { }
            }
            return result;
        }

        public static List<GachaLogCandidate> Scan(ManagerOptions options)
        {
            List<GachaLogCandidate> found = new List<GachaLogCandidate>();
            foreach (Region region in Regions.All)
            {
                string root = Path.Combine(options.SnapshotDir(region), "Client", "Saved", "Logs");
                if (!Directory.Exists(root)) root = Path.Combine(options.LegacySourceDir(region), "Client", "Saved", "Logs");
                if (!Directory.Exists(root)) continue;
                foreach (FileInfo file in new DirectoryInfo(root).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(12))
                {
                    byte[] data;
                    try
                    {
                        using (FileStream stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (MemoryStream memory = new MemoryStream())
                        {
                            stream.CopyTo(memory);
                            data = memory.ToArray();
                        }
                    }
                    catch { continue; }
                    string text;
                    try { text = Encoding.UTF8.GetString(Decrypt(data)); }
                    catch { continue; }
                    List<GachaLink> links = ExtractLinks(text);
                    // Within one log the last occurrence is the most recently opened page.
                    for (int i = links.Count - 1; i >= 0; i--)
                    {
                        GachaLink link = links[i];
                        if (found.Any(c => c.Link.PlayerId == link.PlayerId && c.Link.RecordId == link.RecordId)) continue;
                        GachaLogCandidate candidate = new GachaLogCandidate();
                        candidate.LogPath = file.FullName;
                        candidate.LogWriteTime = file.LastWriteTime;
                        candidate.Region = region == Region.China ? "cn" : "global";
                        candidate.Link = link;
                        found.Add(candidate);
                    }
                }
            }
            return found.OrderByDescending(c => c.LogWriteTime).ToList();
        }
    }
}
