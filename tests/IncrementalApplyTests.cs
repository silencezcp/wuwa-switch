using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WuWaSwitch;

internal static class IncrementalApplyTests
{
    private static int _passed;
    private static int _failed;

    private static void Assert(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  PASS  " + name); }
        else { _failed++; Console.WriteLine("  FAIL  " + name); }
    }

    private static string Json(object value) { return JsonCodec.Stringify(value); }

    private static Dictionary<string, object> Dict(params object[] pairs)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        for (int i = 0; i + 1 < pairs.Length; i += 2) d[(string)pairs[i]] = pairs[i + 1];
        return d;
    }

    private static string Md5(string text)
    {
        return ResourceHash.Md5Hex(Encoding.UTF8.GetBytes(text));
    }

    private static Dictionary<string, object> File(string dest, string content, string fromFolder)
    {
        Dictionary<string, object> d = Dict("dest", dest, "md5", Md5(content), "size", (long)Encoding.UTF8.GetByteCount(content));
        if (fromFolder != null) d["fromFolder"] = fromFolder;
        return d;
    }

    private static OfficialIndex Index(bool liveIsTarget)
    {
        Dictionary<string, object> root = Dict(
            "cdnList", new object[] { Dict("url", "https://cdn.example/", "P", 10, "K1", 1, "K2", 1) },
            "bundles", Dict("UHD", Dict()),
            "config", Dict("predownloadSwitch", 1),
            "resourcePacks", Dict(
                "common", Dict("version", liveIsTarget ? "3.9.0" : "3.8.0", "indexFile", "p/common.json"),
                "uhd", Dict("version", liveIsTarget ? "3.9.0" : "3.8.0", "indexFile", "p/uhd.json")),
            "predownload", Dict("resourcePacks", Dict(
                "common", Dict("version", "3.9.0", "patchConfig", new object[] {
                    Dict("version", "3.8.0", "indexFile", "p/common/3.8.0.json", "baseUrl", "p/zip/") }),
                "uhd", Dict("version", "3.9.0", "patchConfig", new object[] {
                    Dict("version", "3.8.0", "indexFile", "p/uhd/3.8.0.json", "baseUrl", "p/zip/") }))));
        return OfficialIndex.Parse(Json(root), "https://index.example/index.json");
    }

    private static string Manifest(string content, bool withGroup)
    {
        List<object> resources = new List<object> { File("Client/Content/UHD/a.pak", content, "zip/") };
        Dictionary<string, object> root = Dict(
            "deleteFiles", new object[] { "Client/Content/UHD/old.pak" },
            "applyTypes", new object[] { "group" });
        if (withGroup)
        {
            resources.Add(File("3.8.0_3.9.0_group_0.krpdiff", "diff", null));
            root["groupInfos"] = new object[] { Dict(
                "dest", "3.8.0_3.9.0_group_0.krpdiff",
                "srcFiles", new object[] { File("Client/Content/UHD/base.pak", "base", null) },
                "dstFiles", new object[] { File("Client/Content/UHD/b.pak", "new-b", "zip/") }) };
        }
        root["resource"] = resources.ToArray();
        return Json(root);
    }

    private static string MakeGame(string root)
    {
        string game = Path.Combine(root, "game");
        Directory.CreateDirectory(Path.Combine(game, "Client", "Content", "UHD"));
        System.IO.File.WriteAllText(Path.Combine(game, "launcherDownloadConfig.json"),
            Json(Dict("appId", "10003", "version", "", "bundles", Dict(
                "UHD", Dict("version", "3.8.0", "resourcePacks", new object[] { "common", "uhd" })))),
            new UTF8Encoding(false));
        return game;
    }

    private static string Cache(string game, string pack)
    {
        string dir = Path.Combine(ResourcePackPlanner.OfficialPredownloadRoot(game), pack, "3.9.0");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        System.IO.File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static void TestManifestParse()
    {
        ApplyManifest m = ApplyManifest.Parse(Manifest("hello", true));
        Assert(m.Resources.Count == 2 && m.Resources[1].IsDiff && !m.Resources[0].IsDiff,
            "manifest parses full files and .krpdiff resources");
        Assert(m.Groups.Count == 1 && m.Groups[0].SrcFiles.Count == 1 && m.Groups[0].DstFiles.Count == 1 &&
            m.Groups[0].Diff.EndsWith(".krpdiff"), "manifest parses groupInfos src/dst files");
        Assert(m.DeleteFiles.Count == 1 && m.DeleteFiles[0] == "Client/Content/UHD/old.pak" &&
            m.ApplyTypes.Contains("group"), "manifest parses deleteFiles and applyTypes");
        Assert(m.Resources[0].FromFolder == "zip/", "manifest keeps fromFolder for full-file URLs");
        bool rejected = false;
        try { ResourcePackPlanner.NormalizeDest("../Client/escape.pak"); }
        catch (SwitchException) { rejected = true; }
        Assert(rejected, "apply paths reject parent traversal");
    }

    private static void TestPlanner(string root)
    {
        string game = MakeGame(Path.Combine(root, "plan"));
        List<string> packs = IncrementalApplyPlanner.BundlePacks(game, "uhd");
        Assert(packs.Count == 2 && packs.Contains("common") && packs.Contains("uhd"),
            "bundle packs are read from launcherDownloadConfig.json");
        Assert(IncrementalApplyPlanner.BundlePacks(game, "sd").Contains("sd"),
            "missing bundle falls back to common + tier");

        string cache = Cache(game, "uhd");
        Write(Path.Combine(cache, "gameResources.json"), Manifest("hello", true));
        ApplyPackPlan plan = IncrementalApplyPlanner.BuildPack(Index(false), Region.China, "uhd", game, null, "3.8.0", "", null);
        Assert(plan.Version == "3.9.0" && plan.FromVersion == "3.8.0" && !plan.OfficialOpen,
            "planner detects target version and that the official channel is not live yet");
        Assert(plan.FullFiles.Count == 1 && plan.Groups.Count == 1 && plan.Manifest.DeleteFiles.Count == 1,
            "planner separates full files from diff groups");
        Assert(plan.Missing.Count == 2 && plan.Missing.Any(x => x.EndsWith(".krpdiff（缺失）")),
            "planner reports every unready cache entry including the diff");
        Assert(plan.GamePath("Client/Content/UHD/a.pak").StartsWith(game, StringComparison.OrdinalIgnoreCase),
            "planner maps dest into the game directory");
        bool escaped = false;
        try { plan.GamePath("../outside.pak"); }
        catch (SwitchException) { escaped = true; }
        Assert(escaped, "planner refuses dest outside the game directory");
        ApplyPackPlan open = IncrementalApplyPlanner.BuildPack(Index(true), Region.China, "uhd", game, null, "3.8.0", "", null);
        Assert(open.OfficialOpen, "planner recognizes the live official version");
    }

    private static void TestApply(string root)
    {
        string game = MakeGame(Path.Combine(root, "apply"));
        string cache = Cache(game, "uhd");
        Write(Path.Combine(cache, "gameResources.json"), Manifest("new-a", false));
        Write(Path.Combine(cache, "Client", "Content", "UHD", "a.pak"), "new-a");
        Write(Path.Combine(game, "Client", "Content", "UHD", "a.pak"), "old-a");
        Write(Path.Combine(game, "Client", "Content", "UHD", "old.pak"), "obsolete");

        OfficialIndex index = Index(true);
        ApplyPackPlan plan = IncrementalApplyPlanner.BuildPack(index, Region.China, "uhd", game, null, "3.8.0", "", null);
        Assert(plan.Missing.Count == 0, "apply plan is ready when the cache matches official MD5");

        ApplyPackResult dry = IncrementalApplier.Apply(plan, true, null);
        Assert(dry.Migrated == 0 && System.IO.File.ReadAllText(Path.Combine(game, "Client", "Content", "UHD", "a.pak")) == "old-a",
            "dry-run apply does not touch game files");

        long progressDone = -1, progressTotal = 0;
        int progressReports = 0;
        bool progressMonotonic = true, progressItemBounds = true;
        ApplyPackResult result = IncrementalApplier.Apply(plan, false, null,
            delegate(long done, long total, int items, int all)
            {
                progressReports++;
                if (done < progressDone) progressMonotonic = false;
                if (items < 0 || items > all || all <= 0) progressItemBounds = false;
                progressDone = done;
                progressTotal = total;
                if (all != plan.ApplyStepCount()) progressItemBounds = false;
            });
        Assert(result.Failed == 0 && result.Migrated == 1 && result.Deleted == 1,
            "apply migrates verified files and deletes obsolete ones");
        Assert(progressReports >= 2 && progressMonotonic && progressItemBounds && progressTotal > 0 &&
            progressDone == progressTotal && progressTotal == plan.ApplyWorkBytes(),
            "apply reports monotonic progress with final done == total work");
        Assert(System.IO.File.ReadAllText(Path.Combine(game, "Client", "Content", "UHD", "a.pak")) == "new-a",
            "apply writes the official file content into the game directory");
        Assert(!System.IO.File.Exists(Path.Combine(game, "Client", "Content", "UHD", "old.pak")),
            "apply removes deleteFiles entries");
        string config = System.IO.File.ReadAllText(Path.Combine(game, "launcherDownloadConfig.json"));
        Assert(config.Contains("\"version\":\"3.9.0\""), "apply registers the target version in launcherDownloadConfig.json");
        Assert(System.IO.File.Exists(plan.StatePath) && System.IO.File.Exists(plan.DonePath),
            "apply records resumable state and completion marker");

        ApplyPackPlan again = IncrementalApplyPlanner.BuildPack(index, Region.China, "uhd", game, null, "3.8.0", "", null);
        ApplyPackResult resumed = IncrementalApplier.Apply(again, false, null);
        Assert(resumed.Migrated == 0 && resumed.Failed == 0,
            "resuming an applied pack does not re-migrate finished files");

        string badCache = Cache(MakeGame(Path.Combine(root, "guard")), "uhd");
        Write(Path.Combine(badCache, "gameResources.json"), Manifest("expected", false));
        Write(Path.Combine(badCache, "Client", "Content", "UHD", "a.pak"), "corrupted");
        ApplyPackPlan bad = IncrementalApplyPlanner.BuildPack(index, Region.China, "uhd",
            Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(badCache))), null, "3.8.0", "", null);
        bool refused = false;
        try { IncrementalApplier.Apply(bad, false, null); }
        catch (SwitchException) { refused = true; }
        Assert(refused, "apply refuses to run with a corrupt predownload cache");
    }

    private static void TestLocalCache(string root)
    {
        string game = MakeGame(Path.Combine(root, "local"));
        string cache = Cache(game, "uhd");
        Assert(IncrementalApplyPlanner.BuildLocalPack(game, "uhd", "3.9.0", "3.8.0", "") == null,
            "local cache planner returns null when no predownload manifest exists");
        Write(Path.Combine(cache, "gameResources.json"), Manifest("hello", false));
        Write(Path.Combine(cache, "Client", "Content", "UHD", "a.pak"), "hello");
        ApplyPackPlan plan = IncrementalApplyPlanner.BuildLocalPack(game, "uhd", "3.9.0", "3.8.0", "");
        Assert(plan != null && plan.Version == "3.9.0" && plan.FromVersion == "3.8.0" && plan.OfficialOpen,
            "local cache planner builds an offline apply plan from gameResources.json");
        Assert(plan != null && plan.Missing.Count == 0 && plan.FullFiles.Count == 1,
            "local cache planner verifies cached files without the launcher");
        ApplyPackResult result = IncrementalApplier.Apply(plan, false, null);
        Assert(result.Failed == 0 && result.Migrated == 1,
            "local cache can be applied without any official index");
        Assert(ResourcePackPlanner.LocalBundleVersion(game, "uhd") == "3.9.0",
            "local cache apply registers the new bundle version");
    }

    private static void TestCleanupDownloadedCache(string root)
    {
        string game = MakeGame(Path.Combine(root, "cleanup"));
        string cache = Cache(game, "uhd");
        Write(Path.Combine(cache, "gameResources.json"), Manifest("new-a", false));
        Write(Path.Combine(cache, "Client", "Content", "UHD", "a.pak"), "new-a");
        Write(Path.Combine(cache, "wuwa-switch-plan.json"), "{}");
        Write(Path.Combine(cache, "wuwa-switch-staging", "files", "Client", "Content", "UHD", "a.pak"), "new-a");
        ApplyPackPlan plan = IncrementalApplyPlanner.BuildLocalPack(game, "uhd", "3.9.0", "3.8.0", "");
        Assert(plan != null && IncrementalApplier.Apply(plan, false, null).Failed == 0,
            "cleanup fixture applies the predownload cache");

        CacheCleanupResult cleaned = IncrementalApplier.CleanupDownloadedCache(plan, null);
        Assert(cleaned.DeletedFiles >= 4 && cleaned.FailedFiles == 0 && cleaned.FreedBytes > 0,
            "cleanup removes downloaded cache and staging files");
        Assert(!Directory.Exists(cache),
            "cleanup removes the whole consumed version cache directory");
        Assert(System.IO.File.Exists(Path.Combine(game, "Client", "Content", "UHD", "a.pak")),
            "cleanup keeps the installed game files untouched");
        Assert(Directory.Exists(Path.Combine(game, "launcherDownload")),
            "cleanup keeps the launcherDownload root directory");
        CacheCleanupResult again = IncrementalApplier.CleanupDownloadedCache(plan, null);
        Assert(again.DeletedFiles == 0 && again.FailedFiles == 0, "cleanup is idempotent");

        string guard = Path.Combine(root, "guard-cleanup");
        Directory.CreateDirectory(guard);
        Write(Path.Combine(guard, "gameResources.json"), "{}");
        ApplyPackPlan unsafePlan = new ApplyPackPlan();
        unsafePlan.ClientDir = Path.Combine(guard, "game");
        unsafePlan.CacheDir = guard;
        CacheCleanupResult refused = IncrementalApplier.CleanupDownloadedCache(unsafePlan, null);
        Assert(refused.DeletedFiles == 0 && System.IO.File.Exists(Path.Combine(guard, "gameResources.json")),
            "cleanup refuses a parent of the game directory");

        string stray = Path.Combine(ResourcePackPlanner.OfficialPredownloadRoot(game), "uhd", "stray");
        Write(Path.Combine(stray, "keep.txt"), "keep");
        ApplyPackPlan strayPlan = new ApplyPackPlan();
        strayPlan.ClientDir = game;
        strayPlan.CacheDir = stray;
        CacheCleanupResult skipped = IncrementalApplier.CleanupDownloadedCache(strayPlan, null);
        Assert(skipped.DeletedFiles == 0 && System.IO.File.Exists(Path.Combine(stray, "keep.txt")),
            "cleanup skips directories without predownload markers");
    }

    private static void TestDeferredRegistration(string root)
    {
        string game = MakeGame(Path.Combine(root, "deferred"));
        string cache = Cache(game, "uhd");
        Write(Path.Combine(cache, "gameResources.json"), Manifest("new-a", false));
        Write(Path.Combine(cache, "Client", "Content", "UHD", "a.pak"), "new-a");
        ApplyPackPlan plan = IncrementalApplyPlanner.BuildLocalPack(game, "uhd", "3.9.0", "3.8.0", "");
        Assert(plan != null && IncrementalApplier.Apply(plan, false, null, null, false).Failed == 0,
            "apply without registration succeeds");
        Assert(ResourcePackPlanner.LocalBundleVersion(game, "uhd") == "3.8.0",
            "deferred registration keeps the bundle version until every pack is applied");
        IncrementalApplier.RegisterBundleVersion(game, "uhd", "3.9.0");
        Assert(ResourcePackPlanner.LocalBundleVersion(game, "uhd") == "3.9.0",
            "explicit bundle registration records the target version after all packs");
        Assert(IncrementalApplyPlanner.AppliedPacks(game, "uhd", "3.9.0").Count == 0,
            "no applied-pack marker exists before recording");

        IncrementalApplyPlanner.RecordAppliedPack(game, "uhd", "common", "3.9.0");
        IncrementalApplyPlanner.RecordAppliedPack(game, "uhd", "uhd", "3.9.0");
        HashSet<string> applied = IncrementalApplyPlanner.AppliedPacks(game, "uhd", "3.9.0");
        Assert(applied.Count == 2 && applied.Contains("common") && applied.Contains("uhd"),
            "applied packs are recorded per tier and target version");
        Assert(IncrementalApplyPlanner.AppliedPacks(game, "uhd", "4.0.0").Count == 0,
            "applied-pack marker for another version is ignored");
        IncrementalApplyPlanner.ClearAppliedPacks(game, "uhd");
        Assert(IncrementalApplyPlanner.AppliedPacks(game, "uhd", "3.9.0").Count == 0,
            "clearing applied packs removes the retry marker");
    }

    private static void TestMarkPredownloadComplete(string root)
    {
        string game = Path.Combine(root, "mark-" + Guid.NewGuid().ToString("N"));
        string ld = Path.Combine(game, "launcherDownload");
        Directory.CreateDirectory(ld);
        string cfg = Path.Combine(ld, "launcherDownloadConfig.json");
        // Official config records a single fixed "UHD" video bundle regardless of the
        // selected quality tier (UHD/HD/SD). This is the exact real-world shape.
        string initial = Json(Dict(
            "version", "4.0.0", "state", "", "isPreDownload", true, "appId", "10003",
            "cacheDirName", "e1a02a10", "reUseCacheDirName", null,
            "packStates", Dict("common", Dict("version", "4.0.0")),
            "bundleStates", Dict("UHD", Dict("state", "", "isPreDownload", true, "isPreDownloadComplete", false))));

        // Every quality tier must mark completion even though only the UHD key exists.
        foreach (string tier in new string[] { "uhd", "hd", "sd" })
        {
            System.IO.File.WriteAllText(cfg, initial, new UTF8Encoding(false));
            Assert(IncrementalApplyPlanner.MarkPredownloadComplete(game, tier, "4.0.0"),
                "mark predownload complete succeeds for tier " + tier);
            string after = System.IO.File.ReadAllText(cfg);
            Assert(after.Contains("\"state\":\"download_completed\""),
                "tier " + tier + " sets top-level state to download_completed");
            Assert(after.Contains("\"isPreDownloadComplete\":true"),
                "tier " + tier + " sets official UHD bundle isPreDownloadComplete true");
            Assert(after.Contains("\"appId\":\"10003\"") && after.Contains("\"cacheDirName\":\"e1a02a10\""),
                "tier " + tier + " preserves other official config fields");
        }

        Assert(IncrementalApplyPlanner.MarkPredownloadComplete(game, "uhd", "4.0.0"),
            "mark predownload complete is idempotent");

        // When the config does carry an exact tier key, that key is marked too.
        string multi = Json(Dict("version", "4.0.0", "isPreDownload", true,
            "bundleStates", Dict(
                "UHD", Dict("state", "", "isPreDownloadComplete", false),
                "HD", Dict("state", "", "isPreDownloadComplete", false))));
        System.IO.File.WriteAllText(cfg, multi, new UTF8Encoding(false));
        Assert(IncrementalApplyPlanner.MarkPredownloadComplete(game, "hd", "4.0.0"),
            "exact tier key is found when present");
        string multiAfter = System.IO.File.ReadAllText(cfg);
        int done = 0, idx = 0;
        while ((idx = multiAfter.IndexOf("\"state\":\"download_completed\"", idx, StringComparison.Ordinal)) >= 0)
        {
            done++; idx += 10;
        }
        Assert(done >= 3, "both exact HD key and fixed UHD key are marked completed");

        // Custom bundle layout with neither tier nor UHD key falls back to marking all.
        string custom = Json(Dict("version", "4.0.0", "isPreDownload", true,
            "bundleStates", Dict("CUSTOM", Dict("state", "", "isPreDownloadComplete", false))));
        System.IO.File.WriteAllText(cfg, custom, new UTF8Encoding(false));
        Assert(IncrementalApplyPlanner.MarkPredownloadComplete(game, "sd", "4.0.0"),
            "custom bundle layout marks all bundles as fallback");
        Assert(System.IO.File.ReadAllText(cfg).Contains("\"isPreDownloadComplete\":true"),
            "fallback marks the custom bundle complete");

        string stale = Json(Dict("version", "3.8.0", "isPreDownload", true,
            "bundleStates", Dict("UHD", Dict("state", ""))));
        System.IO.File.WriteAllText(cfg, stale, new UTF8Encoding(false));
        Assert(!IncrementalApplyPlanner.MarkPredownloadComplete(game, "sd", "4.0.0"),
            "stale version is never marked complete");
        Assert(System.IO.File.ReadAllText(cfg) == stale, "stale config left byte-identical");

        Assert(!IncrementalApplyPlanner.MarkPredownloadComplete(Path.Combine(root, "missing"), "hd", "4.0.0"),
            "missing config returns false without throwing");
    }

    public static int Run()
    {
        Console.WriteLine();
        Console.WriteLine("INCREMENTAL APPLY TESTS");
        string root = Path.Combine(Path.GetTempPath(), "wuwa-apply-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            TestManifestParse();
            TestPlanner(root);
            TestApply(root);
            TestLocalCache(root);
            TestCleanupDownloadedCache(root);
            TestDeferredRegistration(root);
            TestMarkPredownloadComplete(root);
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("  FAIL  unhandled: " + ex);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
        Console.WriteLine("APPLY RESULT passed=" + _passed + " failed=" + _failed);
        return _failed;
    }
}
