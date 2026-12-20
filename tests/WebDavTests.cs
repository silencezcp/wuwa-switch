using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WuWaSwitch;

internal sealed class FakeWebDavTransport : IWebDavTransport
{
    // url -> body (for GET results and PUT storage)
    public readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Collections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Calls = new List<string>();
    public string AuthUser = "";
    public string AuthPass = "";
    public int ForceStatus = 0; // when set, every request returns this status
    public readonly HashSet<string> RootPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // existing roots that reject MKCOL with 403 (jianguoyun /dav/)

    public WebDavResponse Send(string method, string url, string username, string password, byte[] body, string contentType, int timeoutMs)
    {
        Calls.Add(method + " " + url);
        AuthUser = username; AuthPass = password;
        WebDavResponse r = new WebDavResponse();
        if (ForceStatus != 0) { r.StatusCode = ForceStatus; return r; }
        if (method == "PROPFIND")
        {
            // The configured server root always exists (jianguoyun /dav/ answers 207).
            r.StatusCode = Collections.Contains(url) || RootPaths.Contains(url) ? 207 : 404;
            return r;
        }
        if (method == "MKCOL")
        {
            // Jianguoyun forbids MKCOL on reserved roots such as /dav/.
            if (RootPaths.Contains(url)) { r.StatusCode = 403; return r; }
            if (Collections.Contains(url)) { r.StatusCode = 405; return r; }
            Collections.Add(url);
            r.StatusCode = 201;
            return r;
        }
        if (method == "PUT")
        {
            Files[url] = body == null ? "" : new UTF8Encoding(false).GetString(body);
            r.StatusCode = 201;
            return r;
        }
        if (method == "GET")
        {
            string data;
            if (Files.TryGetValue(url, out data)) { r.StatusCode = 200; r.Body = data; }
            else r.StatusCode = 404;
            return r;
        }
        r.StatusCode = 405;
        return r;
    }
}

internal static class WebDavTests
{
    private static int _passed;
    private static int _failed;

    private static void Assert(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  PASS  " + name); }
        else { _failed++; Console.WriteLine("  FAIL  " + name); }
    }

    private static string NewDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "wuwa-webdav-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Cleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    private static WebDavSettings Settings()
    {
        WebDavSettings s = new WebDavSettings();
        s.Url = "https://dav.example.com/dav/";
        s.RemoteDir = "wuwa-gacha";
        s.Username = "user@example.com";
        s.Password = "app-password";
        return s;
    }

    private static string Native(string uid, long resourceId, int quality, string time, string pool)
    {
        // Native export format {uid, "1":[...]} that GachaImportParser understands.
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["uid"] = uid;
        root[pool] = new List<object>
        {
            new Dictionary<string, object>
            {
                { "cardPoolType", GachaPools.ApiName(Int32.Parse(pool)) },
                { "resourceId", resourceId },
                { "qualityLevel", quality },
                { "resourceType", "角色" },
                { "name", "测试角色" },
                { "count", 1 },
                { "time", time }
            }
        };
        return JsonCodec.Stringify(root);
    }

    private static void TestCredentialStorage()
    {
        Console.WriteLine("WebDAV credential encryption and settings round-trip");
        string dir = NewDir();
        try
        {
            WebDavSettings s = Settings();
            s.AutoSync = true;
            s.LastSyncAt = "2026-12-21T03:00:00+08:00";
            WebDavSettingsStore.Save(dir, s);

            string file = WebDavSettingsStore.SettingsFile(dir);
            string raw = File.ReadAllText(file, Encoding.UTF8);
            Assert(!raw.Contains("app-password"), "password is not stored in plain text");
            Assert(raw.Contains("dpapi:") || raw.Contains("obf:"), "password stored as encrypted/obfuscated token");

            WebDavSettings loaded = WebDavSettingsStore.Load(dir);
            Assert(loaded.Url == s.Url && loaded.RemoteDir == s.RemoteDir && loaded.Username == s.Username,
                "settings round-trip preserves url/dir/username");
            Assert(loaded.Password == "app-password", "password decrypts back to original");
            Assert(loaded.AutoSync && loaded.LastSyncAt == s.LastSyncAt, "autoSync and lastSyncAt round-trip");

            string enc = WebDavSettingsStore.Protect("secret-value");
            Assert(WebDavSettingsStore.Unprotect(enc) == "secret-value", "Protect/Unprotect are symmetric");
            Assert(WebDavSettingsStore.Unprotect("") == "", "empty password handling");
        }
        finally { Cleanup(dir); }
    }

