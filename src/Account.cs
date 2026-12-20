using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WuWaSwitch
{
    public sealed class AccountException : Exception
    {
        public AccountException(string message) : base(message) { }
        public AccountException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>Minimal read-only Chromium LevelDB reader for WebView2 Local Storage.</summary>
    public static class LevelDbLocalStorage
    {
        private sealed class LatestValue
        {
            public ulong Sequence;
            public bool Deleted;
            public byte[] Value;
            public string HexKey;
        }

        private static string Hex(byte[] bytes)
        {
            StringBuilder text = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return text.ToString();
        }

        private static int ReadVarInt(byte[] data, ref int pos, int end)
        {
            int result = 0, shift = 0;
            while (pos < end && shift <= 28)
            {
                byte b = data[pos++];
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            throw new InvalidDataException("无效的 varint。");
        }

        private static long ReadVarLong(byte[] data, int pos, int end)
        {
            long result = 0; int shift = 0;
            while (pos < end && shift <= 63)
            {
                byte b = data[pos++];
                result |= (long)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            throw new InvalidDataException("无效的 varint。");
        }

        private static byte[] ReadFileShared(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (MemoryStream memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                return memory.ToArray();
            }
        }

        private static int FileNumber(string path)
        {
            int n;
            return Int32.TryParse(Path.GetFileNameWithoutExtension(path), out n) ? n : 0;
        }

        public static Dictionary<byte[], byte[]> ReadLatest(string directory)
        {
            Dictionary<string, LatestValue> state = new Dictionary<string, LatestValue>(StringComparer.Ordinal);
            if (!Directory.Exists(directory)) return new Dictionary<byte[], byte[]>();
            List<string> files = Directory.GetFiles(directory)
                .Where(f => f.EndsWith(".ldb", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".sst", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                .OrderBy(FileNumber).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string path in files)
            {
                byte[] data;
                try { data = ReadFileShared(path); }
                catch { continue; }
                try
                {
                    if (path.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                        ReadLog(data, state);
                    else
                        ReadTable(data, state);
                }
                catch
                {
                    // WebView may be appending to the WAL. Earlier complete records remain valid.
                }
            }
            Dictionary<byte[], byte[]> result = new Dictionary<byte[], byte[]>(ByteArrayComparer.Instance);
            foreach (LatestValue value in state.Values)
            {
                if (value.Deleted || value.Value == null) continue;
                byte[] key = FromHex(value.HexKey);
                result[key] = value.Value;
            }
            return result;
        }

        private static byte[] FromHex(string hex)
        {
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        private static void Apply(Dictionary<string, LatestValue> state, byte[] key, ulong sequence, bool deleted, byte[] value)
        {
            string id = Hex(key);
            LatestValue existing;
            if (state.TryGetValue(id, out existing) && existing.Sequence >= sequence) return;
            LatestValue next = new LatestValue();
            next.Sequence = sequence; next.Deleted = deleted; next.Value = value; next.HexKey = id;
            state[id] = next;
        }

        private static void ReadLog(byte[] data, Dictionary<string, LatestValue> state)
        {
            const int blockSize = 32768;
            int pos = 0;
            MemoryStream fragments = null;
            while (pos + 7 <= data.Length)
            {
                int blockLeft = blockSize - (pos % blockSize);
                if (blockLeft < 7) { pos += blockLeft; continue; }
                int length = data[pos + 4] | (data[pos + 5] << 8);
                byte type = data[pos + 6];
                pos += 7;
                if (type == 0 && length == 0) { pos += Math.Max(0, blockLeft - 7); continue; }
                if (length > blockLeft - 7 || pos + length > data.Length) break;
                if (type == 1)
                {
                    ApplyWriteBatch(data, pos, length, state);
                }
                else if (type == 2)
                {
                    fragments = new MemoryStream();
                    fragments.Write(data, pos, length);
                }
                else if (type == 3 && fragments != null)
                {
                    fragments.Write(data, pos, length);
                }
                else if (type == 4 && fragments != null)
                {
                    fragments.Write(data, pos, length);
                    byte[] complete = fragments.ToArray();
                    ApplyWriteBatch(complete, 0, complete.Length, state);
                    fragments = null;
                }
                pos += length;
            }
        }

        private static void ApplyWriteBatch(byte[] data, int offset, int length, Dictionary<string, LatestValue> state)
        {
            int pos = offset, end = offset + length;
            if (end - pos < 12) return;
            ulong sequence = BitConverter.ToUInt64(data, pos); pos += 8;
            int count = BitConverter.ToInt32(data, pos); pos += 4;
            for (int i = 0; i < count && pos < end; i++)
            {
                byte tag = data[pos++];
                int keyLength = ReadVarInt(data, ref pos, end);
                if (keyLength < 0 || pos + keyLength > end) return;
                byte[] key = new byte[keyLength];
                Buffer.BlockCopy(data, pos, key, 0, keyLength); pos += keyLength;
                byte[] value = null;
                if (tag == 1)
                {
                    int valueLength = ReadVarInt(data, ref pos, end);
                    if (valueLength < 0 || pos + valueLength > end) return;
                    value = new byte[valueLength];
                    Buffer.BlockCopy(data, pos, value, 0, valueLength); pos += valueLength;
                }
                Apply(state, key, sequence + (ulong)i, tag == 0, value);
            }
        }

        private sealed class BlockEntry
        {
            public byte[] Key;
            public byte[] Value;
        }

        private static List<BlockEntry> ReadBlockEntries(byte[] rawBlock)
        {
            if (rawBlock.Length < 4) throw new InvalidDataException("LevelDB block 太短。");
            int restartCount = BitConverter.ToInt32(rawBlock, rawBlock.Length - 4);
            int dataEnd = rawBlock.Length - 4 - restartCount * 4;
            if (dataEnd < 0) throw new InvalidDataException("LevelDB restart 区无效。");
            List<BlockEntry> entries = new List<BlockEntry>();
            int pos = 0;
            byte[] previous = new byte[0];
            while (pos < dataEnd)
            {
                int shared = ReadVarInt(rawBlock, ref pos, dataEnd);
                int nonShared = ReadVarInt(rawBlock, ref pos, dataEnd);
                int valueLength = ReadVarInt(rawBlock, ref pos, dataEnd);
                if (shared > previous.Length || nonShared < 0 || valueLength < 0 || pos + nonShared + valueLength > dataEnd)
                    throw new InvalidDataException("LevelDB block entry 无效。");
                byte[] key = new byte[shared + nonShared];
                Buffer.BlockCopy(previous, 0, key, 0, shared);
                Buffer.BlockCopy(rawBlock, pos, key, shared, nonShared); pos += nonShared;
                byte[] value = new byte[valueLength];
                Buffer.BlockCopy(rawBlock, pos, value, 0, valueLength); pos += valueLength;
                BlockEntry entry = new BlockEntry(); entry.Key = key; entry.Value = value;
                entries.Add(entry); previous = key;
            }
            return entries;
        }

        private static byte[] ReadBlock(byte[] table, long offset, long size)
        {
            if (offset < 0 || size < 0 || offset + size + 5 > table.Length) throw new InvalidDataException("LevelDB block 范围无效。");
            byte compression = table[offset + size];
            byte[] input = new byte[size];
            Buffer.BlockCopy(table, (int)offset, input, 0, (int)size);
            if (compression == 0) return input;
            if (compression == 1) return SnappyDecompress(input);
            throw new InvalidDataException("LevelDB 使用了不支持的压缩类型。");
        }

        private static void ReadTable(byte[] table, Dictionary<string, LatestValue> state)
        {
            if (table.Length < 48) return;
            int footer = table.Length - 48;
            // Verify the LevelDB table magic.
            byte[] magic = new byte[] { 0x57, 0xFB, 0x80, 0x8B, 0x24, 0x75, 0x47, 0xDB };
            for (int i = 0; i < 8; i++) if (table[table.Length - 8 + i] != magic[i]) return;
            int pos = footer;
            long metaOffset = ReadVarLong(table, pos, footer + 40); pos += VarLen(table, pos, footer + 40);
            long metaSize = ReadVarLong(table, pos, footer + 40); pos += VarLen(table, pos, footer + 40);
            long indexOffset = ReadVarLong(table, pos, footer + 40); pos += VarLen(table, pos, footer + 40);
            long indexSize = ReadVarLong(table, pos, footer + 40);
            List<BlockEntry> indexEntries = ReadBlockEntries(ReadBlock(table, indexOffset, indexSize));
            foreach (BlockEntry indexEntry in indexEntries)
            {
                int p = 0;
                long dataOffset = ReadVarLong(indexEntry.Value, p, indexEntry.Value.Length); p += VarLen(indexEntry.Value, p, indexEntry.Value.Length);
                long dataSize = ReadVarLong(indexEntry.Value, p, indexEntry.Value.Length);
                List<BlockEntry> rows = ReadBlockEntries(ReadBlock(table, dataOffset, dataSize));
                foreach (BlockEntry row in rows)
                {
                    if (row.Key.Length < 8) continue;
                    ulong trailer = BitConverter.ToUInt64(row.Key, row.Key.Length - 8);
                    byte type = (byte)(trailer & 0xFF);
                    ulong sequence = trailer >> 8;
                    byte[] userKey = new byte[row.Key.Length - 8];
                    Buffer.BlockCopy(row.Key, 0, userKey, 0, userKey.Length);
                    Apply(state, userKey, sequence, type == 0, type == 1 ? row.Value : null);
                }
            }
        }

        private static int VarLen(byte[] data, int pos, int end)
        {
            int start = pos;
            while (pos < end && (data[pos++] & 0x80) != 0) { }
            return pos - start;
        }

        private static byte[] SnappyDecompress(byte[] input)
        {
            int pos = 0;
            long lengthLong = ReadVarLong(input, pos, input.Length);
            while (pos < input.Length && (input[pos] & 0x80) != 0) pos++;
            pos++;
            int outputLength = checked((int)lengthLong);
            byte[] output = new byte[outputLength];
            int written = 0;
            while (pos < input.Length)
            {
                byte tag = input[pos++];
                int type = tag & 3;
                if (type == 0)
                {
                    int length = tag >> 2;
                    if (length < 60) length += 1;
                    else
                    {
                        int bytes = length - 59;
                        if (pos + bytes > input.Length) throw new InvalidDataException("Snappy literal 无效。");
                        length = 1;
                        for (int i = 0; i < bytes; i++) length += input[pos + i] << (8 * i);
                        pos += bytes;
                    }
                    if (pos + length > input.Length || written + length > outputLength) throw new InvalidDataException("Snappy literal 越界。");
                    Buffer.BlockCopy(input, pos, output, written, length);
                    pos += length; written += length;
                }
                else
                {
                    int length, offset;
                    if (type == 1)
                    {
                        if (pos >= input.Length) throw new InvalidDataException("Snappy copy 无效。");
                        length = 4 + ((tag >> 2) & 7);
                        offset = ((tag & 0xE0) << 3) | input[pos++];
                    }
                    else if (type == 2)
                    {
                        if (pos + 2 > input.Length) throw new InvalidDataException("Snappy copy 无效。");
                        length = 1 + (tag >> 2);
                        offset = input[pos] | (input[pos + 1] << 8); pos += 2;
                    }
                    else
                    {
                        if (pos + 4 > input.Length) throw new InvalidDataException("Snappy copy 无效。");
                        length = 1 + (tag >> 2);
                        offset = input[pos] | (input[pos + 1] << 8) | (input[pos + 2] << 16) | (input[pos + 3] << 24); pos += 4;
                    }
                    if (offset <= 0 || offset > written || written + length > outputLength) throw new InvalidDataException("Snappy 回溯距离无效。");
                    for (int i = 0; i < length; i++) output[written + i] = output[written - offset + i];
                    written += length;
                }
            }
            if (written != outputLength) throw new InvalidDataException("Snappy 解压长度不匹配。");
            return output;
        }
    }

    public sealed class ByteArrayComparer : IEqualityComparer<byte[]>
    {
        public static readonly ByteArrayComparer Instance = new ByteArrayComparer();
        public bool Equals(byte[] x, byte[] y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x == null || y == null || x.Length != y.Length) return false;
            for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
            return true;
        }
        public int GetHashCode(byte[] bytes)
        {
            unchecked
            {
                int hash = 17;
                foreach (byte b in bytes) hash = hash * 31 + b;
                return hash;
            }
        }
    }

    public sealed class AccountBattlePass
    {
        public int Level, WeekExp, WeekMaxExp, Exp, ExpLimit;
        public bool IsUnlock, IsOpen;
    }

    public sealed class AccountGameData
    {
        public string Name;
        public long Id;
        public int Level, WorldLevel, ActiveDays, RoleNum, SoundBox;
        public int Energy, MaxEnergy, StoreEnergy, MaxStoreEnergy;
        public long EnergyRecoverTime, StoreEnergyRecoverTime, CreatedAt;
        public int Liveness, LivenessMaxCount, ChapterId, WeeklyInstCount;
        public bool LivenessUnlock;
        public long AsOfUnixMs;
        public AccountBattlePass BattlePass = new AccountBattlePass();

        public int PredictedEnergy(long nowUnixMs)
        {
            if (Energy >= MaxEnergy) return MaxEnergy;
            if (EnergyRecoverTime <= AsOfUnixMs || AsOfUnixMs <= 0) return Energy;
            if (nowUnixMs >= EnergyRecoverTime) return MaxEnergy;
            double fraction = (double)(nowUnixMs - AsOfUnixMs) / (EnergyRecoverTime - AsOfUnixMs);
            if (fraction < 0) fraction = 0;
            int missing = MaxEnergy - Energy;
            int gained = (int)Math.Floor(missing * fraction);
            return Math.Min(MaxEnergy, Energy + Math.Max(0, gained));
        }

        public long EnergyFullInMilliseconds(long nowUnixMs)
        {
            return Math.Max(0, EnergyRecoverTime - nowUnixMs);
        }

        public static AccountGameData Parse(IDictionary<string, object> inner, long asOfUnixMs)
        {
            IDictionary<string, object> b = JsonCodec.Object(inner["Base"], "账号 Base");
            AccountGameData d = new AccountGameData();
            d.AsOfUnixMs = asOfUnixMs;
            d.Name = JsonCodec.Str(b, "Name");
            d.Id = JsonCodec.Long(b, "Id", false);
            d.Level = JsonCodec.Int(b, "Level", false);
            d.WorldLevel = JsonCodec.Int(b, "WorldLevel", false);
            d.ActiveDays = JsonCodec.Int(b, "ActiveDays", false);
            d.RoleNum = JsonCodec.Int(b, "RoleNum", false);
            d.SoundBox = JsonCodec.Int(b, "SoundBox", false);
            d.Energy = JsonCodec.Int(b, "Energy", false);
            d.MaxEnergy = JsonCodec.Int(b, "MaxEnergy", false);
            d.StoreEnergy = JsonCodec.Int(b, "StoreEnergy", false);
            d.MaxStoreEnergy = JsonCodec.Int(b, "MaxStoreEnergy", false);
            d.EnergyRecoverTime = JsonCodec.Long(b, "EnergyRecoverTime", false);
            d.StoreEnergyRecoverTime = JsonCodec.Long(b, "StoreEnergyRecoverTime", false);
            d.CreatedAt = JsonCodec.Long(b, "CreatTime", false);
            d.Liveness = JsonCodec.Int(b, "Liveness", false);
            d.LivenessMaxCount = JsonCodec.Int(b, "LivenessMaxCount", false);
            d.LivenessUnlock = b.ContainsKey("LivenessUnlock") && Convert.ToBoolean(b["LivenessUnlock"], CultureInfo.InvariantCulture);
            d.ChapterId = JsonCodec.Int(b, "ChapterId", false);
            d.WeeklyInstCount = JsonCodec.Int(b, "WeeklyInstCount", false);
            if (inner.ContainsKey("BattlePass") && inner["BattlePass"] != null)
            {
                IDictionary<string, object> bp = JsonCodec.Object(inner["BattlePass"], "BattlePass");
                d.BattlePass.Level = JsonCodec.Int(bp, "Level", false);
                d.BattlePass.WeekExp = JsonCodec.Int(bp, "WeekExp", false);
                d.BattlePass.WeekMaxExp = JsonCodec.Int(bp, "WeekMaxExp", false);
                d.BattlePass.Exp = JsonCodec.Int(bp, "Exp", false);
                d.BattlePass.ExpLimit = JsonCodec.Int(bp, "ExpLimit", false);
                d.BattlePass.IsUnlock = bp.ContainsKey("IsUnlock") && Convert.ToBoolean(bp["IsUnlock"], CultureInfo.InvariantCulture);
                d.BattlePass.IsOpen = bp.ContainsKey("IsOpen") && Convert.ToBoolean(bp["IsOpen"], CultureInfo.InvariantCulture);
            }
            return d;
        }
    }

    public sealed class LauncherAccountSession
    {
        public string LauncherClientId;
        public string AppId;
        public string AccountCuid;
        public string PlayerId;
        public string Region;
        public string OAuthCodeEncoded;
        public AccountGameData CachedSnapshot;
        public string StorageFileSummary;

        public bool CanRefreshLive { get { return !String.IsNullOrEmpty(OAuthCodeEncoded) && !String.IsNullOrEmpty(PlayerId) && !String.IsNullOrEmpty(Region); } }
    }

    public sealed class LiveAccountSnapshot
    {
        public AccountGameData Data;
        public string AppId;
        public string Region;
        public string PlayerId;
        public bool IsLive;
        public DateTimeOffset RefreshedAt;
        public DateTimeOffset? SnapshotAt;
        public string Note;
    }

    public static class AccountSessionReader
    {
        public static string DecodeLocalStorageString(byte[] value)
        {
            if (value == null || value.Length == 0) return "";
            if (value[0] == 0) return Encoding.Unicode.GetString(value, 1, value.Length - 1);
            return Encoding.UTF8.GetString(value, 1, value.Length - 1);
        }

        public static string DecodeOAuthCode(string encoded)
        {
            if (encoded == null) return "";
            char[] chars = encoded.ToCharArray();
            for (int i = 0; i < chars.Length; i++) chars[i] = (char)(chars[i] ^ 0x05);
            return new string(chars);
        }

        public static List<LauncherAccountSession> ReadCandidates()
        {
            List<LauncherAccountSession> found = new List<LauncherAccountSession>();
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string[] clients = new string[] { "C50004", "C10003" };
            foreach (string client in clients)
            {
                string dir = Path.Combine(appData, "KRLauncher", client, "KRWebViewUserData", "EBWebView", "Default", "Local Storage", "leveldb");
                if (!Directory.Exists(dir)) continue;
                Dictionary<byte[], byte[]> raw = LevelDbLocalStorage.ReadLatest(dir);
                Dictionary<string, string> entries = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<byte[], byte[]> pair in raw)
                {
                    string fullKey = Encoding.UTF8.GetString(pair.Key);
                    int index = fullKey.IndexOf("launcher/", StringComparison.Ordinal);
                    if (index < 0) continue;
                    entries[fullKey.Substring(index)] = DecodeLocalStorageString(pair.Value);
                }
                foreach (string key in entries.Keys.Where(k => k.StartsWith("launcher/selected-account/", StringComparison.Ordinal)).ToList())
                {
                    string suffix = key.Substring("launcher/selected-account/".Length);
                    string baseKey = "launcher/character-base/" + suffix;
                    string characterKey = "launcher/selected-character/" + suffix;
                    try
                    {
                        IDictionary<string, object> accountObj = JsonCodec.Object(JsonCodec.Parse(entries[key]), "selected-account");
                        LauncherAccountSession session = new LauncherAccountSession();
                        session.LauncherClientId = client;
                        int colon = suffix.LastIndexOf(':');
                        session.AppId = client == "C50004" ? "50004" : (client == "C10003" ? "10003" : suffix);
                        session.OAuthCodeEncoded = JsonCodec.Str(accountObj, "oauthCode");
                        session.AccountCuid = JsonCodec.Str(accountObj, "cuid");
                        if (entries.ContainsKey(characterKey))
                        {
                            IDictionary<string, object> charObj = JsonCodec.Object(JsonCodec.Parse(entries[characterKey]), "selected-character");
                            session.Region = JsonCodec.Str(charObj, "region");
                            if (charObj.ContainsKey("game") && charObj["game"] != null)
                            {
                                IDictionary<string, object> game = JsonCodec.Object(charObj["game"], "selected-character.game");
                                session.PlayerId = JsonCodec.Str(game, "roleId");
                            }
                        }
                        if (entries.ContainsKey(baseKey))
                        {
                            IDictionary<string, object> baseObj = JsonCodec.Object(JsonCodec.Parse(entries[baseKey]), "character-base");
                            long ms = JsonCodec.Long(baseObj, "timestamp", false);
                            session.CachedSnapshot = AccountGameData.Parse(baseObj, ms);
                            if (String.IsNullOrEmpty(session.PlayerId)) session.PlayerId = session.CachedSnapshot.Id.ToString(CultureInfo.InvariantCulture);
                        }
                        session.StorageFileSummary = client;
                        if (session.CachedSnapshot != null && session.CachedSnapshot.Id > 0 &&
                            !String.IsNullOrEmpty(session.CachedSnapshot.Name) && session.CachedSnapshot.MaxEnergy > 0)
                            found.Add(session);
                    }
                    catch { }
                }
            }
            return found.OrderByDescending(s => s.CachedSnapshot == null ? 0 : s.CachedSnapshot.AsOfUnixMs).ToList();
        }

        public static LauncherAccountSession ReadLatest()
        {
            return ReadCandidates().FirstOrDefault();
        }
    }

    public static class AccountLiveClient
    {
        public const string GlobalEndpoint = "https://pc-launcher-sdk-api.kurogame.net/game/queryRole";
        public const string ChinaEndpoint = "https://pc-launcher-sdk-api.kurogame.com/game/queryRole";

        public static string EndpointFor(string appId)
        {
            return appId == "10003" ? ChinaEndpoint : GlobalEndpoint;
        }

        public static string RegionName(string region)
        {
            switch ((region ?? "").ToUpperInvariant())
            {
                case "HMT": return "港澳台";
                case "ASIA": return "亚洲";
                case "AMERICA": return "美洲";
                case "EUROPE": return "欧洲";
                case "SEA": return "东南亚";
                case "CN": return "国服";
                case "CHINA": return "中国大陆";
                default: return region ?? "";
            }
        }

        public static LiveAccountSnapshot Refresh(LauncherAccountSession session)
        {
            if (session == null) throw new AccountException("没有找到官方启动器的账号会话。请先启动并登录官方启动器，让首页加载出角色数据。");
            if (!session.CanRefreshLive) throw new AccountException("官方启动器只留下了离线快照，缺少实时查询所需的会话。请重新打开并登录官方启动器。");
            string endpoint = EndpointFor(session.AppId);
            string oauth = AccountSessionReader.DecodeOAuthCode(session.OAuthCodeEncoded);
            Exception last = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    Dictionary<string, object> body = new Dictionary<string, object>();
                    body["oauthCode"] = oauth;
                    body["playerId"] = session.PlayerId;
                    body["region"] = session.Region;
                    string payload = JsonCodec.Stringify(body);
                    long unixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    string response = Post(endpoint + "?_t=" + unixSeconds.ToString(CultureInfo.InvariantCulture), payload, 12000);
                    IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(response), "实时账号接口");
                    int code = JsonCodec.Int(root, "code", true);
                    string message = JsonCodec.Str(root, "message");
                    if (code == 1005)
                    {
                        // The launcher SDK briefly returns "syncing" right after the official
                        // client refreshes its own session. Retry with a gentle backoff.
                        Thread.Sleep(600 + attempt * 500);
                        last = new AccountException("官方数据正在同步，请稍后重试。");
                        continue;
                    }
                    if (code == 1001) throw new AccountException("官方登录会话已过期。请重新打开官方启动器并进入账号首页，让登录状态刷新后再试。");
                    if (code != 0) throw new AccountException("官方账号接口返回 " + code + (message.Length > 0 ? "：" + message : "") + "。");
                    IDictionary<string, object> data = JsonCodec.Object(root["data"], "实时账号 data");
                    if (!data.ContainsKey(session.Region) || data[session.Region] == null)
                        throw new AccountException("官方接口响应中没有所选区服 " + session.Region + " 的数据。");
                    object regionValue = data[session.Region];
                    IDictionary<string, object> inner;
                    if (regionValue is string) inner = JsonCodec.Object(JsonCodec.Parse((string)regionValue), "账号数据");
                    else inner = JsonCodec.Object(regionValue, "账号数据");
                    long timestamp = root.ContainsKey("timestamp") ? JsonCodec.Long(root, "timestamp", false) : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    LiveAccountSnapshot snapshot = new LiveAccountSnapshot();
                    snapshot.Data = AccountGameData.Parse(inner, timestamp);
                    snapshot.AppId = session.AppId;
                    snapshot.Region = session.Region;
                    snapshot.PlayerId = session.PlayerId;
                    snapshot.IsLive = true;
                    snapshot.RefreshedAt = DateTimeOffset.Now;
                    snapshot.SnapshotAt = DateTimeOffset.FromUnixTimeMilliseconds(timestamp).ToLocalTime();
                    snapshot.Note = "官方启动器 SDK 实时接口";
                    return snapshot;
                }
                catch (AccountException) { throw; }
                catch (Exception ex) { last = ex; break; }
            }
            throw new AccountException(last == null ? "无法读取实时账号数据。" : last.Message, last);
        }

        private static string Post(string url, string body, int timeoutMilliseconds)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Accept = "application/json";
            request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch/1.0";
            request.Timeout = timeoutMilliseconds;
            request.ReadWriteTimeout = timeoutMilliseconds;
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            request.ContentLength = bytes.Length;
            try
            {
                using (Stream stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream stream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null)
                {
                    int status = (int)response.StatusCode;
                    response.Close();
                    throw new AccountException("官方账号接口返回 HTTP " + status + "。", ex);
                }
                if (ex.Status == WebExceptionStatus.Timeout) throw new AccountException("读取官方面板超时，请检查网络。", ex);
                throw new AccountException("无法连接官方账号接口：" + ex.Status, ex);
            }
        }
    }
}
