using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using WuWaSwitch;

internal static class BackgroundTests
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

    private static byte[] Jpeg(Color color)
    {
        using (Bitmap bitmap = new Bitmap(32, 24, PixelFormat.Format32bppRgb))
        {
            using (Graphics g = Graphics.FromImage(bitmap)) g.Clear(color);
            using (MemoryStream stream = new MemoryStream())
            {
                bitmap.Save(stream, ImageFormat.Jpeg);
                return stream.ToArray();
            }
        }
    }

    public static int Run()
    {
        Console.WriteLine();
        Console.WriteLine("Background animation auto-update");
        string root = Path.Combine(Path.GetTempPath(), "WuWaSwitchBgTests-" + Guid.NewGuid().ToString("N"));
        try
        {
            string indexUrl = "https://prod-cn-alicdn-gamestarter.kurogame.com/launcher/game/10003_x/G152/official/index.json?t=1";
            string configUrl = BackgroundMedia.BuildConfigUrl(indexUrl, "55e70d83ec9d454ebb8d06e0cc2fc29c");
            Assert(configUrl == "https://prod-cn-alicdn-gamestarter.kurogame.com/launcher/game/10003_x/G152/official/background/55e70d83ec9d454ebb8d06e0cc2fc29c/zh-Hans.json",
                "background feed URL is derived from index.json location, functionCode.background and locale");
            Assert(BackgroundMedia.BuildConfigUrl(indexUrl, "05191d37fc48463db6324b78996f7459", "zh-Hant").EndsWith("/background/05191d37fc48463db6324b78996f7459/zh-Hant.json"),
                "background feed URL supports locale fallback and ignores query strings");
            Assert(BackgroundMedia.BuildConfigUrl("", "abc") == "" && BackgroundMedia.BuildConfigUrl("https://x/index.json", "") == "",
                "missing index URL or function code yields no background feed URL");

            string feedJson = "{\"functionSwitch\":1,\"backgroundFile\":\"https://pcdn.aki-game.net/launcher/game/50009/G153/google/assets/background/20261218/21eb.mp4\",\"backgroundFileType\":2,\"firstFrameImage\":\"https://x/first.webp\"}";
            BackgroundFeedConfig feed = BackgroundFeedConfig.Parse(feedJson);
            Assert(feed.Enabled && feed.BackgroundFileType == 2 && feed.BackgroundFile.EndsWith("/21eb.mp4") && feed.FirstFrameImage.EndsWith("/first.webp"),
                "official background feed JSON exposes switch, video URL and first-frame image");
            Assert(BackgroundAutoUpdater.ExtractVideoUrl(feedJson) == feed.BackgroundFile,
                "enabled feed with an http video URL is accepted");
            Assert(BackgroundAutoUpdater.ExtractVideoUrl("{\"functionSwitch\":0,\"backgroundFile\":\"https://x/a.mp4\"}") == "" &&
                BackgroundAutoUpdater.ExtractVideoUrl("{\"functionSwitch\":1,\"backgroundFile\":\"file:///C:/a.mp4\"}") == "",
                "disabled feed or non-http video URL is ignored");

            string indexJson = "{\"cdnList\":[{\"url\":\"https://cdn.example/root/\",\"K1\":1,\"K2\":1,\"P\":10}]," +
                "\"resourcePacks\":{\"hd\":{\"version\":\"4.0.0\",\"indexFile\":\"hd.json\"}}," +
                "\"config\":{\"predownloadSwitch\":1,\"functionCode\":{\"background\":\"55e70d83ec9d454ebb8d06e0cc2fc29c\"}}}";
            OfficialIndex index = OfficialIndex.Parse(indexJson, "https://cdn.example/root/index.json");
            Assert(index.BackgroundFunctionCode == "55e70d83ec9d454ebb8d06e0cc2fc29c",
                "official index.json config.functionCode.background is parsed");

            byte[] pack = BackgroundPackCodec.Encode(new byte[][] { Jpeg(Color.Red), Jpeg(Color.Blue) }, 32, 24, 8);
            BackgroundAnimation anim = BackgroundAnimation.TryLoadBytes(pack);
            Assert(BackgroundPackCodec.IsValidPack(pack) && anim != null && anim.FrameCount == 2 &&
                anim.Width == 32 && anim.Height == 24 && anim.Fps == 8,
                "WWBG frame pack round-trips through the animation loader");
            bool drew = false;
            if (anim != null)
            {
                using (Bitmap canvas = new Bitmap(64, 48, PixelFormat.Format32bppRgb))
                using (Graphics g = Graphics.FromImage(canvas))
                {
                    anim.Draw(g, new RectangleF(0f, 0f, 64f, 48f), 0.0);
                    anim.Draw(g, new RectangleF(0f, 0f, 64f, 48f), 0.3);
                    drew = true;
                }
                anim.Dispose();
            }
            Assert(drew, "decoded background pack draws frames and cross-fades without external video tools");
            Assert(BackgroundAnimation.TryLoadBytes(Encoding.ASCII.GetBytes("not a background")) == null &&
                !BackgroundPackCodec.IsValidPack(Encoding.ASCII.GetBytes("WWBG")),
                "corrupt background packs are rejected safely");

            Directory.CreateDirectory(root);
            string packFile = Path.Combine(root, "current.bin");
            File.WriteAllBytes(packFile, pack);
            Assert(BackgroundPackCodec.IsValidPackFile(packFile), "cached background pack file passes structural validation");

            BackgroundUpdateState cached = new BackgroundUpdateState { Url = "https://x/old.mp4", SourceMd5 = "aaaa", Source = "cache" };
            BackgroundUpdateState embedded = new BackgroundUpdateState { Url = "https://x/a.mp4", SourceMd5 = "bbbb", Source = "embedded" };
            Assert(BackgroundAutoUpdater.Decide(cached, "https://x/old.mp4", null, true, "bbbb") == BackgroundUpdateDecision.Skip,
                "unchanged cached background URL skips download and conversion");
            Assert(BackgroundAutoUpdater.Decide(cached, "https://x/new-url.mp4", "aaaa", true, "bbbb") == BackgroundUpdateDecision.UpdateUrlOnly,
                "same video content behind a new URL only refreshes the recorded source URL");
            Assert(BackgroundAutoUpdater.Decide(cached, "https://x/new.mp4", "bbbb", true, "bbbb") == BackgroundUpdateDecision.UseEmbedded,
                "a video matching the built-in pack switches back to the embedded animation");
            Assert(BackgroundAutoUpdater.Decide(cached, "https://x/new.mp4", "cccc", true, "bbbb") == BackgroundUpdateDecision.Convert &&
                BackgroundAutoUpdater.Decide(embedded, "https://x/new.mp4", "cccc", false, "bbbb") == BackgroundUpdateDecision.Convert,
                "new official background content triggers download conversion");
            Assert(BackgroundAutoUpdater.Decide(cached, "https://x/old.mp4", null, false, "bbbb") == BackgroundUpdateDecision.Convert,
                "missing cache pack is rebuilt even when the URL matches");
            BackgroundUpdateState aliased = new BackgroundUpdateState { Url = "https://x/cn.mp4", SourceMd5 = "aaaa", Source = "embedded" };
            aliased.Urls.Add("https://x/global.mp4");
            BackgroundUpdateState aliasedLoaded = aliased;
            Assert(aliasedLoaded.KnowsUrl("https://x/GLOBAL.mp4") &&
                BackgroundAutoUpdater.Decide(aliasedLoaded, "https://x/global.mp4", null, false, "bbbb") == BackgroundUpdateDecision.Skip,
                "already verified CN/global feed URLs serving the same clip skip redundant downloads");

            string liveIndexUrl = Environment.GetEnvironmentVariable("WUWA_BG_TEST_INDEX_URL");
            if (!String.IsNullOrEmpty(liveIndexUrl))
            {
                OfficialIndex liveIndex = OfficialIndex.Parse(HttpResource.GetText(liveIndexUrl), liveIndexUrl);
                string liveVideo = BackgroundAutoUpdater.ResolveVideoUrl(liveIndex);
                ManagerOptions liveOptions = new ManagerOptions();
                liveOptions.AppRoot = Path.Combine(root, "live-app");
                BackgroundUpdateResult first = BackgroundAutoUpdater.Refresh(liveOptions, liveIndex, null);
                BackgroundUpdateResult second = BackgroundAutoUpdater.Refresh(liveOptions, liveIndex, null);
                BackgroundUpdateState liveState = BackgroundUpdateState.Load(BackgroundAutoUpdater.StatePath(liveOptions));
                Console.WriteLine("  LIVE BG feed=" + liveVideo + " first=" + first.Message + "/" + first.Source +
                    " second=" + second.Message);
                Assert(liveVideo.EndsWith(".mp4") && liveState != null &&
                    String.Equals(liveState.Url, liveVideo, StringComparison.OrdinalIgnoreCase) &&
                    second.Message == "背景已是最新",
                    "official index.json resolves the background feed and records it for change detection");
            }

            string video = Environment.GetEnvironmentVariable("WUWA_BG_TEST_VIDEO");
            if (!String.IsNullOrEmpty(video) && File.Exists(video))
            {
                DateTime started = DateTime.UtcNow;
                byte[] live = BackgroundVideoDecoder.BuildPack(video, 448, 266, 8, null);
                int frameCount = BitConverter.ToInt32(live, 8);
                BackgroundAnimation liveAnim = BackgroundAnimation.TryLoadBytes(live);
                bool liveDraw = false;
                if (liveAnim != null)
                {
                    using (Bitmap canvas = new Bitmap(448, 266, PixelFormat.Format32bppRgb))
                    using (Graphics g = Graphics.FromImage(canvas))
                    {
                        liveAnim.Draw(g, new RectangleF(0f, 0f, 448f, 266f), 0.0);
                        liveDraw = true;
                    }
                    liveAnim.Dispose();
                }
                double seconds = (DateTime.UtcNow - started).TotalSeconds;
                Console.WriteLine("  LIVE BG " + frameCount + " frames, " + BackgroundPackCodec.IsValidPack(live) +
                    ", " + live.Length + " bytes in " + seconds.ToString("0.0") + "s");
                Assert(BackgroundPackCodec.IsValidPack(live) && frameCount >= 80 && frameCount <= 130 &&
                    liveAnim != null && liveDraw,
                    "Media Foundation decodes the official H.264 clip into a playable WWBG frame pack");
            }
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("UNHANDLED BACKGROUND TEST: " + ex);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
        Console.WriteLine("BACKGROUND RESULT passed=" + _passed + " failed=" + _failed);
        return _failed;
    }
}