    private static void TestConnectionAndDirectories()
    {
        Console.WriteLine("WebDAV test connection and directory creation");
        string dir = NewDir();
        try
        {
            GachaArchiveStore store = new GachaArchiveStore(dir);
            GachaService service = new GachaService(store, null, null);
            FakeWebDavTransport transport = new FakeWebDavTransport();
            WebDavGachaSync sync = new WebDavGachaSync(Settings(), transport, service, null, 0);

            WebDavSyncResult result = sync.TestConnection();
            Assert(result.Success, "test connection succeeds when server answers PROPFIND");
            Assert(transport.AuthUser == "user@example.com" && transport.AuthPass == "app-password",
                "basic auth credentials are sent on every request");
            Assert(transport.Calls.Any(c => c.StartsWith("MKCOL")), "missing directories are created via MKCOL");
            Assert(transport.Calls.Any(c => c.StartsWith("PROPFIND")), "PROPFIND used to verify base directory");

            FakeWebDavTransport denied = new FakeWebDavTransport { ForceStatus = 401 };
            WebDavGachaSync syncDenied = new WebDavGachaSync(Settings(), denied, service, null, 0);
            WebDavSyncResult bad = syncDenied.TestConnection();
            Assert(!bad.Success && bad.Message.Contains("401") && bad.Message.Contains("应用密码"),
                "HTTP 401 gives a helpful app-password error");
        }
        finally { Cleanup(dir); }
    }

    private static void TestJianguoyunRootNotCreated()
    {
        Console.WriteLine("WebDAV must not MKCOL the configured server root (jianguoyun /dav/)");
        string dir = NewDir();
        try
        {
            GachaArchiveStore store = new GachaArchiveStore(dir);
            GachaService service = new GachaService(store, null, null);

            // Jianguoyun: server URL https://dav.jianguoyun.com/dav/ is an existing
            // root that rejects MKCOL with 403; only RemoteDir beneath it is creatable.
            FakeWebDavTransport transport = new FakeWebDavTransport();
            transport.RootPaths.Add("https://dav.jianguoyun.com/dav");
            WebDavSettings settings = Settings();
            settings.Url = "https://dav.jianguoyun.com/dav/";
            WebDavGachaSync sync = new WebDavGachaSync(settings, transport, service, null, 0);

            WebDavSyncResult result = sync.TestConnection();
            Assert(result.Success, "test connection succeeds when server root already exists");
            Assert(!transport.Calls.Any(c => c == "MKCOL https://dav.jianguoyun.com/dav"),
                "server root /dav/ is never sent MKCOL");
            Assert(transport.Calls.Any(c => c == "MKCOL https://dav.jianguoyun.com/dav/wuwa-gacha"),
                "only RemoteDir child is created via MKCOL");

            // Nested remote dir: each level below the server URL is created, root never.
            FakeWebDavTransport nested = new FakeWebDavTransport();
            nested.RootPaths.Add("https://dav.jianguoyun.com/dav");
            WebDavSettings nestedSettings = Settings();
            nestedSettings.Url = "https://dav.jianguoyun.com/dav/";
            nestedSettings.RemoteDir = "backup/wuwa/gacha";
            WebDavGachaSync nestedSync = new WebDavGachaSync(nestedSettings, nested, service, null, 0);
            WebDavSyncResult nestedResult = nestedSync.TestConnection();
            Assert(nestedResult.Success, "nested RemoteDir connection succeeds");
            Assert(nested.Calls.Any(c => c == "MKCOL https://dav.jianguoyun.com/dav/backup") &&
                   nested.Calls.Any(c => c == "MKCOL https://dav.jianguoyun.com/dav/backup/wuwa") &&
                   nested.Calls.Any(c => c == "MKCOL https://dav.jianguoyun.com/dav/backup/wuwa/gacha"),
                "each nested level below server root is created in order");
            Assert(!nested.Calls.Any(c => c == "MKCOL https://dav.jianguoyun.com/dav"),
                "server root still not MKCOL'd with nested RemoteDir");
        }
        finally { Cleanup(dir); }
    }

