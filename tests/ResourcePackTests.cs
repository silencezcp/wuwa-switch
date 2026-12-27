using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WuWaSwitch;

internal static class ResourcePackTests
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

    private static string IndexJson(bool withPredownload)
    {
        Dictionary<string, object> root = Dict(
            "cdnList", new object[] {
                Dict("url", "https://cdn-low.example/", "P", 100, "K1", 1, "K2", 1),
                Dict("url", "https://cdn-best.example/", "P", 900, "K1", 1, "K2", 1),
                Dict("url", "https://cdn-off.example/", "P", 9999, "K1", 0, "K2", 1)
            },
            "bundles", Dict("UHD", Dict(), "HD", Dict(), "SD", Dict()),
            "config", Dict("predownloadSwitch", 1),
            "resourcePacks", Dict(
                "common", Dict("version", "3.8.0", "indexFile", "p/common/indexFile.json", "indexFileMd5", "", "baseUrl", "p/zip/", "size", 100L, "patchType", "patch"),
                "uhd", Dict("version", "3.8.0", "indexFile", "p/uhd/indexFile.json", "indexFileMd5", "", "baseUrl", "p/zip/", "size", 200L, "patchType", "patch"),
                "hd", Dict("version", "3.8.0", "indexFile", "p/hd/indexFile.json", "indexFileMd5", "", "baseUrl", "p/zip/", "size", 150L, "patchType", "patch"),
                "sd", Dict("version", "3.8.0", "indexFile", "p/sd/indexFile.json", "indexFileMd5", "", "baseUrl", "p/zip/", "size", 80L, "patchType", "patch")
            )
        );
        if (withPredownload)
        {
            root["predownload"] = Dict("resourcePacks", Dict(
                "common", Dict("version", "3.9.0", "indexFile", "p/common/3.8.0/indexFile.json", "indexFileMd5", "", "baseUrl", "p/zip/"),
                "uhd", Dict("version", "3.9.0", "indexFile", "p/uhd/3.8.0/indexFile.json", "indexFileMd5", "", "baseUrl", "p/zip/",
                    "patchConfig", new object[] { Dict("version", "3.8.0", "indexFile", "p/uhd/3.8.0/indexFile.json", "indexFileMd5", "", "baseUrl", "p/zip/") })
            ));
        }
        return Json(root);
    }

    private static string ManifestJson(string tier, string md5, long size, string dest)
    {
        return Json(Dict("resource", new object[] {
            Dict("dest", dest ?? ("Client/Content/" + tier + "/a.pak"), "md5", md5, "size", size)
        }));
    }

    public static int Run()
    {
        Console.WriteLine("Official resource pack, predownload and KRApp.conf tests");
        string root = Path.Combine(Path.GetTempPath(), "WuWaResourceTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // KRApp.conf decoding and channel selection.
            string launcher = Path.Combine(root, "launcher");
            string assets = Path.Combine(launcher, "3.2.0.2", "Assets");
            Directory.CreateDirectory(assets);
            string conf = Json(Dict("games", new object[] {
                Dict("resId", "10003", "gameId", "G152", "serverCode", "official", "appKey", "key-cn",
                    "configUrl", "https://index-cn.example/index.json", "backUpConfigUrl", "https://index-cn-bak.example/index.json"),
                Dict("resId", "50004", "gameId", "G153", "serverCode", "official", "appKey", "key-gl",
                    "configUrl", "https://index-gl.example/index.json", "backUpConfigUrl", "https://index-gl-bak.example/index.json")
            }));
            byte[] xored = Encoding.UTF8.GetBytes(conf).Select(b => (byte)(b ^ 0x63)).ToArray();
            File.WriteAllText(Path.Combine(assets, "KRApp.conf"), Convert.ToBase64String(xored).TrimEnd('='));
            OfficialChannel cnChannel = OfficialChannelReader.Read(launcher, "10003");
            OfficialChannel glChannel = OfficialChannelReader.Read(launcher, "50004");
            Assert(cnChannel.ConfigUrl == "https://index-cn.example/index.json" && cnChannel.GameId == "G152",
                "KRApp.conf base64+XOR decoded and CN channel selected by appId");
            Assert(glChannel.ConfigUrl == "https://index-gl.example/index.json" && glChannel.AppKey == "key-gl",
                "global channel selected from the same launcher config");
            bool badConf = false;
            try { OfficialChannelReader.Read(launcher, "99999"); }
            catch (SwitchException) { badConf = true; }
            Assert(badConf, "unknown appId is rejected instead of silently using another game");

            OfficialIndex index = OfficialIndex.Parse(IndexJson(true), "fixture");
            Assert(index.CdnUrl == "https://cdn-best.example/", "CDN node with K1=K2=1 and highest P is chosen");
            Assert(index.Bundles.Count == 3 && index.Pack("uhd").Version == "3.8.0" && index.Pack("uhd").Size == 200L,
                "bundles and per-tier resourcePacks parsed");
            Assert(index.HasPredownload && index.PredownloadPacks["uhd"].FindPatch("3.8.0") != null,
                "predownload section and matching patchConfig entry detected");
            bool frozen = false;
            try { OfficialIndex.Parse(Json(Dict("default", Dict("version", "3.7.1"), "cdnList", new object[] { Dict("url", "https://x/", "P", 1, "K1", 1, "K2", 1) })), "old"); }
            catch (SwitchException) { frozen = true; }
            Assert(frozen, "frozen 3.7 index without resourcePacks is rejected");

            bool badPath = false;
            try { ResourcePackPlanner.NormalizeDest("Client/../Content/UHD/a.pak"); }
            catch (SwitchException) { badPath = true; }
            bool absolutePath = false;
            try { ResourcePackPlanner.NormalizeDest("C:/evil.pak"); }
            catch (SwitchException) { absolutePath = true; }
            Assert(badPath && absolutePath, "traversal and absolute manifest paths are rejected");
            Assert(ResourcePackPlanner.NormalizeDest(@"Client\Content\UHD\a.pak") == "Client/Content/UHD/a.pak",
                "Windows separators normalized and valid paths accepted");

            string client = Path.Combine(root, "client");
            Directory.CreateDirectory(Path.Combine(client, "Client", "Content", "UHD"));
            string payload = "official-pak-payload";
            byte[] payloadBytes = Encoding.UTF8.GetBytes(payload);
            string md5 = ResourceHash.Md5Hex(payloadBytes);
            File.WriteAllBytes(Path.Combine(client, "Client", "Content", "UHD", "a.pak"), payloadBytes);
            string localConfig = Json(Dict("appId", "10003", "version", "", "state", "",
                "bundles", Dict("UHD", Dict("version", "3.8.0", "state", "", "resourcePacks", new object[] { "common", "uhd" }))));
            File.WriteAllText(Path.Combine(client, "launcherDownloadConfig.json"), localConfig, new UTF8Encoding(false));

            string manifest = Json(Dict("resource", new object[] {
                Dict("dest", "Client/Content/UHD/a.pak", "md5", md5, "size", (long)payloadBytes.Length),
                Dict("dest", "Client/Content/UHD/b.pak", "md5", "00000000000000000000000000000000", "size", 99L)
            }));
            byte[] manifestBytes = Encoding.UTF8.GetBytes(manifest);
            Func<string, byte[]> fetch = delegate(string url) { return manifestBytes; };
            ResourcePlan plan = ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, true, false, fetch);
            Assert(plan.FileCount == 2 && plan.Existing == 1 && plan.Missing == 1 && plan.Items.Count == 1,
                "install plan skips valid local file and lists the missing one");
            Assert(plan.Items[0].Url == "https://cdn-best.example/p/zip/Client/Content/UHD/b.pak" && plan.TotalBytes == 99L,
                "CDN URL and required bytes derived from official baseUrl + manifest dest");
            Assert(ResourcePackPlanner.LocalBundleVersion(client, "uhd") == "3.8.0", "local bundle version read from launcherDownloadConfig.json");

            int progressCalls = 0;
            long progressPlanBytes = 0;
            int progressItems = 0;
            int progressTotal = 0;
            ResourceDownloadResult dry = ResourcePackDownloader.Execute(plan, true, null,
                delegate(long done, long total, int items, int all)
                {
                    progressCalls++; progressPlanBytes = total; progressItems = items; progressTotal = all;
                });
            Assert(dry.Skipped == 1 && dry.Failed == 0, "dry-run Execute skips files and writes nothing");
            Assert(progressCalls == 1 && progressItems == 1 && progressTotal == 1 && progressPlanBytes == plan.TotalBytes,
                "Execute reports per-item progress and total bytes for the UI speed display");

            List<TierIntegrity> integrity = ResourceIntegrityChecker.Check(index, Region.China, client, false, fetch);
            TierIntegrity uhdReport = integrity.First(r => r.Tier == "uhd");
            Assert(uhdReport.Checked && !uhdReport.Complete && uhdReport.Missing == 1 && uhdReport.Total == 2,
                "integrity checker flags a tier with a missing official-manifest file");
            TierIntegrity hdReport = integrity.First(r => r.Tier == "hd");
            Assert(!hdReport.Checked && !String.IsNullOrEmpty(hdReport.Error),
                "a tier whose manifest cannot be verified is reported, never assumed complete");
            byte[] completeManifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Content/UHD/a.pak", "md5", md5, "size", (long)payloadBytes.Length)
            })));
            TierIntegrity complete = ResourceIntegrityChecker.CheckTier(index, Region.China, "uhd", client, false,
                delegate(string u) { return completeManifest; });
            Assert(complete.Checked && complete.Complete && complete.Existing == 1,
                "tier matching every official manifest entry is reported complete");
            byte[] wrongMd5Manifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Content/UHD/a.pak", "md5", "00000000000000000000000000000000", "size", (long)payloadBytes.Length)
            })));
            TierIntegrity deep = ResourceIntegrityChecker.CheckTier(index, Region.China, "uhd", client, true,
                delegate(string u) { return wrongMd5Manifest; });
            Assert(deep.Checked && !deep.Complete && deep.Md5Mismatch == 1,
                "deep verification with --force-md5 detects a corrupted file");
            DateTime checkNow = new DateTime(2026, 12, 22, 1, 0, 0, DateTimeKind.Utc);
            Assert(ResourceIntegrityChecker.IsFreshForLaunch(complete, checkNow.AddSeconds(-12), checkNow) &&
                ResourceIntegrityChecker.IsFreshForLaunch(complete, checkNow.AddSeconds(-ResourceIntegrityChecker.LaunchReuseSeconds), checkNow) &&
                ResourceIntegrityChecker.IsFreshForLaunch(uhdReport, checkNow.AddSeconds(-12), checkNow) &&
                !ResourceIntegrityChecker.IsFreshForLaunch(complete, checkNow.AddSeconds(-ResourceIntegrityChecker.LaunchReuseSeconds - 1), checkNow) &&
                !ResourceIntegrityChecker.IsFreshForLaunch(complete, DateTime.MinValue, checkNow) &&
                !ResourceIntegrityChecker.IsFreshForLaunch(complete, checkNow.AddSeconds(5), checkNow) &&
                !ResourceIntegrityChecker.IsFreshForLaunch(hdReport, checkNow.AddSeconds(-12), checkNow),
                "launch reuses a recent completed background check, but rejects stale, invalidated or unchecked reports");

            string manifestCacheDir = Path.Combine(root, "manifest-cache");
            string manifestMd5 = ResourceHash.Md5Hex(manifestBytes);
            int manifestFetchCalls = 0;
            Func<string, byte[]> countingFetch = delegate(string u) { manifestFetchCalls++; return manifestBytes; };
            byte[] cachedFirst = ResourceManifestCache.FetchOrLoad(manifestCacheDir, "https://cdn/uhd.json", manifestMd5, countingFetch);
            byte[] cachedSecond = ResourceManifestCache.FetchOrLoad(manifestCacheDir, "https://cdn/uhd.json", manifestMd5,
                delegate(string u) { throw new Exception("cache should avoid network"); });
            Assert(manifestFetchCalls == 1 && ResourceHash.Md5Hex(cachedFirst) == manifestMd5 && ResourceHash.Md5Hex(cachedSecond) == manifestMd5,
                "verified manifest cache is reused without another network request");
            string cachedFile = Directory.GetFiles(manifestCacheDir, "*.manifest")[0];
            File.WriteAllText(cachedFile, "corrupt");
            manifestFetchCalls = 0;
            byte[] repaired = ResourceManifestCache.FetchOrLoad(manifestCacheDir, "https://cdn/uhd.json", manifestMd5, countingFetch);
            Assert(manifestFetchCalls == 1 && ResourceHash.Md5Hex(repaired) == manifestMd5 &&
                ResourceHash.Md5Hex(File.ReadAllBytes(cachedFile)) == manifestMd5,
                "corrupted manifest cache is refetched and repaired");
            byte[] uncached = ResourceManifestCache.FetchOrLoad(null, "https://cdn/uhd.json", "", countingFetch);
            Assert(manifestFetchCalls == 2 && uncached.Length == manifestBytes.Length,
                "without a cache directory the manifest is always fetched fresh");

            // Verified flag persists a successful pass and is bound to a path/version fingerprint.
            string flagRoot = Path.Combine(root, "flag-app");
            ManagerOptions flagOptions = new ManagerOptions();
            flagOptions.AppRoot = flagRoot;
            flagOptions.LauncherChinaDir = launcher;
            flagOptions.LauncherGlobalDir = Path.Combine(root, "launcher-global");
            flagOptions.ChinaSnapshotDirOverride = client;
            string flagFp = ResourceIntegrityFlagStore.Fingerprint(flagOptions, Region.China, "4.0.0");
            Dictionary<string, string> flagFps = new Dictionary<string, string>();
            flagFps["cn"] = flagFp;
            flagFps["global"] = ResourceIntegrityFlagStore.Fingerprint(flagOptions, Region.Global, "");
            Dictionary<string, TierIntegrity> flagReports = new Dictionary<string, TierIntegrity>();
            TierIntegrity flagUhd = new TierIntegrity();
            flagUhd.Tier = "uhd"; flagUhd.Checked = true; flagUhd.Complete = true;
            flagUhd.Total = 2; flagUhd.Existing = 2; flagUhd.CheckedUtc = checkNow;
            flagReports["cn:uhd"] = flagUhd;
            TierIntegrity flagHd = new TierIntegrity();
            flagHd.Tier = "hd"; flagHd.Checked = true; flagHd.Complete = false;
            flagHd.Total = 2; flagHd.Existing = 1; flagHd.Missing = 1; flagHd.MissingBytes = 99; flagHd.CheckedUtc = checkNow;
            flagReports["cn:hd"] = flagHd;
            ResourceIntegrityFlagStore.Save(flagRoot, flagReports, flagFps, checkNow);
            IntegrityFlagSnapshot flagLoaded = ResourceIntegrityFlagStore.Load(flagRoot);
            Assert(flagLoaded != null && flagLoaded.Fingerprints["cn"] == flagFp &&
                flagLoaded.VerifiedUtc == checkNow &&
                flagLoaded.Reports["cn:uhd"].Complete && flagLoaded.Reports["cn:uhd"].Total == 2 &&
                !flagLoaded.Reports["cn:hd"].Complete && flagLoaded.Reports["cn:hd"].Missing == 1 &&
                flagLoaded.Reports["cn:hd"].MissingBytes == 99,
                "verified flag round-trips tier reports and fingerprints");
            string updatedConfig = Json(Dict("appId", "10003", "version", "", "state", "",
                "bundles", Dict("UHD", Dict("version", "4.0.0", "state", "", "resourcePacks", new object[] { "common", "uhd" }))));
            File.WriteAllText(Path.Combine(client, "launcherDownloadConfig.json"), updatedConfig, new UTF8Encoding(false));
            string changedFp = ResourceIntegrityFlagStore.Fingerprint(flagOptions, Region.China, "4.0.0");
            Assert(changedFp != flagFp, "fingerprint changes when a local bundle version changes");
            File.WriteAllText(Path.Combine(client, "launcherDownloadConfig.json"), localConfig, new UTF8Encoding(false));
            File.WriteAllText(ResourceIntegrityFlagStore.PathFor(flagRoot), "{broken");
            Assert(ResourceIntegrityFlagStore.Load(flagRoot) == null, "corrupt verified flag is ignored");
            ResourceIntegrityFlagStore.Delete(flagRoot);
            Assert(ResourceIntegrityFlagStore.Load(flagRoot) == null, "deleting the verified flag leaves no stale result");

            // Both the UI tier button and the CLI must resolve the same client directory.
            ManagerOptions opts = new ManagerOptions();
            opts.AppRoot = Path.Combine(root, "switch");
            opts.LauncherChinaDir = launcher;
            opts.ChinaSnapshotDirOverride = client;
            Assert(ResourcePackPlanner.ResolveClientDir(opts, Region.China) == client,
                "configured snapshot client with launcherDownloadConfig.json is chosen");
            opts.ChinaSnapshotDirOverride = Path.Combine(root, "missing-snapshot");
            string legacyClient = opts.LegacyGameDir(Region.China);
            Directory.CreateDirectory(legacyClient);
            File.WriteAllText(Path.Combine(legacyClient, "launcherDownloadConfig.json"), localConfig, new UTF8Encoding(false));
            Assert(ResourcePackPlanner.ResolveClientDir(opts, Region.China) == legacyClient,
                "fallback to real launcher-side game directory when snapshot has no config");

            byte[] optionalManifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Saved/Resources/3.8.0/Option_Pack_DianDaoTa_UHD/Base/a.sig", "md5", md5, "size", (long)payloadBytes.Length)
            })));
            ResourcePlan optionalPlan = ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, false, false,
                delegate(string u) { return optionalManifest; });
            Assert(optionalPlan.FileCount == 1 && optionalPlan.Existing == 0,
                "official versioned Client/Saved/Resources optional-pack path is allowed");
            byte[] videoManifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Saved/Resources/Video/uhd/Paks/512_1/Video_512_1-UHD-WindowsNoEditor.pak", "md5", md5, "size", (long)payloadBytes.Length)
            })));
            ResourcePlan videoPlan = ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, false, false,
                delegate(string u) { return videoManifest; });
            Assert(videoPlan.FileCount == 0 && videoPlan.Items.Count == 0 && videoPlan.TotalBytes == 0,
                "game-managed 4.0 video packs under Client/Saved/Resources/Video are excluded from install plans");
            byte[] otherTierVideo = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Saved/Resources/Video/hd/Paks/512_1/Video_512_1-HD-WindowsNoEditor.pak", "md5", md5, "size", (long)payloadBytes.Length)
            })));
            ResourcePlan otherTierVideoPlan = ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, false, false,
                delegate(string u) { return otherTierVideo; });
            Assert(otherTierVideoPlan.FileCount == 0,
                "game-managed video entries are ignored regardless of tier instead of being rejected or downloaded");
            byte[] mixedVideoManifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Content/UHD/a.pak", "md5", md5, "size", (long)payloadBytes.Length),
                Dict("dest", "Client/Saved/Resources/Video/uhd/Paks/518_1/Video_518_1-UHD-WindowsNoEditor.pak", "md5", "00000000000000000000000000000000", "size", 1L)
            })));
            ResourcePlan mixedVideoPlan = ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, false, false,
                delegate(string u) { return mixedVideoManifest; });
            Assert(mixedVideoPlan.FileCount == 1 && mixedVideoPlan.Existing == 1 && mixedVideoPlan.Items.Count == 0,
                "a stale video entry never fails integrity checks or triggers a download when core files are complete");
            byte[] futureResourceManifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Saved/Resources/Audio/uhd/a.pak", "md5", md5, "size", (long)payloadBytes.Length)
            })));
            Assert(ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, false, false,
                delegate(string u) { return futureResourceManifest; }).FileCount == 1,
                "future tier-scoped resource directory under Client/Saved/Resources is accepted structurally");
            byte[] unscopedResourceManifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Saved/Resources/Audio/base/a.pak", "md5", md5, "size", (long)payloadBytes.Length)
            })));
            bool unscopedBlocked = false;
            try { ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, false, false, delegate(string u) { return unscopedResourceManifest; }); }
            catch (SwitchException) { unscopedBlocked = true; }
            Assert(unscopedBlocked, "resource path without a tier scope is rejected");
            byte[] outsideClientManifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Other/uhd/a.pak", "md5", md5, "size", (long)payloadBytes.Length)
            })));
            bool outsideClientBlocked = false;
            try { ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, false, false, delegate(string u) { return outsideClientManifest; }); }
            catch (SwitchException) { outsideClientBlocked = true; }
            Assert(outsideClientBlocked, "path outside the Client directory is rejected");
            byte[] wrongVersionManifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Saved/Resources/3.7.0/Option/a.sig", "md5", md5, "size", (long)payloadBytes.Length)
            })));
            bool wrongVersion = false;
            try { ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, false, false, delegate(string u) { return wrongVersionManifest; }); }
            catch (SwitchException) { wrongVersion = true; }
            Assert(wrongVersion, "optional-pack path from a different game version is rejected");

            bool crossTier = false;
            byte[] badManifest = Encoding.UTF8.GetBytes(ManifestJson("HD", md5, 10L, null));
            try { ResourcePackPlanner.BuildInstallPlan(index, Region.China, "uhd", client, false, false, delegate(string u) { return badManifest; }); }
            catch (SwitchException) { crossTier = true; }
            Assert(crossTier, "manifest writing into another tier directory is rejected");

            bool globalBlocked = false;
            try { ResourcePackPlanner.BuildInstallPlan(index, Region.Global, "uhd", client, false, false, fetch); }
            catch (SwitchException) { globalBlocked = true; }
            Assert(globalBlocked, "global non-HD tier blocked without --allow-untested");
            Assert(ResourcePackPlanner.BuildInstallPlan(index, Region.Global, "uhd", client, false, true, fetch).FileCount == 2,
                "global experimental tier allowed with explicit --allow-untested");

            string cacheRoot = Path.Combine(root, "cache");
            ResourcePlan pre = ResourcePackPlanner.BuildPredownloadPlan(index, Region.China, "uhd", client, cacheRoot, fetch);
            Assert(pre.IsPredownload && pre.FromVersion == "3.8.0" && pre.Version == "3.9.0" &&
                pre.RootDir == Path.GetFullPath(Path.Combine(cacheRoot, "cn", "uhd")),
                "predownload plan is isolated in cache and uses local version as patch source");
            string planFile = Path.Combine(pre.RootDir, "wuwa-switch-plan.json");
            ResourcePackDownloader.WritePlanFile(pre, planFile);
            string planText = File.ReadAllText(planFile, Encoding.UTF8);
            Assert(planText.Contains("wuwa-switch-resource-plan") && planText.Contains("isPredownload") && planText.Contains("b.pak"),
                "predownload plan file records schema, files and metadata");

            // Default layout must mirror the official launcher: <game>/launcherDownload/<tier>/<version>.
            byte[] mixedManifest = Encoding.UTF8.GetBytes(Json(Dict("resource", new object[] {
                Dict("dest", "Client/Content/UHD/c.pak", "md5", "00000000000000000000000000000000", "size", 12L, "fromFolder", "p/from/"),
                Dict("dest", "3.8.0_3.9.0_group_0.krpdiff", "md5", "00000000000000000000000000000000", "size", 13L)
            })));
            Func<string, byte[]> preFetch = delegate(string u) { return mixedManifest; };
            ResourcePlan officialPre = ResourcePackPlanner.BuildPredownloadPlan(index, Region.China, "uhd", client, null, preFetch);
            Assert(officialPre.OfficialLayout && officialPre.RootDir ==
                Path.GetFullPath(Path.Combine(client, "launcherDownload", "uhd", "3.9.0")),
                "default predownload root is the official launcherDownload/<tier>/<version> layout");
            Assert(officialPre.Items.Count == 2 &&
                officialPre.Items[0].Url == "https://cdn-best.example/p/from/Client/Content/UHD/c.pak",
                "manifest fromFolder overrides the patch baseUrl for full files");
            Assert(officialPre.Items[1].Url == "https://cdn-best.example/p/zip/3.8.0_3.9.0_group_0.krpdiff",
                ".krpdiff entries without fromFolder use the patch baseUrl");
            string officialPlanFile = Path.Combine(officialPre.RootDir, "wuwa-switch-plan.json");
            ResourcePackDownloader.WritePlanFile(officialPre, officialPlanFile);
            Assert(File.ReadAllText(officialPlanFile, Encoding.UTF8).Contains("\"officialLayout\":true"),
                "plan file records whether the official launcherDownload layout is used");
            Assert(!pre.OfficialLayout, "explicit cache root still uses the isolated cache");

            // A completed predownload keeps the official manifest next to its files:
            // re-opening the window must not hit the CDN or re-hash tens of GiB.
            string localCache = Path.Combine(client, "launcherDownload", "uhd", "3.9.0");
            Directory.CreateDirectory(Path.Combine(localCache, "Client", "Content", "UHD"));
            File.WriteAllText(Path.Combine(localCache, "gameResources.json"),
                Encoding.UTF8.GetString(mixedManifest), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(localCache, "Client", "Content", "UHD", "c.pak"), "123456789012");
            File.WriteAllText(Path.Combine(localCache, "3.8.0_3.9.0_group_0.krpdiff"), "1234567890123");
            Func<string, byte[]> networkMustFail = delegate(string u) { throw new Exception("network must not be used"); };
            int cacheProgressCalls = 0;
            ResourcePlan cached = ResourcePackPlanner.BuildPredownloadPack(index, Region.China, "uhd", client,
                null, null, networkMustFail, false, delegate(string s) { cacheProgressCalls++; });
            Assert(cached.FileCount == 2 && cached.Items.Count == 0,
                "completed predownload verifies from cached manifest without network or full MD5");
            Assert(cacheProgressCalls > 0, "predownload plan reports cache verification progress");

            bool md5Guard = false;
            PackInfo strict = index.Pack("uhd");
            OfficialIndex strictIndex = OfficialIndex.Parse(IndexJson(true), "fixture");
            strictIndex.Pack("uhd").IndexFileMd5 = "11111111111111111111111111111111";
            try { ResourcePackPlanner.BuildInstallPlan(strictIndex, Region.China, "uhd", client, false, false, fetch); }
            catch (SwitchException) { md5Guard = true; }
            Assert(md5Guard, "official indexFileMd5 is enforced before a manifest is trusted");

            // Version fallback: launcherDownloadConfig/<tier>.json and the official
            // launcherDownload/<tier>/<version> cache, plus explicit --from-version.
            string client2 = Path.Combine(root, "client2");
            Directory.CreateDirectory(Path.Combine(client2, "launcherDownload", "uhd", "3.8.0"));
            Directory.CreateDirectory(Path.Combine(client2, "launcherDownloadConfig"));
            File.WriteAllText(Path.Combine(client2, "launcherDownload", "uhd", "3.8.0", "gameResources.json"), "{}", new UTF8Encoding(false));
            ResourcePlan inferred = ResourcePackPlanner.BuildPredownloadPlan(index, Region.China, "uhd", client2, null, preFetch);
            Assert(inferred.FromVersion == "3.8.0" && inferred.OfficialLayout,
                "patch source version is inferred from the official launcherDownload cache");
            File.WriteAllText(Path.Combine(client2, "launcherDownloadConfig", "uhd.json"), "{\"packName\":\"uhd\",\"version\":\"3.8.0\"}", new UTF8Encoding(false));
            Assert(ResourcePackPlanner.LocalBundleVersion(client2, "uhd") == "3.8.0",
                "per-tier version marker is read when the root config has no bundle");
            bool overrideRejected = false;
            try { ResourcePackPlanner.BuildPredownloadPlan(index, Region.China, "uhd", client, null, "9.9.9", preFetch); }
            catch (SwitchException) { overrideRejected = true; }
            Assert(overrideRejected, "explicit --from-version is honoured instead of silently guessing");

            // Multi-connection downloader: large files fan out into Range segments that
            // cover the file exactly once, so parallel connections cannot corrupt output.
            Assert(HttpResource.ParallelSegments(3L * 1024 * 1024) == 1, "small files stay on one connection");
            Assert(HttpResource.ParallelSegments(100L * 1024 * 1024) == 8 &&
                HttpResource.ParallelSegments(1024L * 1024 * 1024) == 8 &&
                HttpResource.ParallelSegments(5L * 1024 * 1024) == 2,
                "large files use up to eight Range segments while medium files split proportionally");
            Assert(ResourcePackPlanner.JoinUrl("https://cdn.example/root/resources", "3.8.0_4.0.0_group_24.krpdiff") ==
                "https://cdn.example/root/resources/3.8.0_4.0.0_group_24.krpdiff" &&
                ResourcePackPlanner.JoinUrl("https://cdn.example/root/zip/", "Client/Content/UHD/a.pak") ==
                "https://cdn.example/root/zip/Client/Content/UHD/a.pak" &&
                ResourcePackPlanner.JoinUrl("https://cdn.example/root/", "/x/y.bin") ==
                "https://cdn.example/root/x/y.bin",
                "CDN baseUrl joins with exactly one slash even when index.json omits the trailing slash");
            Assert(ResourcePackDownloader.FormatSpeed(512) == "512 B/s" &&
                ResourcePackDownloader.FormatSpeed(139046) == "135.8 KB/s" &&
                ResourcePackDownloader.FormatSpeed(45.4 * 1024 * 1024) == "45.4 MB/s" &&
                ResourcePackDownloader.FormatSpeed(1.5 * 1024 * 1024 * 1024) == "1.50 GB/s",
                "download speed dynamically switches between B/s, KB/s, MB/s and GB/s");
            Assert(ResourcePackDownloader.FormatSize(770048) == "752.0 KB" &&
                ResourcePackDownloader.FormatSize(18L * 1024 * 1024 * 1024) == "18.00 GB",
                "transferred size dynamically shows KB / MB / GB instead of raw bytes");
            Assert(ResourcePackDownloader.FormatEta(10L * 1024 * 1024 * 1024, 10.0 * 1024 * 1024) == "预计剩余 00:17:04" &&
                ResourcePackDownloader.FormatEta(0, 0) == "预计剩余 00:00:00" &&
                ResourcePackDownloader.FormatEta(1000, 0) == "预计剩余 --:--:--",
                "ETA uses remaining bytes divided by smoothed speed, and shows placeholders until speed is known");
            long splitSize = 100L * 1024 * 1024 + 17;
            long[] segStarts, segEnds;
            HttpResource.SplitRange(splitSize, 8, out segStarts, out segEnds);
            bool contiguous = segStarts.Length == 8 && segStarts[0] == 0 && segEnds[segEnds.Length - 1] == splitSize - 1;
            long covered = 0;
            for (int i = 0; i < segStarts.Length; i++)
            {
                if (i > 0 && segStarts[i] != segEnds[i - 1] + 1) contiguous = false;
                if (segEnds[i] < segStarts[i]) contiguous = false;
                else covered += segEnds[i] - segStarts[i] + 1;
            }
            Assert(contiguous && covered == splitSize,
                "Range segments cover every byte exactly once with no gap or overlap");

            // Opt-in live check (set WUWA_LIVE_DL_TEST=1) against the real official CDN:
            // downloads one 12-60 MiB pending pack file through the parallel Range path.
            if (Environment.GetEnvironmentVariable("WUWA_LIVE_DL_TEST") == "1")
            {
                ManagerOptions liveOptions = ManagerOptions.Defaults();
                string liveClient = Path.Combine(root, "live-client");
                Directory.CreateDirectory(liveClient);
                OfficialChannel liveChannel = OfficialChannelReader.Read(liveOptions.LauncherDir(Region.China), "10003");
                OfficialIndex liveIndex = ResourcePackPlanner.FetchIndex(liveChannel);
                ResourcePlan livePlan = ResourcePackPlanner.BuildInstallPlan(liveIndex, Region.China, "uhd", liveClient,
                    false, true, null);
                DownloadItem livePick = null;
                foreach (DownloadItem it in livePlan.Items)
                    if (it.Entry.Size >= 12L * 1024 * 1024 && it.Entry.Size <= 60L * 1024 * 1024) { livePick = it; break; }
                if (livePick != null)
                {
                    string liveDest = Path.Combine(root, "live-" + Path.GetFileName(livePick.Entry.Dest));
                    DateTime liveStart = DateTime.UtcNow;
                    long liveLast = 0;
                    HttpResource.DownloadFile(livePick.Url, liveDest, livePick.Entry.Size, livePick.Entry.Md5,
                        delegate(long done, long total)
                        {
                            if (done - liveLast >= 8L * 1024 * 1024 || done == total)
                            {
                                liveLast = done;
                                double sec = Math.Max(0.001, (DateTime.UtcNow - liveStart).TotalSeconds);
                                Console.WriteLine("  LIVE " + ResourcePackDownloader.FormatBytes(done) + "/" +
                                    ResourcePackDownloader.FormatBytes(total) + "  " +
                                    ResourcePackDownloader.FormatBytes((long)(done / sec)) + "/s");
                            }
                        });
                    double liveSeconds = (DateTime.UtcNow - liveStart).TotalSeconds;
                    Console.WriteLine("  LIVE OK " + Path.GetFileName(livePick.Entry.Dest) + " " +
                        ResourcePackDownloader.FormatBytes(livePick.Entry.Size) + " in " + liveSeconds.ToString("0.00") +
                        "s = " + ResourcePackDownloader.FormatBytes((long)(livePick.Entry.Size / Math.Max(0.001, liveSeconds))) +
                        "/s, segments=" + HttpResource.ParallelSegments(livePick.Entry.Size));
                    Assert(File.Exists(liveDest) && new FileInfo(liveDest).Length == livePick.Entry.Size,
                        "live CDN parallel download writes the full file");
                }
                else Console.WriteLine("  LIVE skipped (no pending 12-60 MiB file)");
            }
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("UNHANDLED RESOURCE TEST: " + ex);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
        Console.WriteLine("RESOURCE RESULT passed=" + _passed + " failed=" + _failed);
        return _failed;
    }
}
