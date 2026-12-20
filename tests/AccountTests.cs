using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WuWaSwitch;

internal static class AccountTests
{
    private static int _passed;
    private static int _failed;
    private static void Assert(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  PASS  " + name); }
        else { _failed++; Console.WriteLine("  FAIL  " + name); }
    }
    private static void PutVarInt(MemoryStream s, int value)
    {
        uint v = (uint)value;
        while (v >= 0x80) { s.WriteByte((byte)(v | 0x80)); v >>= 7; }
        s.WriteByte((byte)v);
    }
    private static byte[] LocalValue(string text, bool utf16)
    {
        byte[] body = utf16 ? Encoding.Unicode.GetBytes(text) : Encoding.UTF8.GetBytes(text);
        byte[] result = new byte[body.Length + 1];
        result[0] = utf16 ? (byte)0 : (byte)1;
        Buffer.BlockCopy(body, 0, result, 1, body.Length);
        return result;
    }
    private static string EncodeOAuth(string plain)
    {
        char[] c = plain.ToCharArray();
        for (int i = 0; i < c.Length; i++) c[i] = (char)(c[i] ^ 0x05);
        return new string(c);
    }

    private static void TestEnergyForecast()
    {
        Console.WriteLine("Live stamina interpolation and formatting data");
        AccountGameData d = new AccountGameData();
        d.Energy = 8; d.MaxEnergy = 240; d.AsOfUnixMs = 1000000;
        long interval = 360000;
        d.EnergyRecoverTime = d.AsOfUnixMs + (d.MaxEnergy - d.Energy) * interval;
        Assert(d.PredictedEnergy(d.AsOfUnixMs) == 8, "at sync timestamp predicted energy equals API value");
        Assert(d.PredictedEnergy(d.AsOfUnixMs + interval - 1) == 8, "no increment before one recovery interval");
        Assert(d.PredictedEnergy(d.AsOfUnixMs + interval + 1) == 9, "increments after one recovery interval");
        Assert(d.PredictedEnergy(d.EnergyRecoverTime - 1) == 239, "approaches full just before recovery timestamp");
        Assert(d.PredictedEnergy(d.EnergyRecoverTime) == 240 && d.EnergyFullInMilliseconds(d.EnergyRecoverTime) == 0, "reaches configured max at official full timestamp");
        d.Energy = 240;
        Assert(d.PredictedEnergy(0) == 240, "full energy stays full");
    }

    private static void TestOAuthAndParsing()
    {
        Console.WriteLine("Launcher credential transform and account parsing");
        string synthetic = "TestOnly-OAuthCode_0123456789abcd";
        string encoded = EncodeOAuth(synthetic);
        Assert(AccountSessionReader.DecodeOAuthCode(encoded) == synthetic, "XOR-0x05 launcher storage encoding round-trips");
        string inner = "{\"Base\":{\"Name\":\"silence\",\"Id\":802172336,\"Level\":57,\"WorldLevel\":6,\"Energy\":8,\"MaxEnergy\":240,\"StoreEnergy\":0,\"MaxStoreEnergy\":480,\"EnergyRecoverTime\":1797790822889,\"Liveness\":100,\"LivenessMaxCount\":100,\"LivenessUnlock\":true,\"RoleNum\":14,\"ActiveDays\":30,\"WeeklyInstCount\":3},\"BattlePass\":{\"Level\":61,\"WeekExp\":0,\"WeekMaxExp\":12000,\"Exp\":200,\"ExpLimit\":1000,\"IsUnlock\":true}}";
        AccountGameData d = AccountGameData.Parse(JsonCodec.Object(JsonCodec.Parse(inner), "test"), 123456789);
        Assert(d.Name == "silence" && d.Id == 802172336 && d.Level == 57 && d.WorldLevel == 6, "nickname, feature code, union level, SOL level parsed");
        Assert(d.Energy == 8 && d.MaxEnergy == 240 && d.StoreEnergy == 0 && d.MaxStoreEnergy == 480 && d.Liveness == 100, "waveplates, stored waveplates and liveness parsed");
        Assert(d.BattlePass.Level == 61 && d.BattlePass.WeekExp == 0 && d.BattlePass.WeekMaxExp == 12000, "battle pass live fields parsed");
        Assert(d.RoleNum == 14 && d.ActiveDays == 30 && d.WeeklyInstCount == 3 && d.AsOfUnixMs == 123456789, "extra profile fields and timestamp parsed");
        Assert(AccountLiveClient.EndpointFor("50004").Contains("kurogame.net") && AccountLiveClient.EndpointFor("10003").Contains("kurogame.com"), "Global and CN SDK endpoints kept separate");
        Assert(AccountLiveClient.RegionName("HMT") == "港澳台" && AccountLiveClient.RegionName("China") == "中国大陆", "region display names mapped");
    }