    private static void TestSyncRoundTripAndIdempotence()
    {
        Console.WriteLine("WebDAV sync merge, idempotence, and restore");
        string dirA = NewDir();
        string dirB = NewDir();
        try
        {
            GachaArchiveStore storeA = new GachaArchiveStore(dirA);
            GachaService serviceA = new GachaService(storeA, null, null);
            serviceA.ImportJson(Native("123456789", 1202, 5, "2026-07-01 08:00:00", "1"));
            serviceA.ImportJson(Native("123456789", 21010013, 3, "2026-07-01 08:00:01", "2"));

            FakeWebDavTransport server = new FakeWebDavTransport();
            WebDavGachaSync syncA = new WebDavGachaSync(Settings(), server, serviceA, null, 0);
            WebDavSyncResult first = syncA.Sync();
            Assert(first.Success && first.AccountsPushed == 1 && first.AccountsPulled == 0,
                "first sync pushes local account to remote");
            Assert(server.Files.Keys.Any(k => k.Contains("/records/123456789.json")), "record file written per UID");
            Assert(server.Files.Keys.Any(k => k.EndsWith("/manifest.json")), "manifest.json written");
            string manifest = server.Files.First(kv => kv.Key.EndsWith("/manifest.json")).Value;
            Assert(manifest.Contains("\"uid\":\"123456789\"") && manifest.Contains("wuwa-switch-webdav-manifest"),
                "manifest lists account with schema");

            // Second device starts empty and pulls from the same remote.
            GachaArchiveStore storeB = new GachaArchiveStore(dirB);
            GachaService serviceB = new GachaService(storeB, null, null);
            WebDavGachaSync syncB = new WebDavGachaSync(Settings(), server, serviceB, null, 0);
            WebDavSyncResult pulled = syncB.Sync();
            Assert(pulled.Success && pulled.AccountsPulled == 1 && pulled.RecordsAdded == 2,
                "second device pulls remote records and adds all pulls");
            GachaAccount accountB = storeB.Load().Find("123456789");
            Assert(accountB != null && accountB.Records.Count == 2, "restored account has both records");

            // Unique merge: B adds a new pull, syncs; A syncs again and gains it.
            serviceB.ImportJson(Native("123456789", 1105, 5, "2026-08-01 10:00:00", "1"));
            WebDavSyncResult pushedB = syncB.Sync();
            Assert(pushedB.Success && pushedB.AccountsPushed == 1, "device B pushes its updated account");
            WebDavSyncResult secondA = syncA.Sync();
            Assert(secondA.Success && secondA.AccountsPulled == 1 && secondA.RecordsAdded == 1,
                "device A gains only the genuinely new pull (idempotent union)");
            GachaAccount accountA = storeA.Load().Find("123456789");
            Assert(accountA != null && accountA.Records.Count == 3, "device A archive now has three unique records");

            WebDavSyncResult thirdA = syncA.Sync();
            Assert(thirdA.Success && thirdA.RecordsAdded == 0, "repeated sync adds nothing (idempotent)");

            // Restore onto a fresh device preserves a union.
            string dirC = NewDir();
            try
            {
                GachaArchiveStore storeC = new GachaArchiveStore(dirC);
                GachaService serviceC = new GachaService(storeC, null, null);
                WebDavGachaSync syncC = new WebDavGachaSync(Settings(), server, serviceC, null, 0);
                WebDavSyncResult restored = syncC.Restore();
                Assert(restored.Success && restored.AccountsPulled == 1 && restored.RecordsAdded == 3,
                    "restore pulls all remote records to a fresh device");
            }
            finally { Cleanup(dirC); }
        }
        finally { Cleanup(dirA); Cleanup(dirB); }
    }

    private static void TestAutoSyncDecision()
    {
        Console.WriteLine("WebDAV auto-sync trigger decision");
        WebDavSettings s = Settings();
        s.AutoSync = true;
        Assert(s.ShouldAutoSync(3), "auto-sync fires when enabled, configured, with new records");
        Assert(!s.ShouldAutoSync(0), "auto-sync does not fire when no new records were pulled");
        Assert(!s.ShouldAutoSync(-1), "auto-sync does not fire for negative record count");

        WebDavSettings disabled = Settings();
        disabled.AutoSync = false;
        Assert(!disabled.ShouldAutoSync(3), "auto-sync does not fire when disabled");

        WebDavSettings incomplete = Settings();
        incomplete.AutoSync = true;
        incomplete.Password = "";
        Assert(!incomplete.ShouldAutoSync(3), "auto-sync does not fire without complete credentials");

        // Clone must carry AutoSync so the settings snapshot keeps the flag.
        WebDavSettings original = Settings();
        original.AutoSync = true;
        Assert(original.Clone().AutoSync, "settings clone preserves autoSync flag");
    }

    private static void TestErrorHandling()
    {
        Console.WriteLine("WebDAV error handling and guards");
        string dir = NewDir();
        try
        {
            GachaArchiveStore store = new GachaArchiveStore(dir);
            GachaService service = new GachaService(store, null, null);

            WebDavSettings bad = Settings();
            bad.Password = "";
            bool threw = false;
            try { new WebDavGachaSync(bad, new FakeWebDavTransport(), service, null, 0); }
            catch (GachaException) { threw = true; }
            Assert(threw, "missing credentials are rejected before any request");

            FakeWebDavTransport quota = new FakeWebDavTransport { ForceStatus = 507 };
            WebDavSyncResult r = new WebDavGachaSync(Settings(), quota, service, null, 0).Sync();
            Assert(!r.Success && r.Message.Contains("空间不足"), "HTTP 507 quota error is reported clearly");

            FakeWebDavTransport forbidden = new FakeWebDavTransport { ForceStatus = 403 };
            WebDavSyncResult f = new WebDavGachaSync(Settings(), forbidden, service, null, 0).Sync();
            Assert(!f.Success && f.Message.Contains("权限"), "HTTP 403 permission error is reported clearly");
        }
        finally { Cleanup(dir); }
    }

    public static int Run()
    {
        Console.WriteLine();
        Console.WriteLine("WEBDAV SYNC TESTS");
        try
        {
            TestCredentialStorage();
            TestConnectionAndDirectories();
            TestJianguoyunRootNotCreated();
            TestSyncRoundTripAndIdempotence();
            TestAutoSyncDecision();
            TestErrorHandling();
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("  FAIL  unhandled: " + ex);
        }
        Console.WriteLine("WEBDAV RESULT passed=" + _passed + " failed=" + _failed);
        return _failed;
    }
}
