using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WuWaSwitch;

internal sealed class FakeGachaTransport : IGachaTransport
{
    public readonly List<string> Calls = new List<string>();
    public Func<string, string, string> Handler;
    public string Post(string url, string jsonBody, int timeoutMilliseconds)
    {
        Calls.Add(url + "\n" + jsonBody);
        return Handler(url, jsonBody);
    }
}

internal static class GachaTests
{
    private static int _passed;
    private static int _failed;
    private static void Assert(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  PASS  " + name); }
        else { _failed++; Console.WriteLine("  FAIL  " + name); }
    }
    private static void Throws(Action action, string contains, string name)
    {
        bool ok = false;
        try { action(); } catch (Exception ex) { ok = ex.Message.Contains(contains); }
        Assert(ok, name);
    }
    private static string NewDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "WuWaGachaTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
    private static void Cleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
    private static string MakeLog(ManagerOptions options, string region, string text)
    {
        string dir = Path.Combine(options.SnapshotDir(region == "cn" ? Region.China : Region.Global), "Client", "Saved", "Logs");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "Client.log");
        byte[] plain = Encoding.UTF8.GetBytes(text);
        byte[] cipher = new byte[plain.Length + 3];
        cipher[0] = 0xA5; cipher[1] = 0xF1; cipher[2] = 0xF5;
        for (int i = 0; i < plain.Length; i++) cipher[i + 3] = (byte)(plain[i] ^ (((plain[i] & 1) == 0) ? 0xA5 : 0xEF));
        File.WriteAllBytes(path, cipher);
        return path;
    }

    private const string TestUrl = "https://aki-gm-resources.aki-game.com/aki/gacha/index.html#/record?svr_id=cn-server&player_id=123456789&lang=zh-Hans&gacha_type=1&record_id=test-record-token-xyz&resources_id=test-resource&gacha_id=100074&platform=PC";

    private static void TestLinkParsing()
    {
        Console.WriteLine("Gacha link parsing");
        GachaLink link = GachaLink.Parse("分享链接： " + TestUrl + " ");
        Assert(link.PlayerId == "123456789" && link.RecordId == "test-record-token-xyz" && link.ServerId == "cn-server" && link.CardPoolId == "test-resource", "PC hash link parameters parsed");
        Assert(link.Language == "zh-Hans" && link.Region == "cn" && link.ApiUrl.EndsWith(".com/gacha/record/query"), "CN UID selects CN API");
        GachaLink global = GachaLink.Parse("https://aki-gm-resources.aki-game.net/aki/gacha/index.html#/record?svr_id=g&player_id=500012345&lang=en&record_id=t&resources_id=r");
        Assert(global.Region == "global" && global.ApiUrl.EndsWith(".net/gacha/record/query"), "non-CN UID selects Global API");
        GachaLink cloud = GachaLink.Parse("https://aki-gm-resources.aki-game.com/aki/gacha/index.html?player_id=old&record_id=old&resources_id=old&svr_id=old#/record?player_id=123456789&record_id=new%2Btoken&svr_id=cn-server&resources_id=r&lang=zh-Hans");
        Assert(cloud.RecordId == "new+token" && cloud.PlayerId == "123456789", "hash parameters take priority and percent-decode");
        Throws(delegate { GachaLink.Parse("https://example.com/no-params"); }, "缺少必要参数", "incomplete link rejected");
        Throws(delegate { GachaLink.Parse("not a url"); }, "没有找到", "non-URL rejected");
    }

    private static void TestLogDecodeAndScan()
    {
        Console.WriteLine("ww-manager style encrypted log extraction");
        string text = "Log file open, [2026.12.20-02.00.00]\nNavigating to " + TestUrl + "\nhttps://aki-gm-resources.aki-game.net/aki/announcement/index.html?player_id=999&record_id=no\nline end\n";
        byte[] plain = Encoding.UTF8.GetBytes(text);
        byte[] cipher = new byte[plain.Length + 3];
        cipher[0] = 1; cipher[1] = 2; cipher[2] = 3;
        for (int i = 0; i < plain.Length; i++) cipher[i + 3] = (byte)(plain[i] ^ (((plain[i] & 1) == 0) ? 0xA5 : 0xEF));
        Assert(!GachaLogScanner.LooksPlain(cipher) && GachaLogScanner.LooksPlain(plain), "encrypted and plaintext log headers distinguished");
        Assert(Encoding.UTF8.GetString(GachaLogScanner.Decrypt(cipher)) == text, "skip-3 parity XOR decryption round trip");
        List<GachaLink> links = GachaLogScanner.ExtractLinks(text);
        Assert(links.Count == 1 && links[0].PlayerId == "123456789", "only gacha record link extracted, announcement ignored");
        string dir = NewDir();
        try
        {
            ManagerOptions options = new ManagerOptions();
            options.AppRoot = dir;
            options.LauncherChinaDir = Path.Combine(dir, "fake-cn-launcher");
            options.LauncherGlobalDir = Path.Combine(dir, "fake-global-launcher");
            MakeLog(options, "cn", text);
            List<GachaLogCandidate> found = GachaLogScanner.Scan(options);
            Assert(found.Count == 1 && found[0].Region == "cn" && found[0].Link.RawUrl.Contains("record_id="), "scanner finds link in encrypted active snapshot log");
            ManagerOptions none = new ManagerOptions();
            none.AppRoot = Path.Combine(dir, "empty");
            none.LauncherChinaDir = Path.Combine(dir, "missing-cn-launcher");
            none.LauncherGlobalDir = Path.Combine(dir, "missing-global-launcher");
            Assert(GachaLogScanner.Scan(none).Count == 0, "missing logs yield no candidates");
        }
        finally { Cleanup(dir); }
    }

    private static string Response(params string[] rows)
    {
        return "{\"code\":0,\"message\":\"\",\"data\":[" + String.Join(",", rows) + "]}";
    }
    private static string Row(int pool, long id, int quality, string name, string time)
    {
        string poolName = GachaPools.ApiName(pool);
        return "{\"cardPoolType\":\"" + poolName + "\",\"resourceId\":" + id + ",\"qualityLevel\":" + quality + ",\"resourceType\":\"" + (quality == 2 ? "武器" : "角色") + "\",\"name\":\"" + name + "\",\"count\":1,\"time\":\"" + time + "\"}";
    }
    private static string PoolFromBody(string body)
    {
        return JsonCodec.Str(JsonCodec.Object(JsonCodec.Parse(body), "request"), "cardPoolType");
    }
    private static string EmptyOthers(string body, Dictionary<string, string> special)
    {
        string pool = PoolFromBody(body); string json;
        return special.TryGetValue(pool, out json) ? json : "{\"code\":0,\"message\":\"\",\"data\":[]}";
    }

    private static void TestSyncPersistenceAndDedupe()
    {
        Console.WriteLine("Official sync, permanent archive, multiset dedupe, backups");
        string dir = NewDir();
        try
        {
            GachaArchiveStore store = new GachaArchiveStore(dir);
            FakeGachaTransport transport = new FakeGachaTransport();
            int round = 1;
            transport.Handler = delegate(string url, string body)
            {
                Dictionary<string, string> special = new Dictionary<string, string>();
                if (round == 1)
                {
                    special["1"] = Response(Row(1,1202,5,"今汐","2026-07-01 08:00:00"), Row(1,21010013,3,"远行者长刃","2026-07-01 08:00:01"), Row(1,21010013,3,"远行者长刃","2026-07-01 08:00:01"));
                    special["2"] = Response(Row(2,21020015,4,"四星武器","2026-07-02 09:00:00"));
                }
                else
                {
                    special["1"] = Response(Row(1,1202,5,"今汐","2026-07-01 08:00:00"), Row(1,21010013,3,"远行者长刃","2026-07-01 08:00:01"), Row(1,21010013,3,"远行者长刃","2026-07-01 08:00:01"), Row(1,1105,5,"新五星","2026-08-01 10:00:00"));
                }
                return EmptyOthers(body, special);
            };
            GachaService service = new GachaService(store, transport, null);
            int progressCalls = 0;
            GachaSyncResult first = service.SyncFromUrl(TestUrl, delegate(int p, int total) { progressCalls++; });
            Assert(first.Added == 4 && first.Received == 4 && first.Total == 4 && !first.Partial, "first sync stores four pulls including two identical same-second pulls");
            Assert(progressCalls == 13 && transport.Calls.Count == 13, "queries all thirteen pools sequentially");
            Assert(transport.Calls[0].StartsWith(GachaProtocol.CnApiUrl + "\n"), "CN endpoint used");
            IDictionary<string, object> sent = JsonCodec.Object(JsonCodec.Parse(transport.Calls[0].Split('\n')[1]), "request");
            Assert(JsonCodec.Str(sent,"playerId") == "123456789" && JsonCodec.Str(sent,"recordId") == "test-record-token-xyz" && JsonCodec.Str(sent,"cardPoolId") == "test-resource" && JsonCodec.Str(sent,"serverId") == "cn-server" && JsonCodec.Str(sent,"languageCode") == "zh-Hans" && JsonCodec.Str(sent,"cardPoolType") == "1", "request field names and cardPoolId mapping verified");
            Assert(File.Exists(store.DataFile), "archive written to disk");
            string disk = File.ReadAllText(store.DataFile, Encoding.UTF8);
            Assert(!disk.Contains("test-record-token-xyz") && !disk.Contains("test-resource") && !disk.Contains("aki-gm-resources"), "stored archive contains neither gacha URL nor record token");
            GachaAccount account = store.Load().Find("123456789");
            Assert(account != null && account.Records.Count == 4 && account.Region == "cn" && account.LastSyncStatus == "complete" && !String.IsNullOrEmpty(account.LastSyncAt), "archive reload restores account and sync metadata");
            var dupes = account.Records.Where(r => r.ResourceId == 21010013).OrderBy(r => r.Occurrence).ToList();
            Assert(dupes.Count == 2 && dupes[0].Occurrence == 0 && dupes[1].Occurrence == 1 && dupes[0].Fingerprint == dupes[1].Fingerprint, "identical pulls receive distinct occurrence indices under one fingerprint");
            GachaAccountStats stats = GachaAccountStats.Compute(account);
            Assert(stats.TotalPulls == 4 && stats.FiveStars == 1 && stats.FourStars == 1 && stats.FiveStarPercent == 25.0 && stats.ByPool[1] == 3 && stats.ByPool[2] == 1, "stats count pulls, rarities and pools");
            round = 2;
            GachaSyncResult second = service.SyncFromUrl(TestUrl, null);
            Assert(second.Added == 1 && second.Total == 5 && second.Received == 4, "second sync adds only the genuinely new pull");
            Assert(File.Exists(store.DataFile) && Directory.Exists(store.BackupDir) && Directory.GetFiles(store.BackupDir, "gacha-data-*.json").Length == 1, "save creates rolling backup of previous archive");
            string backupJson = File.ReadAllText(Directory.GetFiles(store.BackupDir, "gacha-data-*.json")[0], Encoding.UTF8);
            Assert(JsonCodec.Object(JsonCodec.Parse(backupJson), "backup").ContainsKey("accounts") && !backupJson.Contains("test-record-token-xyz"), "backup is valid and token-free");
            GachaSyncResult third = service.SyncFromUrl(TestUrl, null);
            Assert(third.Added == 0 && third.Total == 5, "repeated sync is idempotent");
        }
        finally { Cleanup(dir); }
    }

    private static void TestErrorsAndPartialSync()
    {
        Console.WriteLine("Expired credentials, partial sync, and corrupt files");
        string dir = NewDir();
        try
        {
            GachaArchiveStore store = new GachaArchiveStore(dir);
            FakeGachaTransport transport = new FakeGachaTransport();
            string mode = "ok";
            transport.Handler = delegate(string url, string body)
            {
                if (mode == "expired") return "{\"code\":-1,\"message\":\"请求游戏获取日志异常!\",\"data\":[]}";
                if (mode == "partial" && PoolFromBody(body) == "2") return "{\"code\":-4,\"message\":\"mock pool failure\",\"data\":[]}";
                Dictionary<string, string> special = new Dictionary<string, string>();
                if (PoolFromBody(body) == "1") special["1"] = Response(Row(1,1202,5,"今汐","2026-07-01 08:00:00"));
                return EmptyOthers(body, special);
            };
            GachaService service = new GachaService(store, transport, null);
            GachaSyncResult complete = service.SyncFromUrl(TestUrl, null);
            string savedAt = store.Load().Find("123456789").LastSyncAt;
            transport.Calls.Clear(); mode = "expired";
            Throws(delegate { service.SyncFromUrl(TestUrl, null); }, "抽卡记录链接已失效", "API code -1 reported as expired gacha link");
            Assert(transport.Calls.Count == 1, "expired error aborts remaining pools");
            Assert(store.Load().Find("123456789").LastSyncAt == savedAt, "failed sync does not alter last successful sync time or records");
            transport.Calls.Clear(); mode = "partial";
            GachaSyncResult partial = service.SyncFromUrl(TestUrl, null);
            GachaAccount partialAccount = store.Load().Find("123456789");
            Assert(partial.Partial && partial.Warnings.Count == 1 && partial.Total == complete.Total && partialAccount.LastSyncStatus == "partial" && partialAccount.LastSyncAt == savedAt, "partial sync merges successful pools, records warnings, preserves last complete timestamp");
            string before = File.ReadAllText(store.DataFile, Encoding.UTF8);
            Throws(delegate { service.ImportJson("{ broken json"); }, "JSON", "malformed JSON import rejected");
            Throws(delegate { service.ImportJson("{\"uid\":\"123456789\",\"99\":[]}"); }, "未知卡池", "unknown pool import rejected");
            Throws(delegate { service.ImportJson("{\"uid\":\"123456789\",\"1\":[{\"resourceId\":1,\"qualityLevel\":9,\"name\":\"x\",\"count\":1,\"time\":\"2026-01-01 00:00:00\"}]}"); }, "星级", "invalid quality rejected");
            Assert(File.ReadAllText(store.DataFile, Encoding.UTF8) == before, "failed imports leave archive byte-for-byte untouched");
            File.WriteAllText(store.DataFile, "{ definitely-not-json", Encoding.UTF8);
            Throws(delegate { store.Load(); }, "损坏", "corrupted archive reports recovery guidance instead of silently overwriting");
        }
        finally { Cleanup(dir); }
    }

    private static void TestImportExportInteroperability()
    {
        Console.WriteLine("Portable export, native/WaveTools/bundle import");
        string dir = NewDir();
        string dir2 = NewDir();
        try
        {
            GachaArchiveStore sourceStore = new GachaArchiveStore(dir);
            GachaArchive source = new GachaArchive();
            GachaAccount a = source.GetOrCreate("123456789");
            a.LastSyncAt = "2026-12-20 02:00:00 +08:00"; a.LastSyncStatus = "complete";
            GachaRecords.Merge(a, new List<GachaRecord> {
                new GachaRecord { PoolId="1", PoolName="角色精准调谐", ResourceId=1202, Quality=5, ResourceType="角色", Name="今汐", Count=1, Time="2026-07-01 08:00:00" },
                new GachaRecord { PoolId="1", PoolName="角色精准调谐", ResourceId=21010013, Quality=3, ResourceType="武器", Name="远行者长刃", Count=1, Time="2026-07-01 08:00:01" },
                new GachaRecord { PoolId="1", PoolName="角色精准调谐", ResourceId=21010013, Quality=3, ResourceType="武器", Name="远行者长刃", Count=1, Time="2026-07-01 08:00:01" },
                new GachaRecord { PoolId="2", PoolName="武器精准调谐", ResourceId=21020015, Quality=4, ResourceType="武器", Name="四星武器", Count=1, Time="2026-07-02 09:00:00" }
            });
            GachaAccount b = source.GetOrCreate("500012345"); b.Region = "global";
            GachaRecords.Merge(b, new List<GachaRecord> { new GachaRecord { PoolId="4", PoolName="武器常驻调谐", ResourceId=21020015, Quality=5, ResourceType="武器", Name="千古洑流", Count=1, Time="2026-07-03 09:00:00" } });
            sourceStore.Save(source);

            FakeGachaTransport unused = new FakeGachaTransport();
            GachaService sourceService = new GachaService(sourceStore, unused, null);
            string native = sourceService.BuildAccountExport("123456789");
            IDictionary<string, object> nativeObj = JsonCodec.Object(JsonCodec.Parse(native), "native export");
            Assert(JsonCodec.Str(nativeObj,"uid") == "123456789" && nativeObj.ContainsKey("1") && nativeObj.ContainsKey("13") && !native.Contains("record_id") && !native.Contains("fingerprint") && !native.Contains("token"), "single-account export is clean native {uid, pools} format");
            string bundle = sourceService.BuildBundleExport();
            Assert(bundle.Contains("wuwa-switch-gacha-bundle") && bundle.Contains("123456789") && bundle.Contains("500012345") && !bundle.Contains("record_id"), "all-account bundle contains both UIDs and no credentials");

            GachaArchiveStore targetStore = new GachaArchiveStore(dir2);
            GachaService target = new GachaService(targetStore, unused, null);
            GachaImportResult imported = target.ImportJson(bundle);
            Assert(imported.Added == 5 && imported.Received == 5 && imported.Accounts.Count == 2, "bundle restores both accounts and all pulls including duplicate multiset");
            GachaImportResult again = target.ImportJson(native);
            Assert(again.Added == 0 && again.Received == 4 && target.LoadArchive().Find("123456789").Records.Count == 4, "re-importing same account is idempotent and does not remove other accounts");
            GachaAccount restored = target.LoadArchive().Find("123456789");
            Assert(GachaAccountStats.Compute(restored).TotalPulls == 4 && restored.Records.Count(r => r.ResourceId == 21010013) == 2, "round-trip preserves totals and identical pulls");
            Assert(target.LoadArchive().Find("500012345").Region == "global", "region is inferred for imported Global account");

            string wt = "{\"info\":{\"uid\":\"100012345\",\"export_app\":\"WaveTools\"},\"list\":[{\"gacha_id\":\"0001\",\"gacha_type\":\"角色精准调谐\",\"item_id\":\"1202\",\"count\":\"1\",\"time\":\"2026-01-01 00:00:00\",\"name\":\"测试角色\",\"item_type\":\"角色\",\"rank_type\":\"5\"},{\"gacha_id\":\"3\",\"gacha_type\":\"角色调谐（常驻池）\",\"item_id\":21040043,\"count\":1,\"time\":\"2026-01-01 00:00:01\",\"name\":\"测试武器\",\"item_type\":\"武器\",\"rank_type\":3}]}";
            GachaImportResult wtResult = target.ImportJson(wt);
            GachaAccount wtAccount = target.LoadArchive().Find("100012345");
            Assert(wtResult.Added == 2 && wtAccount.Records.Any(r => r.PoolId == "1" && r.Quality == 5) && wtAccount.Records.Any(r => r.PoolId == "3" && r.Quality == 3), "WaveTools string-field export with zero-padded gacha_id imports correctly");
            string exportPath = Path.Combine(dir2, "exports", "all.json");
            Assert(target.ExportAll(exportPath) == 7 && File.Exists(exportPath), "export-all writes file and returns record count");
            int exportedOne = target.ExportAccount("123456789", Path.Combine(dir2, "exports", "one.json"));
            Assert(exportedOne == 4 && File.ReadAllText(Path.Combine(dir2, "exports", "one.json"), Encoding.UTF8).Contains("\"uid\":\"123456789\""), "single-account export writes native JSON");
        }
        finally { Cleanup(dir); Cleanup(dir2); }
    }

    private static GachaRecord InsightRecord(string pool, long id, int quality, string type, string name, string time)
    {
        return new GachaRecord { PoolId = pool, PoolName = GachaPools.ApiName(Int32.Parse(pool)), ResourceId = id, Quality = quality, ResourceType = type, Name = name, Count = 1, Time = time };
    }

    private static void TestInsightsAndIcons()
    {
        GachaAccount account = new GachaAccount();
        account.Uid = "123456789";
        account.Region = "cn";
        int minute = 0;
        Action<string, long, int, string, string> add = delegate(string pool, long id, int quality, string type, string name)
        {
            minute++;
            account.Records.Add(InsightRecord(pool, id, quality, type, name, "2026-11-01 " + (minute / 60).ToString("00") + ":" + (minute % 60).ToString("00") + ":00"));
        };
        for (int i = 0; i < 10; i++) add("1", 21010001, 3, "武器", "低星武器");
        add("1", 1311, 5, "角色", "心");
        for (int i = 0; i < 5; i++) add("1", 21010001, 3, "武器", "低星武器");
        add("1", 1301, 5, "角色", "卡卡罗");
        for (int i = 0; i < 2; i++) add("1", 21010001, 3, "武器", "低星武器");
        add("1", 1311, 5, "角色", "心");
        for (int i = 0; i < 8; i++) add("2", 21010002, 3, "武器", "低星武器");
        add("2", 21050116, 5, "武器", "玉阙玄华");
        for (int i = 0; i < 3; i++) add("3", 21010003, 3, "武器", "低星武器");
        add("3", 1405, 5, "角色", "鉴心");
        add("3", 1405, 5, "角色", "鉴心");

        GachaInsights ins = GachaInsights.Compute(account);
        int[] expectedPity = { 11, 6, 3, 9, 4, 1 };
        bool pityOk = ins.FiveStarPulls.Count == expectedPity.Length;
        for (int i = 0; pityOk && i < expectedPity.Length; i++) pityOk = ins.FiveStarPulls[i].Pity == expectedPity[i];
        Assert(pityOk && Math.Abs(ins.AveragePity - 34.0 / 6.0) < 0.001 && ins.MinPity == 1 && ins.MaxPity == 11,
            "per-pool pity counters reset on five stars and stay independent");
        Assert(ins.FiveStarPulls.Count == 6 && !ins.FiveStarPulls[0].IsLoss && ins.FiveStarPulls[0].IsUp &&
            ins.FiveStarPulls[1].IsLoss && ins.FiveStarPulls[2].IsUp && !ins.FiveStarPulls[3].IsLoss && ins.FiveStarPulls[3].IsUp &&
            !ins.FiveStarPulls[4].IsUp && !ins.FiveStarPulls[4].IsLoss, "event UP and standard loss flags follow pool category");
        Assert(ins.Up5050Count == 1 && ins.LossCount == 1 && Math.Abs(ins.UpRatePercent - 50.0) < 0.001 && ins.UpCount == 3,
            "guaranteed five star after a loss is excluded from 50/50 win rate");
        Assert(Math.Abs(ins.AverageUpCharacterPulls - 7.0) < 0.001 && Math.Abs(ins.AverageUpWeaponPulls - 9.0) < 0.001,
            "UP character and weapon average pity computed separately");
        Assert(ins.Owned.Count == 4 && ins.OwnedCharacters == 3 && ins.OwnedWeapons == 1 &&
            ins.Owned.Any(o => o.Name == "心" && o.Count == 2) && ins.Owned.Any(o => o.Name == "鉴心" && o.Count == 2),
            "owned five-star characters and weapons aggregate duplicate copies");
        Assert(ins.Latest != null && ins.Latest.Record.Name == "鉴心" && ins.RankTitle == "万里挑一至尊欧皇",
            "latest five star and omen rank derived from average pity");
        Assert(ins.LatestPoolId == 3 && ins.LatestPity == 0 && ins.CurrentPity.Count == 0,
            "latest record pool and current pad pity reset when the newest record is a five star");
        GachaAccount padAccount = new GachaAccount();
        padAccount.Uid = "123456780";
        padAccount.Records.Add(InsightRecord("1", 21010001, 3, "武器", "低星武器", "2026-11-01 00:00:01"));
        padAccount.Records.Add(InsightRecord("1", 1311, 5, "角色", "心", "2026-11-01 00:00:02"));
        for (int i = 0; i < 4; i++) padAccount.Records.Add(InsightRecord("1", 21010001, 3, "武器", "低星武器", "2026-11-01 00:01:0" + i));
        padAccount.Records.Add(InsightRecord("2", 21010002, 3, "武器", "低星武器", "2026-11-01 00:02:00"));
        GachaInsights padIns = GachaInsights.Compute(padAccount);
        Assert(padIns.LatestPoolId == 2 && padIns.LatestPity == 1 && padIns.CurrentPity.Count == 2 &&
            padIns.CurrentPity[1] == 4 && padIns.CurrentPity[2] == 1,
            "current pad pity tracks the newest record pool and each pool's unspent pulls independently");
        GachaPoolPad padAll = padIns.PadForCategory(GachaInsights.CategoryAll);
        GachaPoolPad padChar = padIns.PadForCategory(GachaInsights.CategoryEventCharacter);
        GachaPoolPad padWeapon = padIns.PadForCategory(GachaInsights.CategoryEventWeapon);
        Assert(padAll.PoolId == 2 && padAll.Pulls == 1 && padChar.PoolId == 1 && padChar.Pulls == 4 &&
            padWeapon.PoolId == 2 && padWeapon.Pulls == 1 &&
            padIns.PadForCategory(GachaInsights.CategoryPermanent) == null && padIns.PadForCategory(GachaInsights.CategoryOther) == null,
            "pad lookup resolves each history category to its most recent pool with unspent pity");
        Assert(ins.PadForCategory(GachaInsights.CategoryAll).PoolId == 3 && ins.PadForCategory(GachaInsights.CategoryAll).Pulls == 0 &&
            ins.PadForCategory(GachaInsights.CategoryPermanent).PoolId == 3 && ins.PadForCategory(GachaInsights.CategoryOther) == null,
            "pad lookup falls back to the newest pool in the category when all pads were reset by a five star");
        Assert(GachaInsights.IsStandardName("卡卡罗") && GachaInsights.IsStandardName("停驻之烟") &&
            !GachaInsights.IsStandardName("心") && !GachaInsights.IsStandardName("玉阙玄华"),
            "standard roster classification covers characters and weapons");

        Assert(GachaIcons.Count == 194 && GachaIcons.CharacterCount == 67 && GachaIcons.WeaponCount == 127,
            "embedded gacha icon pack loads every wiki character and weapon");
        Assert(GachaIcons.ResolveName("卡提希婭", "角色") == "卡提希娅" &&
            GachaIcons.ResolveName("漂泊者·导电", "角色") == "漂泊者-女-导电",
            "icon lookup handles traditional characters and Rover element aliases");
        Assert(GachaIcons.Get("露西", "角色") != null && GachaIcons.Get("千古洑流", "武器") != null &&
            GachaIcons.Get("不存在的角色", "角色") == null,
            "cached artwork decodes for known record names and returns null for unknown names");
    }

    public static int Run()
    {
        Console.WriteLine("Gacha archive tests");
        try
        {
            TestLinkParsing();
            TestLogDecodeAndScan();
            TestSyncPersistenceAndDedupe();
            TestErrorsAndPartialSync();
            TestImportExportInteroperability();
            TestInsightsAndIcons();
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("UNHANDLED GACHA TEST " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
        }
        Console.WriteLine("GACHA RESULT passed=" + _passed + " failed=" + _failed);
        return _failed;
    }
}
