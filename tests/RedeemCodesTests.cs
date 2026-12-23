using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using WuWaSwitch;

internal static class RedeemCodesTests
{
    private static int _passed;
    private static int _failed;

    private static void Assert(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  PASS  " + name); }
        else { _failed++; Console.WriteLine("  FAIL  " + name); }
    }

    private static string SamplePage(long cnFutureMs, long globalSoonMs, long globalOldMs)
    {
        string status = "[" +
            "{\"expires\":" + cnFutureMs + ",\"servers\":[\"cn\"],\"date\":\"2026-12-22\",\"version\":null}," +
            "{\"expires\":" + globalSoonMs + ",\"servers\":[\"global\"],\"date\":\"2026-12-23\",\"version\":\"4.0\"}," +
            "{\"expires\":null,\"servers\":[\"cn\"],\"date\":\"2024-01-01\",\"version\":null}," +
            "{\"expires\":" + globalOldMs + ",\"servers\":[\"global\"],\"date\":\"2026-12-11\",\"version\":\"4.0\"}" +
            "]";
        return "<html><body><p data-codes-status=\"" + status.Replace("\"", "&quot;") + "\">x</p>" +
            "<code class=\"cd-code\">ABBYANDAPPLE</code>" +
            "<code class=\"cd-code\">NEAREXPIRY</code>" +
            "<code class=\"cd-code\">MINGCHAO666</code>" +
            "<code class=\"cd-code\">OLDCODE2026</code>" +
            "</body></html>";
    }

    private sealed class FakeTransport : IRedeemCodeTransport
    {
        private readonly string _html;
        private readonly bool _fail;
        public FakeTransport(string html, bool fail) { _html = html; _fail = fail; }
        public string Get(string url, int timeoutMilliseconds)
        {
            if (_fail) throw new WebException("offline");
            return _html;
        }
    }

    public static int Run()
    {
        Console.WriteLine();
        Console.WriteLine("Redeem codes (source parse, cache, visibility rule)");
        DateTime now = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);
        long cnFuture = (long)(now.AddDays(40) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        long globalSoon = (long)(now.AddDays(1) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        long globalOld = (long)(now.AddDays(-4) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        string html = SamplePage(cnFuture, globalSoon, globalOld);

        RedeemCodeSnapshot snap = RedeemCodeCatalog.ParsePage(html, now);
        Assert(String.IsNullOrEmpty(snap.Error) && snap.Codes.Count == 4,
            "parses four codes with 1:1 aligned data-codes-status metadata");
        Assert(snap.Codes[0].Code == "ABBYANDAPPLE" && snap.Codes[0].Servers == "cn" && snap.Codes[0].ExpiresUtc.HasValue,
            "CN code carries server and exact UTC expiry");
        Assert(!snap.Codes[2].ExpiresUtc.HasValue,
            "code without expires field is treated as permanent / no deadline");

        Assert(RedeemCodeCatalog.IsVisible(snap.Codes[0], now), "code expiring in 40 days is visible");
        Assert(RedeemCodeCatalog.IsVisible(snap.Codes[1], now), "code expiring in 1 day is visible");
        Assert(!RedeemCodeCatalog.IsVisible(snap.Codes[2], now), "permanent / no-deadline code is hidden");
        Assert(!RedeemCodeCatalog.IsVisible(snap.Codes[3], now), "code expired 4 days ago is hidden");

        long justExpired = (long)(now.AddDays(-2) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        long exactlyThree = (long)(now.AddDays(-3) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        RedeemCodeEntry e2 = new RedeemCodeEntry { Code = "RECENT", Servers = "all", ExpiresUtcMs = justExpired };
        RedeemCodeEntry e3 = new RedeemCodeEntry { Code = "THREEDAYS", Servers = "all", ExpiresUtcMs = exactlyThree };
        Assert(RedeemCodeCatalog.IsVisible(e2, now), "code expired 2 days ago stays visible");
        Assert(!RedeemCodeCatalog.IsVisible(e3, now), "code expired exactly 3 days ago is hidden");

        Assert(e2.AppliesTo(Region.China) && e2.AppliesTo(Region.Global), "all-server code applies to both CN and Global");
        Assert(snap.Codes[0].AppliesTo(Region.China) && !snap.Codes[0].AppliesTo(Region.Global),
            "CN-only code never leaks to Global card");

        RedeemCodeEntry cnPick = RedeemCodeCatalog.LatestVisible(snap, Region.China, now);
        RedeemCodeEntry glPick = RedeemCodeCatalog.LatestVisible(snap, Region.Global, now);
        Assert(cnPick != null && cnPick.Code == "ABBYANDAPPLE", "CN card shows its latest visible code");
        Assert(glPick != null && glPick.Code == "NEAREXPIRY", "Global card shows its latest visible code");

        Assert(RedeemCodeCatalog.FormatExpiry(cnPick, now.ToLocalTime()).Contains("剩40天"),
            "active code shows remaining days in local time");
        Assert(RedeemCodeCatalog.FormatExpiry(e2, now.ToLocalTime()).Contains("已过期2天"),
            "recently expired code shows expired age");

        string cache = Path.Combine(Path.GetTempPath(), "WuWaSwitchCodesTests-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            RedeemCodeCatalog.Save(cache, snap);
            RedeemCodeSnapshot loaded = RedeemCodeCatalog.Load(cache);
            Assert(loaded.Codes.Count == 4 && loaded.Codes[0].Code == "ABBYANDAPPLE" &&
                loaded.Codes[0].ExpiresUtcMs == cnFuture && !loaded.Codes[2].ExpiresUtcMs.HasValue,
                "cache round-trip preserves codes, servers and nullable expiry");
            Assert(RedeemCodeCatalog.LatestVisible(loaded, Region.China, now).Code == "ABBYANDAPPLE",
                "loaded cache still applies the visibility rule");
        }
        finally { try { if (File.Exists(cache)) File.Delete(cache); } catch { } }

        RedeemCodeSnapshot fetched = RedeemCodeCatalog.Fetch(RedeemCodeCatalog.SourceUrl, new FakeTransport(html, false));
        Assert(fetched.Codes.Count == 4 && String.IsNullOrEmpty(fetched.Error), "transport fetch parses page");
        RedeemCodeSnapshot offline = RedeemCodeCatalog.Fetch(RedeemCodeCatalog.SourceUrl, new FakeTransport("", true));
        Assert(!String.IsNullOrEmpty(offline.Error) && offline.Codes.Count == 0, "network failure reports error without losing cache caller state");

        Console.WriteLine("  RedeemCodes: " + _passed + " passed, " + _failed + " failed");
        return _failed;
    }
}
