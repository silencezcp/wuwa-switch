using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using WuWaSwitch;

internal static class SettingsTests
{
    private static int _passed;
    private static int _failed;
    private static void Assert(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  PASS  " + name); }
        else { _failed++; Console.WriteLine("  FAIL  " + name); }
    }

    private static string Fixture(string root, string name, params string[] paks)
    {
        string dir = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(dir, "Client", "Binaries", "Win64"));
        File.WriteAllBytes(Path.Combine(dir, "Wuthering Waves.exe"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(dir, "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe"), new byte[] { 1 });
        foreach (string pak in paks)
        {
            string tier = pak.Substring(0, pak.IndexOf(':'));
            string pid = pak.Substring(pak.IndexOf(':') + 1);
            string d = Path.Combine(dir, "Client", "Content", tier);
            Directory.CreateDirectory(d);
            File.WriteAllBytes(Path.Combine(d, pid + ".pak"), new byte[] { 42, 0, 1 });
        }
        return dir;
    }

    public static int Run()
    {
        Console.WriteLine("Settings and resource tier scanner tests");
        string root = Path.Combine(Path.GetTempPath(), "WuWaSettingsTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string uhd = Fixture(root, "uhd", "UHD:pakchunk0");
            File.WriteAllText(Path.Combine(uhd, "launcherDownloadConfig.json"), "{\"appId\":\"50004\",\"bundles\":{\"UHD\":{\"version\":\"9.9.9\"}}}", Encoding.UTF8);
            ResourceScanInfo scan = ResourceTierScanner.Scan(uhd);
            Assert(scan.LooksLikeGame && scan.PreferredTier == "UHD" && scan.InstalledTiers.Count == 1, "UHD package auto-detected and chosen");
            Assert(scan.Version == "9.9.9" && scan.AppId == "50004", "app id and version read with detected tier");

            string hd = Fixture(root, "hd", "HD:pakchunk1");
            scan = ResourceTierScanner.Scan(hd);
            Assert(scan.LooksLikeGame && scan.PreferredTier == "HD" && scan.TierSummary == "HD", "HD package detected without config file");

            string sd = Fixture(root, "sd", "SD:pakchunk2");
            scan = ResourceTierScanner.Scan(sd);
            Assert(sd.Length > 0 && scan.LooksLikeGame && scan.PreferredTier == "SD" && scan.TierSummary == "SD", "SD package detected without config file");

            string multi = Fixture(root, "multi", "UHD:pakchunk0", "HD:pakchunk1", "SD:pakchunk2");
            scan = ResourceTierScanner.Scan(multi);
            Assert(scan.InstalledTiers.Count == 3 && scan.PreferredTier == "UHD", "UHD, HD and SD all scanned; UHD preferred when no config is present");

            string invalid = Path.Combine(root, "invalid");
            Directory.CreateDirectory(invalid);
            scan = ResourceTierScanner.Scan(invalid);
            Assert(!scan.LooksLikeGame && !String.IsNullOrEmpty(scan.Error), "invalid client folder rejected with explanation");
            scan = ResourceTierScanner.Scan(Path.Combine(root, "missing"));
            Assert(!scan.Exists && !String.IsNullOrEmpty(scan.Error), "missing client folder rejected cleanly");

            RegionSnapshotInfo onlyUhd = new RegionSnapshotInfo();
            onlyUhd.ResourceTier = "UHD"; onlyUhd.InstalledTiers.Add("UHD");
            Assert(ResourceTierScanner.ChooseLaunchTier(onlyUhd, null) == "uhd", "automatic launch tier uses detected UHD");
            Assert(ResourceTierScanner.ChooseLaunchTier(onlyUhd, "UHD") == "uhd", "explicit UHD choice maps to -krqlv=uhd");
            bool blockedHd = false;
            try { ResourceTierScanner.ChooseLaunchTier(onlyUhd, "HD"); }
            catch (SwitchException ex) { blockedHd = ex.Message.Contains("未安装 HD"); }
            Assert(blockedHd, "choosing an uninstalled HD tier is rejected instead of launching with an invalid parameter");
            bool blockedInvalid = false;
            try { ResourceTierScanner.ChooseLaunchTier(onlyUhd, "8K"); }
            catch (SwitchException) { blockedInvalid = true; }
            Assert(blockedInvalid, "unknown launch tier rejected");

            RegionSnapshotInfo allTiers = new RegionSnapshotInfo();
            allTiers.ResourceTier = "UHD"; allTiers.InstalledTiers.Add("UHD"); allTiers.InstalledTiers.Add("HD"); allTiers.InstalledTiers.Add("SD");
            Assert(ResourceTierScanner.ChooseLaunchTier(allTiers, "HD") == "hd", "explicit HD choice maps to -krqlv=hd");
            Assert(ResourceTierScanner.ChooseLaunchTier(allTiers, "SD") == "sd", "explicit SD choice maps to -krqlv=sd");
            Assert(ResourceTierScanner.ChooseLaunchTier(allTiers, null) == "uhd", "with no explicit choice auto mode uses preferred UHD");
            allTiers.ResourceTier = "HD";
            Assert(ResourceTierScanner.ChooseLaunchTier(allTiers, null) == "hd", "auto mode follows scanner preferred HD when multiple tiers exist");

            ManagerOptions options = ManagerOptions.CreateUnconfiguredDefaults();
            options.AppRoot = Path.Combine(root, "app");
            AppSettings written = new AppSettings();
            written.ChinaClientDir = uhd; written.GlobalClientDir = sd;
            written.ChinaLauncherDir = root; written.GlobalLauncherDir = root;
            written.ChinaLaunchTier = "HD"; written.GlobalLaunchTier = "SD";
            AppSettingsStore.WriteFile(options, written);
            AppSettings read = AppSettingsStore.TryLoad(options);
            Assert(read != null && read.ChinaClientDir == uhd && read.GlobalClientDir == sd && read.ChinaLauncherDir == root, "manual paths persist and reload from settings.json");
            Assert(read != null && read.ChinaLaunchTier == "hd" && read.GlobalLaunchTier == "sd", "per-region launch tier choices persist independently");
            Assert(AppSettings.FromOptions(options).ChinaLaunchTier == "", "display defaults do not overwrite stored launch choices");
            string content = File.ReadAllText(AppSettingsStore.SettingsFile(options), Encoding.UTF8);
            Assert(content.Contains("wuwa-switch-settings") && !content.Contains("oauth"), "settings file contains only path schema, no account credential");
            File.WriteAllText(AppSettingsStore.SettingsFile(options), "{ broken", Encoding.UTF8);
            Assert(AppSettingsStore.TryLoad(options) == null, "corrupt settings are ignored safely instead of crashing defaults");

            AppSettings overrides = new AppSettings();
            overrides.ChinaClientDir = uhd; overrides.GlobalClientDir = sd;
            overrides.ChinaLauncherDir = root; overrides.GlobalLauncherDir = root;
            ManagerOptions mapped = overrides.ToOptions();
            Assert(mapped.SnapshotDir(Region.China) == uhd && mapped.SnapshotDir(Region.Global) == sd, "per-region client folder overrides map to manager snapshot paths");
            Assert(mapped.LauncherChinaDir == root && mapped.LauncherGlobalDir == root, "per-region launcher folder overrides map to manager");

            // Regression: each official launcher has a sibling "Wuthering Waves Game" junction.
            // Both can temporarily point at the active snapshot, yet choosing the two original
            // launcher paths must resolve to each region's own managed game data.
            string aliasApp = Path.Combine(root, "alias-app");
            string aliasCnGame = Path.Combine(aliasApp, "library", "cn", "game");
            string aliasGlGame = Path.Combine(aliasApp, "library", "global", "game");
            string aliasCnLauncher = Path.Combine(root, "alias-cn-launcher");
            string aliasGlLauncher = Path.Combine(root, "alias-global-launcher");
            Directory.CreateDirectory(aliasCnGame); Directory.CreateDirectory(aliasGlGame);
            Directory.CreateDirectory(aliasCnLauncher); Directory.CreateDirectory(aliasGlLauncher);
            string cnLink = Path.Combine(aliasCnLauncher, "Wuthering Waves Game");
            string glLink = Path.Combine(aliasGlLauncher, "Wuthering Waves Game");
            int mk1 = RunMklink(cnLink, aliasGlGame);
            int mk2 = RunMklink(glLink, aliasGlGame);
            Assert(mk1 == 0 && mk2 == 0, "fixture creates two launcher aliases pointing at the active snapshot");
            if (mk1 == 0 && mk2 == 0)
            {
                ManagerOptions aliasOptions = ManagerOptions.CreateUnconfiguredDefaults();
                aliasOptions.AppRoot = aliasApp;
                aliasOptions.LauncherChinaDir = aliasCnLauncher;
                aliasOptions.LauncherGlobalDir = aliasGlLauncher;
                string resolvedCn = SettingsPathResolver.CanonicalClient(Region.China, cnLink, aliasCnLauncher, aliasOptions);
                string resolvedGl = SettingsPathResolver.CanonicalClient(Region.Global, glLink, aliasGlLauncher, aliasOptions);
                Assert(String.Equals(resolvedCn, aliasCnGame, StringComparison.OrdinalIgnoreCase), "CN launcher alias maps to the real CN snapshot even while pointing at Global");
                Assert(String.Equals(resolvedGl, aliasGlGame, StringComparison.OrdinalIgnoreCase), "Global launcher alias maps to the real Global snapshot");
                Assert(!String.Equals(resolvedCn, resolvedGl, StringComparison.OrdinalIgnoreCase), "two original launcher paths no longer collide after region-aware normalization");
            }

            // Regression: after RestoreLegacy (or a direct install), the launcher siblings
            // are real game folders. Saving those paths must not try to replace them with
            // junctions; only the manager's active junction may be switched/repaired.
            string directRoot = Path.Combine(root, "direct-layout");
            string directCnLauncher = Path.Combine(directRoot, "cn-launcher");
            string directGlLauncher = Path.Combine(directRoot, "global-launcher");
            Directory.CreateDirectory(directCnLauncher); Directory.CreateDirectory(directGlLauncher);
            File.WriteAllText(Path.Combine(directCnLauncher, "launcher.exe"), "cn");
            File.WriteAllText(Path.Combine(directGlLauncher, "launcher.exe"), "global");
            string directCnGame = Fixture(directCnLauncher, "Wuthering Waves Game", "UHD:pakchunk0");
            string directGlGame = Fixture(directGlLauncher, "Wuthering Waves Game", "UHD:pakchunk70");
            ManagerOptions directOptions = ManagerOptions.CreateUnconfiguredDefaults();
            directOptions.AppRoot = Path.Combine(directRoot, "app");
            directOptions.LauncherChinaDir = directCnLauncher;
            directOptions.LauncherGlobalDir = directGlLauncher;
            directOptions.ChinaSnapshotDirOverride = directCnGame;
            directOptions.GlobalSnapshotDirOverride = directGlGame;
            Manager directManager = new Manager(directOptions, delegate { return new string[0]; });
            string directActive = directOptions.ActiveLink;
            Directory.CreateDirectory(Path.GetDirectoryName(directActive));
            int directMk = RunMklink(directActive, directCnGame);
            Assert(directMk == 0, "fixture creates an active junction to a real launcher game folder");
            if (directMk == 0)
            {
                try
                {
                    ManagerStatus directReady = directManager.Inspect(false);
                    Assert(directReady.IsReady && directReady.ActiveKey == "cn", "real launcher game folders are valid configured clients");
                    Assert(!directReady.For(Region.China).LauncherLinkIsJunction && directReady.For(Region.China).LauncherLinkIsOwnSnapshot,
                        "real launcher game folder is recognized as the configured client, not a foreign directory");

                    ManagerStatus switched = directManager.SwitchTo(Region.Global);
                    Assert(switched.IsReady && switched.ActiveKey == "global", "switching works with real launcher game folders");
                    Assert(!Native.IsReparsePoint(directCnGame) && !Native.IsReparsePoint(directGlGame) &&
                        File.Exists(Path.Combine(directCnGame, "Wuthering Waves.exe")), "switching leaves both real game folders intact");
                    Assert(Native.SamePath(Native.ResolveFinalPath(directActive), directGlGame), "active junction follows the selected real client");

                    Directory.Delete(directActive, false);
                    ManagerStatus repaired = directManager.RepairTo(Region.China);
                    Assert(repaired.IsReady && repaired.ActiveKey == "cn", "repair succeeds instead of refusing to overwrite a real launcher game folder");
                    Assert(!Native.IsReparsePoint(directCnGame) && Directory.Exists(directGlGame), "repair does not convert or delete real game folders");
                }
                finally
                {
                    if (Directory.Exists(directActive) && Native.IsReparsePoint(directActive)) Directory.Delete(directActive, false);
                }
            }
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("UNHANDLED SETTINGS TEST: " + ex);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
        Console.WriteLine("SETTINGS RESULT passed=" + _passed + " failed=" + _failed);
        return _failed;
    }

    private static int RunMklink(string link, string target)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"");
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit();
                return p.ExitCode;
            }
        }
        catch { return -1; }
    }
}
