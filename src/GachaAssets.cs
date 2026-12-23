using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace WuWaSwitch
{
    /// <summary>
    /// Embedded character / weapon artwork extracted from the official KuroBBS
    /// Wuthering Waves wiki by tools/make_gacha_icons.py.  The pack stores
    /// downscaled transparent PNGs (144x192 for characters, 128x128 for weapons)
    /// so the gacha archive can show real artwork offline without shipping a
    /// loose asset directory or depending on third-party icon services at runtime.
    /// </summary>
    public static class GachaIcons
    {
        public const string ResourceName = "WuWaSwitch.gacha.icons";
        private const int MaxIcons = 1024;
        private const int MaxImageBytes = 4 * 1024 * 1024;

        private sealed class Entry
        {
            public string Name;
            public bool Weapon;
            public byte[] Png;
        }

        private static readonly Dictionary<string, Entry> ByName =
            new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> ByNormalized =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Bitmap> BitmapCache =
            new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new object();
        private static bool _loaded;
        public static string LoadError { get; private set; }

        // Common Traditional -> Simplified name characters seen in imported archives.
        private static readonly Dictionary<char, char> Simplification = new Dictionary<char, char>
        {
            { '婭', '娅' }, { '羅', '罗' }, { '爾', '尔' }, { '維', '维' }, { '萊', '莱' },
            { '澤', '泽' }, { '諾', '诺' }, { '貝', '贝' }, { '薩', '萨' }, { '緹', '缇' },
            { '賽', '赛' }, { '麗', '丽' }, { '絲', '丝' }, { '蘭', '兰' }, { '瑪', '玛' },
            { '倫', '伦' }, { '馮', '冯' }, { '蓋', '盖' }
        };

        static GachaIcons()
        {
            EnsureLoaded();
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            lock (Sync)
            {
                if (_loaded) return;
                try
                {
                    Assembly assembly = typeof(GachaIcons).Assembly;
                    using (Stream stream = assembly.GetManifestResourceStream(ResourceName))
                    {
                        if (stream == null)
                        {
                            LoadError = "缺少内嵌图标资源 " + ResourceName;
                            return;
                        }
                        using (BinaryReader reader = new BinaryReader(stream, Encoding.UTF8, true))
                        {
                            string magic = Encoding.ASCII.GetString(reader.ReadBytes(4));
                            if (magic != "WWGI") throw new InvalidDataException("图标资源标记无效");
                            int version = reader.ReadInt32();
                            if (version != 1) throw new InvalidDataException("图标资源版本不受支持");
                            int count = reader.ReadInt32();
                            if (count < 0 || count > MaxIcons) throw new InvalidDataException("图标资源数量异常");
                            for (int i = 0; i < count; i++)
                            {
                                int nameLength = reader.ReadUInt16();
                                if (nameLength <= 0 || nameLength > 512) throw new InvalidDataException("图标名称长度异常");
                                string name = Encoding.UTF8.GetString(reader.ReadBytes(nameLength)).Trim();
                                bool weapon = reader.ReadByte() == 1;
                                int width = reader.ReadUInt16();
                                int height = reader.ReadUInt16();
                                int length = (int)reader.ReadUInt32();
                                if (name.Length == 0 || length <= 0 || length > MaxImageBytes)
                                    throw new InvalidDataException("图标条目异常");
                                byte[] png = reader.ReadBytes(length);
                                if (png.Length != length) throw new EndOfStreamException("图标数据不完整");
                                Entry entry = new Entry();
                                entry.Name = name;
                                entry.Weapon = weapon;
                                entry.Png = png;
                                ByName[name] = entry;
                                string normalized = NormalizeKey(name);
                                if (normalized.Length > 0 && !ByNormalized.ContainsKey(normalized))
                                    ByNormalized[normalized] = name;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    ByName.Clear();
                    ByNormalized.Clear();
                    LoadError = ex.Message;
                }
                finally
                {
                    _loaded = true;
                }
            }
        }

        public static int Count { get { EnsureLoaded(); return ByName.Count; } }

        public static int CharacterCount
        {
            get { EnsureLoaded(); return ByName.Values.Count(e => !e.Weapon); }
        }

        public static int WeaponCount
        {
            get { EnsureLoaded(); return ByName.Values.Count(e => e.Weapon); }
        }

        private static string NormalizeKey(string name)
        {
            if (String.IsNullOrEmpty(name)) return "";
            StringBuilder text = new StringBuilder(name.Length);
            foreach (char raw in name.Trim())
            {
                char ch = raw;
                char simplified;
                if (Simplification.TryGetValue(ch, out simplified)) ch = simplified;
                if (Char.IsWhiteSpace(ch)) continue;
                if (ch == '·' || ch == '•' || ch == '・' || ch == '-' || ch == '—' || ch == '–' || ch == '_' ||
                    ch == '「' || ch == '」' || ch == '『' || ch == '』' || ch == '"' || ch == '\'' || ch == '“' || ch == '”')
                    continue;
                text.Append(ch);
            }
            return text.ToString();
        }

        private static bool IsWeaponType(string resourceType)
        {
            string type = resourceType ?? "";
            return type.IndexOf("武器", StringComparison.Ordinal) >= 0 ||
                   type.IndexOf("weapon", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Resolves a gacha record name to the canonical wiki entry name, or null.</summary>
        public static string ResolveName(string name, string resourceType)
        {
            EnsureLoaded();
            if (String.IsNullOrWhiteSpace(name) || ByName.Count == 0) return null;
            string trimmed = name.Trim();
            Entry entry;
            if (ByName.TryGetValue(trimmed, out entry)) return entry.Name;
            string normalized = NormalizeKey(trimmed);
            string canonical;
            if (normalized.Length > 0 && ByNormalized.TryGetValue(normalized, out canonical)) return canonical;
            // Rover records omit their element and gender ("漂泊者" / "漂泊者·导电").
            if (normalized.StartsWith("漂泊者", StringComparison.Ordinal))
            {
                string suffix = normalized.Substring(3);
                string[] genders = { "女", "男" };
                foreach (string gender in genders)
                {
                    string candidate = "漂泊者" + gender + (suffix.Length > 0 ? suffix : "衍射");
                    if (ByNormalized.TryGetValue(candidate, out canonical)) return canonical;
                }
                foreach (string key in ByName.Keys)
                {
                    if (NormalizeKey(key).StartsWith("漂泊者", StringComparison.Ordinal)) return key;
                }
            }
            return null;
        }

        /// <summary>Returns a cached bitmap for a record, or null when no artwork is known.</summary>
        public static Bitmap Get(string name, string resourceType)
        {
            EnsureLoaded();
            string key = ResolveName(name, resourceType);
            if (key == null) return null;
            lock (Sync)
            {
                Bitmap bitmap;
                if (BitmapCache.TryGetValue(key, out bitmap)) return bitmap;
                Entry entry;
                if (!ByName.TryGetValue(key, out entry)) return null;
                try
                {
                    using (MemoryStream stream = new MemoryStream(entry.Png))
                    using (Image image = Image.FromStream(stream))
                    {
                        bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppPArgb);
                        using (Graphics g = Graphics.FromImage(bitmap)) g.DrawImage(image, 0, 0, image.Width, image.Height);
                    }
                    BitmapCache[key] = bitmap;
                    return bitmap;
                }
                catch
                {
                    return null;
                }
            }
        }

        public static bool IsWeapon(string resourceType) { return IsWeaponType(resourceType); }
    }
}
