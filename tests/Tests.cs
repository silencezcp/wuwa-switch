using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WuWaSwitch;

internal static class Tests
{
    private static int _passed;
    private static int _failed;

    private static void Assert(bool condition, string name)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("  PASS  " + name);
        }
        else
        {
            _failed++;
            Console.WriteLine("  FAIL  " + name);
        }
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static string Read(string path) { return File.ReadAllText(path, Encoding.UTF8); }

    private sealed class Fixture : IDisposable
    {
        public string Root;
        public string CnLauncher;
        public string GlobalLauncher;
        public ManagerOptions Options;
        public Manager Manager;
        public List<string> Running = new List<string>();

        public Fixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "WuWaSwitchTests-" + Guid.NewGuid().ToString("N"));
            CnLauncher = Path.Combine(Root, "KuroGames Launcher");
            GlobalLauncher = Path.Combine(Root, "KuroGames Launcher oversea", "KuroGames Launcher");
            Options = new ManagerOptions();
            Options.AppRoot = Path.Combine(Root, "WuWa Switch");
            Options.LauncherChinaDir = CnLauncher;
            Options.LauncherGlobalDir = GlobalLauncher;
            Manager = new Manager(Options, delegate { return Running.ToArray(); });
            MakeLauncher(CnLauncher, "cn", "10003", "SD", "3.8.0", 128);
            MakeLauncher(GlobalLauncher, "global", "50004", "UHD", "3.8.0", 256);
        }

        private static void MakeLauncher(string root, string key, string appId, string tier, string version, int payload)
        {
            Directory.CreateDirectory(root);
            Write(Path.Combine(root, "launcher.exe"), "official-launcher-" + key);
            Write(Path.Combine(root, "uninst.exe"), "official-uninstall-" + key);
            Write(Path.Combine(root, "3.2.0.2", "launcher_main.exe"), "official-main-" + key);
            string game = Path.Combine(root, "Wuthering Waves Game");
            Write(Path.Combine(game, "Wuthering Waves.exe"), "game-exe-" + key);
            Write(Path.Combine(game, "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe"), "client-" + key);
            Write(Path.Combine(game, "Client", "Content", "Paks", "pakchunk0-WindowsNoEditor.pak"), new string((char)('a' + key.Length), payload));
            Write(Path.Combine(game, "launcherDownloadConfig.json"), "{\"appId\":\"" + appId + "\",\"version\":\"\",\"state\":\"\",\"bundles\":{\"" + tier + "\":{\"version\":\"" + version + "\",\"state\":\"\",\"resourcePacks\":[\"common\",\"" + tier.ToLowerInvariant() + "\"]}}}");
        }

        public void Dispose()
        {
            if (Environment.GetEnvironmentVariable("WUWA_TEST_KEEP") == "1") return;
            try
            {
                ManagerStatus s = Manager.Inspect(false);
                if (s.Regions.Any(x => x.LegacyLinkExists()) && s.Regions.All(x => x.SnapshotExists))
                {
                    try { Manager.RestoreLegacy(); } catch { }
                }
                DeleteTree(Root);
            }
            catch { }
        }

        private static void DeleteTree(string path)
        {
            if (!Directory.Exists(path)) return;
            foreach (string entry in Directory.GetFileSystemEntries(path))
            {
                FileAttributes attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(entry, false);
                }
                else if ((attrs & FileAttributes.Directory) != 0)
                {
                    DeleteTree(entry);
                }
                else
                {
                    File.SetAttributes(entry, FileAttributes.Normal);
                    File.Delete(entry);
                }
            }
            Directory.Delete(path, false);
        }
    }

    private static bool LegacyLinkExists(this RegionSnapshotInfo info) { return info.LauncherLinkExists; }

    private static void TestInitialInspect()
    {
        Console.WriteLine("Initial inspection");
        using (Fixture f = new Fixture())
        {
            ManagerStatus s = f.Manager.Inspect(true);
            Assert(!s.IsReady, "legacy layout is not yet managed");
            Assert(s.CanMigrate, "legacy layout can be migrated");
            Assert(s.ActiveKey == null, "no active key before migration");
            Assert(s.For(Region.China).GameVersion == "3.8.0" && s.For(Region.China).ResourceTier == "SD", "CN metadata read correctly");
            Assert(s.For(Region.Global).ResourceTier == "UHD" && s.For(Region.Global).AppId == "50004", "Global metadata read correctly");
            Assert(s.For(Region.China).GameFiles == 4, "file count computed");
            Assert(s.For(Region.Global).GameBytes > 256, "size computed");
        }
    }

    private static void TestMigrateSwitchRestore()
    {
        Console.WriteLine("Migration, switching, update isolation, and restoration");
        using (Fixture f = new Fixture())
        {
            string cnLauncher = Path.Combine(f.CnLauncher, "launcher.exe");
            string glLauncher = Path.Combine(f.GlobalLauncher, "launcher.exe");
            string cnGameMarker = Path.Combine(f.Options.SnapshotDir(Region.China), "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe");
            string glGameMarker = Path.Combine(f.Options.SnapshotDir(Region.Global), "Client", "Content", "Paks", "pakchunk0-WindowsNoEditor.pak");

            ManagerStatus s = f.Manager.Migrate(Region.Global);
            Assert(s.IsReady && s.ActiveKey == "global", "migrate with Global active");
            Assert(Directory.Exists(f.Options.SnapshotDir(Region.China)) && Directory.Exists(f.Options.SnapshotDir(Region.Global)), "both snapshots moved into library");
            Assert(!Directory.EnumerateFileSystemEntries(f.Options.LegacyGameDir(Region.China)).Any() || Native.SamePath(Native.ResolveFinalPath(f.Options.LegacyGameDir(Region.China)), f.Options.SnapshotDir(Region.Global)), "CN launcher alias resolves to active snapshot");
            Assert(Native.SamePath(Native.ResolveFinalPath(f.Options.LegacyGameDir(Region.Global)), f.Options.SnapshotDir(Region.Global)), "Global launcher alias resolves to active snapshot");
            Assert(Native.IsReparsePoint(f.Options.LegacyGameDir(Region.China)) && Native.IsReparsePoint(f.Options.LegacyGameDir(Region.Global)), "launcher children are junctions, not entity directories");
            Assert(Read(cnLauncher) == "official-launcher-cn" && Read(glLauncher) == "official-launcher-global", "launcher files untouched");
            Assert(Read(cnGameMarker).StartsWith("client-"), "CN marker accessible through junction");
            Assert(Read(glGameMarker)[0] == 'g', "Global marker accessible through junction");
            Assert(Read(Path.Combine(f.Options.LegacyGameDir(Region.China), "launcherDownloadConfig.json")).Contains("10003") == false, "inactive CN launcher path follows active Global, never mixed");

            s = f.Manager.SwitchTo(Region.China);
            Assert(s.IsReady && s.ActiveKey == "cn", "switch to CN");
            Assert(Native.SamePath(Native.ResolveFinalPath(f.Options.LegacyGameDir(Region.China)), f.Options.SnapshotDir(Region.China)), "CN launcher sees CN after switch");
            Assert(Native.SamePath(Native.ResolveFinalPath(f.Options.LegacyGameDir(Region.Global)), f.Options.SnapshotDir(Region.China)), "Global launcher path also follows the one active directory");
            Assert(Read(Path.Combine(f.Options.LegacyGameDir(Region.Global), "launcherDownloadConfig.json")).Contains("10003"), "only CN data visible while CN active");
            Assert(Directory.Exists(f.Options.SnapshotDir(Region.Global)) && Read(glGameMarker)[0] == 'g', "inactive Global snapshot left intact");

            // Simulate official launcher updating its own launcher and the active game snapshot.
            Write(cnLauncher, "official-launcher-cn-updated");
            Write(Path.Combine(f.Options.SnapshotDir(Region.Global), "launcher.exe"), "updated-through-global-launcher");
            Write(Path.Combine(f.Options.SnapshotDir(Region.China), "Client", "Content", "Paks", "cn-new-update.pak"), "updated-cn-payload");
            s = f.Manager.SwitchTo(Region.Global);
            Assert(s.ActiveKey == "global" && s.For(Region.China).ResourceTier == "SD", "switch back to Global after simulated updates");
            Assert(Read(cnLauncher) == "official-launcher-cn-updated", "CN self-update remains in CN launcher directory");
            Assert(Read(Path.Combine(f.CnLauncher, "3.2.0.2", "launcher_main.exe")) == "official-main-cn", "Global update did not overwrite CN launcher main");
            Assert(Read(Path.Combine(f.Options.SnapshotDir(Region.China), "Client", "Content", "Paks", "cn-new-update.pak")) == "updated-cn-payload", "CN game update remains after switching away");
            Assert(Read(Path.Combine(f.Options.SnapshotDir(Region.Global), "launcher.exe")) == "updated-through-global-launcher", "Global game update remains after CN activity");
            Assert(!File.Exists(Path.Combine(f.Options.LegacyGameDir(Region.Global), "Client", "Content", "Paks", "cn-new-update.pak")), "CN update is not visible in Global active tree");
            Assert(File.Exists(f.Options.StateFile) && Read(f.Options.StateFile).Contains("\"active\": \"global\""), "state file records active region");
            Assert(File.Exists(f.Options.LogFile) && Read(f.Options.LogFile).Contains("SWITCH cn -> global"), "switch history logged");

            // Delete the active junction only; Repair must recreate it without touching data.
            Directory.Delete(f.Options.ActiveLink, false);
            ManagerStatus broken = f.Manager.Inspect(false);
            Assert(broken.Regions.All(x => x.SnapshotExists) && !broken.IsReady, "disk snapshots remain after active link loss");
            s = f.Manager.Repair();
            bool repaired = s.IsReady && s.ActiveKey == "global" && File.Exists(Path.Combine(f.Options.LegacyGameDir(Region.China), "launcher.exe"));
            Assert(repaired, "Repair restores active link and launcher routing");

            s = f.Manager.RestoreLegacy();
            Assert(!s.IsReady && s.CanMigrate && s.For(Region.China).LegacyIsRealDirectory && s.For(Region.Global).LegacyIsRealDirectory, "restore returns to original real directories");
            Assert(!Native.IsReparsePoint(f.Options.LegacyGameDir(Region.China)) && !Native.IsReparsePoint(f.Options.LegacyGameDir(Region.Global)), "restored directories are not junctions");
            Assert(Read(Path.Combine(f.Options.LegacyGameDir(Region.China), "Client", "Content", "Paks", "cn-new-update.pak")) == "updated-cn-payload", "CN data retained after restore");
            Assert(Read(cnLauncher) == "official-launcher-cn-updated" && Read(glLauncher) == "official-launcher-global", "launcher files still intact after restore");
            Assert(!File.Exists(f.Options.StateFile), "state file removed after restore");
        }
    }

    private static void TestRunningProcessGuard()
    {
        Console.WriteLine("Running-process safety guard");
        using (Fixture f = new Fixture())
        {
            f.Running.Add("Wuthering Waves");
            ManagerStatus s = f.Manager.Inspect(false);
            Assert(s.GameRunning, "running game detected");
            ExpectBlocked(delegate { f.Manager.Migrate(Region.China); }, "migration blocked while game is running");
            Assert(Directory.Exists(f.Options.LegacyGameDir(Region.China)) && !Native.IsReparsePoint(f.Options.LegacyGameDir(Region.China)), "blocked migration did not move CN");
            Assert(Directory.Exists(f.Options.LegacyGameDir(Region.Global)) && !Native.IsReparsePoint(f.Options.LegacyGameDir(Region.Global)), "blocked migration did not move Global");
            f.Running.Clear();
            f.Manager.Migrate(Region.China);
            f.Running.Add("launcher_main");
            ExpectBlocked(delegate { f.Manager.SwitchTo(Region.Global); }, "switch blocked while official launcher is running");
            Assert(f.Manager.Inspect(false).ActiveKey == "cn", "blocked switch leaves active region unchanged");
            f.Running.Clear();
            f.Running.Add("Client-Win64-Shipping");
            ExpectBlocked(delegate { f.Manager.SwitchTo(Region.Global); }, "switch blocked while game client is running");
            Assert(f.Manager.Inspect(false).ActiveKey == "cn", "active region still unchanged");
            f.Running.Clear();
            f.Running.Add("launcher_updater");
            ExpectBlocked(delegate { f.Manager.SwitchTo(Region.Global); }, "switch blocked while updater is running");
            f.Running.Clear();
            Assert(f.Manager.SwitchTo(Region.Global).ActiveKey == "global", "switch succeeds after processes exit");
            ExpectBlocked(delegate { f.Manager.LaunchOfficial(Region.China); }, "refuses to launch a region that is not active");
        }
    }

    private static void ExpectBlocked(Action action, string name)
    {
        bool blocked = false;
        try { action(); } catch (SwitchException) { blocked = true; }
        Assert(blocked, name);
    }

    private static void TestRefusesForeignDirectory()
    {
        Console.WriteLine("Foreign-directory protection");
        using (Fixture f = new Fixture())
        {
            f.Manager.Migrate(Region.Global);
            // Replace a launcher alias with a real directory containing a sentinel.
            Directory.Delete(f.Options.LegacyGameDir(Region.China), false);
            string sentinel = Path.Combine(f.Options.LegacyGameDir(Region.China), "do-not-delete.txt");
            Write(sentinel, "user data");
            ExpectBlocked(delegate { f.Manager.SwitchTo(Region.China); }, "refuses to replace a real foreign directory");
            Assert(File.Exists(sentinel) && Read(sentinel) == "user data", "foreign directory content is preserved");
            // Restore the original junction for fixture cleanup.
            Directory.Delete(f.Options.LegacyGameDir(Region.China), true);
        }
    }

    private static void TestAlternateSourceAndLauncherResidue()
    {
        Console.WriteLine("Alternate UHD source and harmless launcher residue");
        using (Fixture f = new Fixture())
        {
            string alternate = Path.Combine(f.Root, "Wuthering Waves", "Wuthering Waves Game");
            Directory.CreateDirectory(Path.GetDirectoryName(alternate));
            Directory.Move(Path.Combine(f.CnLauncher, "Wuthering Waves Game"), alternate);
            f.Options.ChinaLegacySourceOverride = alternate;
            string residueDir = Path.Combine(f.Options.LegacyGameDir(Region.China), "launcherDownload", "uhd", "3.8.0");
            Write(Path.Combine(residueDir, "gameResources.json"), "official-residue");
            Write(Path.Combine(alternate, "Client", "Content", "UHD", "pakchunk70-UHD-WindowsNoEditor.pak"), "cn-uhd-payload");

            ManagerStatus before = f.Manager.Inspect(true);
            Assert(before.CanMigrate && before.For(Region.China).GameVersion == "3.8.0" && before.For(Region.China).GameFiles == 5,
                "alternate CN UHD source is discovered and measured");
            Assert(before.For(Region.China).LegacyPath == alternate, "alternate source is kept separate from launcher alias path");
            ManagerStatus ready = f.Manager.Migrate(Region.Global);
            Assert(ready.IsReady && ready.ActiveKey == "global", "migration succeeds with alternate source and stub present");
            Assert(Native.SamePath(Native.ResolveFinalPath(f.Options.LegacyGameDir(Region.China)), f.Options.SnapshotDir(Region.Global)), "official CN sibling now routes to active snapshot");
            Assert(!Directory.Exists(alternate) && Directory.Exists(f.Options.SnapshotDir(Region.China)), "alternate source moved into managed library");
            string backup = Directory.GetDirectories(Path.Combine(f.Options.AppRoot, "backup"), "launcher-residue-cn-*").Single();
            Assert(Read(Path.Combine(backup, "launcherDownload", "uhd", "3.8.0", "gameResources.json")) == "official-residue",
                "generated launcher residue was preserved in backup, not deleted");
            ManagerStatus cn = f.Manager.SwitchTo(Region.China);
            Assert(cn.ActiveKey == "cn" && Read(Path.Combine(f.Options.LegacyGameDir(Region.Global), "Client", "Content", "UHD", "pakchunk70-UHD-WindowsNoEditor.pak")) == "cn-uhd-payload",
                "CN UHD snapshot becomes visible through both launcher entries");
            ManagerStatus restored = f.Manager.RestoreLegacy();
            Assert(restored.CanMigrate && restored.For(Region.China).LegacyPath == alternate && Directory.Exists(alternate),
                "restore returns the CN UHD data to its original real directory");
            Assert(!Native.IsReparsePoint(f.Options.LegacyGameDir(Region.China)) && Read(Path.Combine(residueDir, "gameResources.json")) == "official-residue",
                "restore also puts the original launcher residue back unchanged");
        }
    }

    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            TestInitialInspect();
            TestMigrateSwitchRestore();
            TestRunningProcessGuard();
            TestRefusesForeignDirectory();
            TestAlternateSourceAndLauncherResidue();
        }
        catch (Exception ex)
        {
            Console.WriteLine("UNHANDLED " + ex.GetType().FullName);
            Console.WriteLine(ex.Message);
            Console.WriteLine(ex.StackTrace);
            _failed++;
        }
        Console.WriteLine();
        Console.WriteLine("RESULT passed=" + _passed + " failed=" + _failed);
        int gachaFailures = GachaTests.Run();
        int accountFailures = AccountTests.Run();
        int settingsFailures = SettingsTests.Run();
        int resourceFailures = ResourcePackTests.Run();
        int applyFailures = IncrementalApplyTests.Run();
        int cleanupFailures = TierCleanupTests.Run();
        int webdavFailures = WebDavTests.Run();
        int backgroundFailures = BackgroundTests.Run();
        int redeemFailures = RedeemCodesTests.Run();
        return _failed == 0 && gachaFailures == 0 && accountFailures == 0 && settingsFailures == 0 && resourceFailures == 0 && applyFailures == 0 && cleanupFailures == 0 && webdavFailures == 0 && backgroundFailures == 0 && redeemFailures == 0 ? 0 : 1;
    }
}
