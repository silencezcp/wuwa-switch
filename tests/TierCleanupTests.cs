using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using WuWaSwitch;

internal static class TierCleanupTests
{
    private static int _passed;
    private static int _failed;

    private static void Assert(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  PASS  " + name); }
        else { _failed++; Console.WriteLine("  FAIL  " + name); }
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static string Read(string path) { return File.ReadAllText(path, Encoding.UTF8); }

    public static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "WuWaTierCleanup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Console.WriteLine("Tier cleanup (delete SD / HD / UHD)");
            string client = Path.Combine(root, "client");
            ManagerOptions options = new ManagerOptions();
            options.AppRoot = Path.Combine(root, "switch");
            options.LauncherChinaDir = Path.Combine(root, "launcher");
            options.LauncherGlobalDir = Path.Combine(root, "launcher-global");
            options.ChinaSnapshotDirOverride = client;
            options.GlobalSnapshotDirOverride = Path.Combine(root, "missing-client");

            Write(Path.Combine(client, "launcherDownloadConfig.json"),
                "{\"appId\":\"10003\",\"version\":\"\",\"state\":\"\",\"keep\":true,\"bundles\":{" +
                "\"UHD\":{\"version\":\"4.0.0\",\"resourcePacks\":[\"common\",\"uhd\"]}," +
                "\"SD\":{\"version\":\"3.8.0\",\"resourcePacks\":[\"common\",\"sd\"]}," +
                "\"HD\":{\"version\":\"3.8.0\",\"resourcePacks\":[\"common\",\"hd\"]}}}");

            // UHD = 59 bytes of game content + 9 bytes of launcherDownload cache.
            Write(Path.Combine(client, "Client", "Content", "UHD", "pakchunk0-UHD-WindowsNoEditor.pak"), "UHD-PAK-123456");
            Write(Path.Combine(client, "Client", "Content", "SD", "pakchunk0-SD-WindowsNoEditor.pak"), "SD-PAK");
            Write(Path.Combine(client, "Client", "Content", "Paks", "pakchunk0-WindowsNoEditor.pak"), "SHARED-BASE");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Option_Pack_Test_UHD", "x.bin"), "UHD-OPT");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Option_Pack_Test_SD", "y.bin"), "SD-OPT");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Option_Pack_Test", "shared.bin"), "SHARED-OPT");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Resource_UHD", "z.bin"), "UHD-RES");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Resource_SD", "w.bin"), "SD-RES");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Mount", "MountOption_Pack_Test_UHD.txt"), "MOUNT-UHD");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Mount", "MountResource_UHD.txt"), "MR-UHD");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Mount", "MountOption_Pack_Test_SD.txt"), "MOUNT-SD");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Mount", "MountResource.txt"), "MR");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "ResManifest", "ManifestOption_Pack_Test_UHD_3.8.17.txt"), "MAN-UHD");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "ResManifest", "ManifestResource_SD_3.8.17.txt"), "MAN-SD");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "Video", "uhd", "v.mp4"), "VIDEO-UHD");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "Video", "sd", "v.mp4"), "VIDEO-SD");
            Write(Path.Combine(client, "Client", "Saved", "Resources", "Video", "base.mp4"), "VIDEO-BASE");
            Write(Path.Combine(client, "launcherDownload", "uhd", "4.0.0", "prediff.krpdiff"), "UHD-CACHE");
            Write(Path.Combine(client, "launcherDownload", "sd", "3.8.0", "sd.krpdiff"), "SD-CACHE");
            Write(Path.Combine(client, "launcherDownload", "common", "4.0.0", "common.bin"), "COMMON-CACHE");
            Write(Path.Combine(client, "launcherDownload", "launcherDownloadConfig.json"),
                "{\"version\":\"4.0.0\",\"isPreDownload\":true,\"appId\":\"10003\",\"packStates\":{" +
                "\"common\":{\"version\":\"4.0.0\"},\"sd\":{\"version\":\"4.0.0\"},\"uhd\":{\"version\":\"4.0.0\"}}," +
                "\"bundleStates\":{\"SD\":{\"state\":\"\"},\"UHD\":{\"state\":\"download_completed\"}}}");
            Write(Path.Combine(client, "launcherDownloadConfig", "uhd.json"), "{\"version\":\"3.8.0\"}");
            Write(Path.Combine(client, "launcherDownloadConfig", "sd.json"), "{\"version\":\"3.8.0\"}");
            Write(Path.Combine(client, "launcherDownloadConfig", "common.json"), "{\"version\":\"3.8.0\"}");

            TierRemovalPlan plan = TierResourceRemover.Plan(options, Region.China, "uhd");
            Assert(plan.Scanned && String.IsNullOrEmpty(plan.Error) && plan.TierUpper == "UHD",
                "cleanup plan resolves the requested tier and client");
            Assert(plan.GameBytes == 59 && plan.CacheBytes == 9 && plan.TotalBytes == 68,
                "cleanup plan sums tier content, optional/video resources, manifests and cache only");
            Assert(plan.Items.Count == 8 && plan.GameFiles == 7 && plan.CacheFiles == 1,
                "cleanup plan lists the UHD pack dir, optional dirs, video dir, manifest/mount files and uhd cache");
            bool includesShared = false;
            foreach (TierRemovalItem item in plan.Items)
                if (item.Path.IndexOf("Paks", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.Path.IndexOf("common", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.Path.EndsWith("Option_Pack_Test", StringComparison.OrdinalIgnoreCase) ||
                    item.Path.EndsWith("Video\\base.mp4", StringComparison.OrdinalIgnoreCase)) includesShared = true;
            Assert(!includesShared, "cleanup plan never includes shared Paks, common cache, base optional packs or SD data");
            Assert(plan.HasRegistration, "cleanup plan detects UHD version registrations in both configs and marker files");

            int dryLines = 0;
            TierRemovalResult dry = TierResourceRemover.Execute(options, Region.China, "uhd", plan, true,
                delegate(string s) { dryLines++; });
            Assert(dry.DryRun && dry.Errors.Count == 0 && dry.RemovedBytes == 68 && dryLines == 9 && dry.ConfigUpdated,
                "dry-run reports every planned removal without touching files");
            Assert(File.Exists(Path.Combine(client, "Client", "Content", "UHD", "pakchunk0-UHD-WindowsNoEditor.pak")) &&
                File.Exists(Path.Combine(client, "launcherDownload", "uhd", "4.0.0", "prediff.krpdiff")),
                "dry-run leaves UHD content and cache untouched");

            List<string> logs = new List<string>();
            TierRemovalResult result = TierResourceRemover.Execute(options, Region.China, "uhd", plan, false,
                delegate(string s) { logs.Add(s); });
            Assert(result.Errors.Count == 0 && result.RemovedBytes == 68 && result.RemovedFiles == 8 && result.RemovedEntries == 8,
                "real removal deletes all planned UHD entries and reports bytes/files");
            Assert(!Directory.Exists(Path.Combine(client, "Client", "Content", "UHD")) &&
                !Directory.Exists(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Option_Pack_Test_UHD")) &&
                !Directory.Exists(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Resource_UHD")) &&
                !Directory.Exists(Path.Combine(client, "Client", "Saved", "Resources", "Video", "uhd")) &&
                !File.Exists(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Mount", "MountOption_Pack_Test_UHD.txt")) &&
                !File.Exists(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "ResManifest", "ManifestOption_Pack_Test_UHD_3.8.17.txt")) &&
                !Directory.Exists(Path.Combine(client, "launcherDownload", "uhd")),
                "UHD pack folder, tier-only optional/video resources and uhd cache folder are gone");
            Assert(Directory.Exists(Path.Combine(client, "Client", "Content", "SD")) &&
                File.Exists(Path.Combine(client, "Client", "Content", "Paks", "pakchunk0-WindowsNoEditor.pak")) &&
                File.Exists(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Option_Pack_Test", "shared.bin")) &&
                File.Exists(Path.Combine(client, "Client", "Saved", "Resources", "3.8.0", "Option_Pack_Test_SD", "y.bin")) &&
                File.Exists(Path.Combine(client, "Client", "Saved", "Resources", "Video", "sd", "v.mp4")) &&
                File.Exists(Path.Combine(client, "Client", "Saved", "Resources", "Video", "base.mp4")) &&
                File.Exists(Path.Combine(client, "launcherDownload", "common", "4.0.0", "common.bin")) &&
                File.Exists(Path.Combine(client, "launcherDownload", "sd", "3.8.0", "sd.krpdiff")),
                "SD content, shared Paks, base optional/video files and common cache are preserved");

            IDictionary<string, object> rootConfig = JsonCodec.Object(
                JsonCodec.Parse(Read(Path.Combine(client, "launcherDownloadConfig.json"))), "root config");
            IDictionary<string, object> bundles = rootConfig["bundles"] as IDictionary<string, object>;
            Assert(bundles != null && !bundles.ContainsKey("UHD") && bundles.ContainsKey("SD") && bundles.ContainsKey("HD") &&
                Convert.ToString(rootConfig["appId"]) == "10003" && rootConfig["keep"] is bool && (bool)rootConfig["keep"],
                "root launcherDownloadConfig removes only the UHD bundle and preserves SD, HD and unknown fields");
            IDictionary<string, object> dlConfig = JsonCodec.Object(
                JsonCodec.Parse(Read(Path.Combine(client, "launcherDownload", "launcherDownloadConfig.json"))), "download config");
            IDictionary<string, object> packStates = dlConfig["packStates"] as IDictionary<string, object>;
            IDictionary<string, object> bundleStates = dlConfig["bundleStates"] as IDictionary<string, object>;
            Assert(packStates != null && packStates.ContainsKey("common") && packStates.ContainsKey("sd") && !packStates.ContainsKey("uhd") &&
                bundleStates != null && bundleStates.ContainsKey("SD") && !bundleStates.ContainsKey("UHD"),
                "launcherDownload config drops UHD pack/bundle states while keeping common and SD");
            Assert(!File.Exists(Path.Combine(client, "launcherDownloadConfig", "uhd.json")) &&
                File.Exists(Path.Combine(client, "launcherDownloadConfig", "sd.json")) &&
                File.Exists(Path.Combine(client, "launcherDownloadConfig", "common.json")),
                "tier version marker uhd.json is removed while other tier markers stay");

            TierRemovalPlan after = TierResourceRemover.Plan(options, Region.China, "uhd");
            Assert(after.Scanned && !after.AnythingToRemove && after.TotalBytes == 0,
                "re-planning UHD after removal finds nothing left to delete");

            TierRemovalPlan sdPlan = TierResourceRemover.Plan(options, Region.China, "sd");
            Assert(sdPlan.AnythingToRemove && sdPlan.HasRegistration && sdPlan.CacheBytes == 8 && sdPlan.TotalBytes > 0,
                "SD remains independently deletable after UHD removal");

            TierRemovalPlan bad = TierResourceRemover.Plan(options, Region.China, "4k");
            Assert(!String.IsNullOrEmpty(bad.Error) && bad.Items.Count == 0,
                "invalid tier names are rejected without building a cleanup plan");
            TierRemovalPlan missing = TierResourceRemover.Plan(options, Region.Global, "hd");
            Assert(!String.IsNullOrEmpty(missing.Error) && !missing.AnythingToRemove,
                "missing client directory yields a descriptive cleanup error, not a deletion");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("UNHANDLED TIER CLEANUP TEST: " + ex);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
        Console.WriteLine("TIER CLEANUP RESULT passed=" + _passed + " failed=" + _failed);
        return _failed;
    }
}