    private static void TestLevelDbWal()
    {
        Console.WriteLine("Chromium Local Storage LevelDB WAL decoding");
        string dir = Path.Combine(Path.GetTempPath(), "WuWaAccountTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string prefix = "_file://\0\u0001";
            string shortKey = "launcher/selected-character/kurogames:50004:aki:G153";
            string objectKey = "launcher/character-base/kurogames:50004:aki:G153";
            string selectedAccountKey = "launcher/selected-account/kurogames:50004:aki:G153";
            string accountJson = "{\"cuid\":\"1\",\"oauthCode\":\"" + EncodeOAuth("synthetic-session") + "\"}";
            string characterJson = "{\"region\":\"HMT\",\"game\":{\"roleId\":802172336,\"roleName\":\"silence\",\"level\":57}}";
            string baseJson = "{\"timestamp\":1797707560783,\"Base\":{\"Name\":\"silence\",\"Id\":802172336,\"Level\":57,\"WorldLevel\":6,\"Energy\":8,\"MaxEnergy\":240,\"StoreEnergy\":0,\"MaxStoreEnergy\":480,\"Liveness\":100,\"LivenessMaxCount\":100},\"BattlePass\":{\"Level\":61,\"WeekExp\":0,\"WeekMaxExp\":12000}}";
            List<KeyValuePair<byte[], byte[]>> entries = new List<KeyValuePair<byte[], byte[]>>
            {
                new KeyValuePair<byte[],byte[]>(Encoding.UTF8.GetBytes(prefix + selectedAccountKey), LocalValue(accountJson, false)),
                new KeyValuePair<byte[],byte[]>(Encoding.UTF8.GetBytes(prefix + shortKey), LocalValue(characterJson, false)),
                new KeyValuePair<byte[],byte[]>(Encoding.UTF8.GetBytes(prefix + objectKey), LocalValue(baseJson, true)),
                new KeyValuePair<byte[],byte[]>(Encoding.UTF8.GetBytes("_file://\0\u0001obsolete"), LocalValue("old", false))
            };
            using (MemoryStream batch = new MemoryStream())
            {
                byte[] seq = BitConverter.GetBytes((ulong)1); batch.Write(seq, 0, 8);
                byte[] count = BitConverter.GetBytes((int)(entries.Count + 1)); batch.Write(count, 0, 4);
                foreach (KeyValuePair<byte[], byte[]> kv in entries)
                {
                    batch.WriteByte(1); PutVarInt(batch, kv.Key.Length); batch.Write(kv.Key, 0, kv.Key.Length);
                    PutVarInt(batch, kv.Value.Length); batch.Write(kv.Value, 0, kv.Value.Length);
                }
                batch.WriteByte(0); byte[] delKey = Encoding.UTF8.GetBytes("_file://\0\u0001obsolete"); PutVarInt(batch, delKey.Length); batch.Write(delKey, 0, delKey.Length);
                byte[] payload = batch.ToArray();
                using (MemoryStream log = new MemoryStream())
                {
                    log.Write(new byte[] { 0, 0, 0, 0 }, 0, 4);
                    log.Write(BitConverter.GetBytes((ushort)payload.Length), 0, 2);
                    log.WriteByte(1); log.Write(payload, 0, payload.Length);
                    File.WriteAllBytes(Path.Combine(dir, "000003.log"), log.ToArray());
                }
            }
            Dictionary<byte[], byte[]> live = LevelDbLocalStorage.ReadLatest(dir);
            Dictionary<string, byte[]> byText = new Dictionary<string, byte[]>();
            foreach (KeyValuePair<byte[], byte[]> kv in live) byText[Encoding.UTF8.GetString(kv.Key)] = kv.Value;
            Assert(!byText.ContainsKey("_file://\0\u0001obsolete") && byText.Count == 3, "WAL PUT records loaded and deletion tombstone applied");
            Assert(AccountSessionReader.DecodeLocalStorageString(byText[prefix + selectedAccountKey]) == accountJson, "UTF-8 local storage value decoded");
            Assert(AccountSessionReader.DecodeLocalStorageString(byText[prefix + objectKey]) == baseJson, "UTF-16LE local storage value decoded");
            Assert(byText.ContainsKey(prefix + shortKey), "binary-prefixed Chromium key round-trips intact");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    public static int Run()
    {
        Console.WriteLine("Live account tests");
        try { TestEnergyForecast(); TestOAuthAndParsing(); TestLevelDbWal(); }
        catch (Exception ex) { _failed++; Console.WriteLine("UNHANDLED ACCOUNT TEST: " + ex.Message); Console.WriteLine(ex.StackTrace); }
        Console.WriteLine("ACCOUNT RESULT passed=" + _passed + " failed=" + _failed);
        return _failed;
    }
}
