using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WuWaSwitch
{
    /// <summary>Official launcher background feed config (…/official/background/&lt;code&gt;/zh-Hans.json).</summary>
    public sealed class BackgroundFeedConfig
    {
        public bool Enabled;
        public string BackgroundFile = "";
        public int BackgroundFileType;
        public string FirstFrameImage = "";
        public string Slogan = "";

        public static BackgroundFeedConfig Parse(string json)
        {
            if (String.IsNullOrWhiteSpace(json)) throw new SwitchException("官方背景配置为空。");
            IDictionary<string, object> root;
            try { root = JsonCodec.Object(JsonCodec.Parse(json), "官方背景配置"); }
            catch (Exception ex) { throw new SwitchException("官方背景配置无法解析：" + ex.Message); }
            BackgroundFeedConfig config = new BackgroundFeedConfig();
            config.Enabled = JsonCodec.Int(root, "functionSwitch", false) != 0;
            config.BackgroundFile = (JsonCodec.Str(root, "backgroundFile") ?? "").Trim();
            config.BackgroundFileType = JsonCodec.Int(root, "backgroundFileType", false);
            config.FirstFrameImage = JsonCodec.Str(root, "firstFrameImage");
            config.Slogan = JsonCodec.Str(root, "slogan");
            return config;
        }
    }

    public static class BackgroundMedia
    {
        public const int FrameRate = 12;
        public const int FrameWidth = 2048;
        public const int FrameHeight = 1216;
        public const int DefaultJpegQuality = 95;
        // MD5 of the official video embedded in assets/bg/official-bg.bin; lets the updater
        // skip a redundant conversion when the built-in animation is already the latest one.
        public const string EmbeddedSourceMd5 = "3d4d196eacf4faf33040f148e656914e";

        public static string BuildConfigUrl(string indexUrl, string functionCode)
        {
            return BuildConfigUrl(indexUrl, functionCode, "zh-Hans");
        }

        public static string BuildConfigUrl(string indexUrl, string functionCode, string locale)
        {
            if (String.IsNullOrWhiteSpace(indexUrl) || String.IsNullOrWhiteSpace(functionCode)) return "";
            string url = indexUrl.Trim();
            int query = url.IndexOf('?');
            if (query >= 0) url = url.Substring(0, query);
            int cut = url.LastIndexOf('/');
            if (cut <= 0) return "";
            string dir = url.Substring(0, cut + 1);
            string lang = String.IsNullOrWhiteSpace(locale) ? "zh-Hans" : locale.Trim();
            return dir + "background/" + Uri.EscapeDataString(functionCode.Trim()) + "/" + lang + ".json";
        }

        public static bool IsHttpUrl(string url)
        {
            if (String.IsNullOrWhiteSpace(url)) return false;
            Uri uri;
            return Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }
    }

    /// <summary>WWBG frame pack encoder (same layout as BackgroundAnimation consumes).</summary>
    public static class BackgroundPackCodec
    {
        public static byte[] Encode(IList<byte[]> frames, int width, int height, int fps)
        {
            if (frames == null || frames.Count == 0) throw new SwitchException("背景动画没有可写入的帧。");
            if (width <= 0 || height <= 0 || fps <= 0) throw new SwitchException("背景动画尺寸或帧率无效。");
            int count = frames.Count;
            long dataStart = 28L + (long)count * 12L;
            long total = dataStart;
            for (int i = 0; i < count; i++)
            {
                if (frames[i] == null || frames[i].Length == 0) throw new SwitchException("背景动画存在空帧。");
                total += frames[i].Length;
            }
            if (total > Int32.MaxValue) throw new SwitchException("背景动画帧包过大。");
            byte[] pack = new byte[(int)total];
            pack[0] = (byte)'W';
            pack[1] = (byte)'W';
            pack[2] = (byte)'B';
            pack[3] = (byte)'G';
            WriteInt32(pack, 4, 1);
            WriteInt32(pack, 8, count);
            WriteInt32(pack, 12, width);
            WriteInt32(pack, 16, height);
            WriteInt32(pack, 20, fps);
            long offset = dataStart;
            for (int i = 0; i < count; i++)
            {
                WriteInt64(pack, 28 + i * 8, offset);
                WriteInt32(pack, 28 + count * 8 + i * 4, frames[i].Length);
                Buffer.BlockCopy(frames[i], 0, pack, (int)offset, frames[i].Length);
                offset += frames[i].Length;
            }
            return pack;
        }

        public static bool IsValidPack(byte[] pack)
        {
            if (pack == null || pack.Length < 28) return false;
            if (pack[0] != (byte)'W' || pack[1] != (byte)'W' || pack[2] != (byte)'B' || pack[3] != (byte)'G') return false;
            int version = ReadInt32(pack, 4);
            int count = ReadInt32(pack, 8);
            int width = ReadInt32(pack, 12);
            int height = ReadInt32(pack, 16);
            int fps = ReadInt32(pack, 20);
            if (version != 1 || count <= 0 || width <= 0 || height <= 0 || fps <= 0) return false;
            long dataStart = 28L + (long)count * 12L;
            if (pack.Length < dataStart) return false;
            for (int i = 0; i < count; i++)
            {
                long offset = ReadInt64(pack, 28 + i * 8);
                int length = ReadInt32(pack, 28 + count * 8 + i * 4);
                if (offset < dataStart || length <= 0 || offset + length > pack.Length) return false;
            }
            return true;
        }

        public static bool IsValidPackFile(string path)
        {
            try
            {
                if (String.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length < 28 || stream.Length > Int32.MaxValue) return false;
                    byte[] header = new byte[28];
                    if (stream.Read(header, 0, header.Length) != header.Length) return false;
                    if (header[0] != (byte)'W' || header[1] != (byte)'W' || header[2] != (byte)'B' || header[3] != (byte)'G') return false;
                    int version = ReadInt32(header, 4);
                    int count = ReadInt32(header, 8);
                    int width = ReadInt32(header, 12);
                    int height = ReadInt32(header, 16);
                    int fps = ReadInt32(header, 20);
                    if (version != 1 || count <= 0 || width <= 0 || height <= 0 || fps <= 0) return false;
                    long dataStart = 28L + (long)count * 12L;
                    if (stream.Length < dataStart) return false;
                    byte[] table = new byte[count * 12];
                    if (stream.Read(table, 0, table.Length) != table.Length) return false;
                    for (int i = 0; i < count; i++)
                    {
                        long offset = BitConverter.ToInt64(table, i * 8);
                        int length = BitConverter.ToInt32(table, count * 8 + i * 4);
                        if (offset < dataStart || length <= 0 || offset + length > stream.Length) return false;
                    }
                    return true;
                }
            }
            catch { return false; }
        }

        private static void WriteInt32(byte[] buffer, int offset, int value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, offset, 4);
        }

        private static void WriteInt64(byte[] buffer, int offset, long value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, offset, 8);
        }

        private static int ReadInt32(byte[] buffer, int offset)
        {
            return BitConverter.ToInt32(buffer, offset);
        }

        private static long ReadInt64(byte[] buffer, int offset)
        {
            return BitConverter.ToInt64(buffer, offset);
        }
    }

    /// <summary>
    /// Decodes the official H.264 background clip with Windows Media Foundation and re-encodes
    /// it as JPEG frames. No external tools are required (Windows 10/11 ship the H.264 decoder).
    /// </summary>
    public static class BackgroundVideoDecoder
    {
        private const uint MfVersion = 0x00020070;
        private const int FirstVideoStream = unchecked((int)0xFFFFFFFC);
        private const int AllStreams = unchecked((int)0xFFFFFFFE);
        private const int FlagCurrentMediaTypeChanged = 0x1;
        private const int FlagEndOfStream = 0x2;

        // COM interfaces that inherit from IMFAttributes are declared flat here:
        // the CLR interop layer does not shift derived vtable slots by inherited methods.
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
        private interface IMFAttributes
        {
            [PreserveSig] int GetItem();
            [PreserveSig] int GetItemType();
            [PreserveSig] int CompareItem();
            [PreserveSig] int Compare();
            [PreserveSig] int GetUINT32(ref Guid key, out uint value);
            [PreserveSig] int GetUINT64(ref Guid key, out ulong value);
            [PreserveSig] int GetDouble();
            [PreserveSig] int GetGUID();
            [PreserveSig] int GetStringLength();
            [PreserveSig] int GetString();
            [PreserveSig] int GetAllocatedString();
            [PreserveSig] int GetBlobSize();
            [PreserveSig] int GetBlob();
            [PreserveSig] int GetAllocatedBlob();
            [PreserveSig] int GetUnknown();
            [PreserveSig] int SetItem();
            [PreserveSig] int DeleteItem();
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid key, uint value);
            [PreserveSig] int SetUINT64(ref Guid key, ulong value);
            [PreserveSig] int SetDouble();
            [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
            [PreserveSig] int SetString();
            [PreserveSig] int SetBlob();
            [PreserveSig] int SetUnknown();
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount();
            [PreserveSig] int GetItemByIndex();
            [PreserveSig] int CopyAllItems();
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
        private interface IMFMediaType
        {
            [PreserveSig] int GetItem();
            [PreserveSig] int GetItemType();
            [PreserveSig] int CompareItem();
            [PreserveSig] int Compare();
            [PreserveSig] int GetUINT32(ref Guid key, out uint value);
            [PreserveSig] int GetUINT64(ref Guid key, out ulong value);
            [PreserveSig] int GetDouble();
            [PreserveSig] int GetGUID();
            [PreserveSig] int GetStringLength();
            [PreserveSig] int GetString();
            [PreserveSig] int GetAllocatedString();
            [PreserveSig] int GetBlobSize();
            [PreserveSig] int GetBlob();
            [PreserveSig] int GetAllocatedBlob();
            [PreserveSig] int GetUnknown();
            [PreserveSig] int SetItem();
            [PreserveSig] int DeleteItem();
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid key, uint value);
            [PreserveSig] int SetUINT64(ref Guid key, ulong value);
            [PreserveSig] int SetDouble();
            [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
            [PreserveSig] int SetString();
            [PreserveSig] int SetBlob();
            [PreserveSig] int SetUnknown();
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount();
            [PreserveSig] int GetItemByIndex();
            [PreserveSig] int CopyAllItems();
            [PreserveSig] int GetRepresentation();
            [PreserveSig] int GetMediaTypeNumber();
            [PreserveSig] int GetEmptyType();
            [PreserveSig] int SetEmptyType();
            [PreserveSig] int GetMajorType();
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
        private interface IMFSample
        {
            [PreserveSig] int GetItem();
            [PreserveSig] int GetItemType();
            [PreserveSig] int CompareItem();
            [PreserveSig] int Compare();
            [PreserveSig] int GetUINT32(ref Guid key, out uint value);
            [PreserveSig] int GetUINT64(ref Guid key, out ulong value);
            [PreserveSig] int GetDouble();
            [PreserveSig] int GetGUID();
            [PreserveSig] int GetStringLength();
            [PreserveSig] int GetString();
            [PreserveSig] int GetAllocatedString();
            [PreserveSig] int GetBlobSize();
            [PreserveSig] int GetBlob();
            [PreserveSig] int GetAllocatedBlob();
            [PreserveSig] int GetUnknown();
            [PreserveSig] int SetItem();
            [PreserveSig] int DeleteItem();
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid key, uint value);
            [PreserveSig] int SetUINT64(ref Guid key, ulong value);
            [PreserveSig] int SetDouble();
            [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
            [PreserveSig] int SetString();
            [PreserveSig] int SetBlob();
            [PreserveSig] int SetUnknown();
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount();
            [PreserveSig] int GetItemByIndex();
            [PreserveSig] int CopyAllItems();
            [PreserveSig] int GetSampleFlags(out uint flags);
            [PreserveSig] int SetSampleFlags(uint flags);
            [PreserveSig] int GetSampleTime(out long time);
            [PreserveSig] int SetSampleTime(long time);
            [PreserveSig] int GetSampleDuration(out long duration);
            [PreserveSig] int SetSampleDuration(long duration);
            [PreserveSig] int GetBufferCount(out int count);
            [PreserveSig] int GetBufferByIndex(int index, out IMFMediaBuffer buffer);
            [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
            [PreserveSig] int AddBuffer();
            [PreserveSig] int RemoveBufferByIndex();
            [PreserveSig] int RemoveAllBuffers();
            [PreserveSig] int GetTotalLength();
            [PreserveSig] int CopyToBuffer();
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("045FA593-8799-42b8-BC8D-8968C6453507")]
        private interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
            [PreserveSig] int Unlock();
            [PreserveSig] int GetCurrentLength(out int length);
            [PreserveSig] int SetCurrentLength(int length);
            [PreserveSig] int GetMaxLength(out int length);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
        private interface IMFSourceReader
        {
            [PreserveSig] int GetStreamSelection(int index, [MarshalAs(UnmanagedType.Bool)] out bool selected);
            [PreserveSig] int SetStreamSelection(int index, [MarshalAs(UnmanagedType.Bool)] bool selected);
            [PreserveSig] int GetNativeMediaType(int index, int typeIndex, out IMFMediaType type);
            [PreserveSig] int GetCurrentMediaType(int index, out IMFMediaType type);
            [PreserveSig] int SetCurrentMediaType(int index, IntPtr reserved, IMFMediaType type);
            [PreserveSig] int SetCurrentPosition();
            [PreserveSig] int ReadSample(int index, int flags, out int actualIndex, out int streamFlags, out long timestamp, out IMFSample sample);
            [PreserveSig] int Flush(int index);
            [PreserveSig] int GetServiceForStream();
            [PreserveSig] int GetPresentationAttribute();
        }

        [DllImport("mfplat.dll")]
        private static extern int MFStartup(uint version, uint flags);

        [DllImport("mfplat.dll")]
        private static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        private static extern int MFCreateAttributes(out IMFAttributes attributes, uint initialSize);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMediaType(out IMFMediaType mediaType);

        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        private static extern int MFCreateSourceReaderFromURL(string url, IMFAttributes attributes, out IMFSourceReader reader);

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr destination, IntPtr source, UIntPtr count);

        private static readonly Guid KeyMajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid KeySubType = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid KeyFrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid KeyDefaultStride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly Guid ValueVideo = new Guid("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid ValueRgb32 = new Guid("00000016-0000-0010-8000-00AA00389B71");
        private static readonly Guid KeyEnableVideoProcessing = new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");

        private static void Check(int hr, string step)
        {
            if (hr < 0) throw new SwitchException("背景视频解码失败（" + step + "，0x" + hr.ToString("X8") + "）。");
        }

        public static byte[] BuildPack(string videoPath, int width, int height, int fps, Action<string> progress)
        {
            if (String.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
                throw new SwitchException("找不到要转换的官方背景视频。");
            if (width <= 0) width = BackgroundMedia.FrameWidth;
            if (height <= 0) height = BackgroundMedia.FrameHeight;
            if (fps <= 0) fps = BackgroundMedia.FrameRate;
            List<byte[]> frames = DecodeFrames(videoPath, width, height, fps, progress);
            if (frames.Count == 0) throw new SwitchException("背景视频中没有解码出任何画面。");
            return BackgroundPackCodec.Encode(frames, width, height, fps);
        }

        private static List<byte[]> DecodeFrames(string videoPath, int targetWidth, int targetHeight, int fps, Action<string> progress)
        {
            List<byte[]> frames = new List<byte[]>();
            int startup = MFStartup(MfVersion, 0);
            if (startup < 0)
                throw new SwitchException("Windows 媒体组件不可用（0x" + startup.ToString("X8") + "），无法转换官方背景。");
            IMFAttributes attributes = null;
            IMFSourceReader reader = null;
            IMFMediaType outputType = null;
            try
            {
                Check(MFCreateAttributes(out attributes, 2), "MFCreateAttributes");
                Guid enableKey = KeyEnableVideoProcessing;
                Check(attributes.SetUINT32(ref enableKey, 1), "EnableVideoProcessing");
                Check(MFCreateSourceReaderFromURL(videoPath, attributes, out reader), "MFCreateSourceReaderFromURL");
                Check(reader.SetStreamSelection(AllStreams, false), "SetStreamSelection(all)");
                Check(reader.SetStreamSelection(FirstVideoStream, true), "SetStreamSelection(video)");

                Guid majorKey = KeyMajorType, videoValue = ValueVideo;
                Guid subTypeKey = KeySubType, rgbValue = ValueRgb32;
                Guid frameSizeKey = KeyFrameSize;
                Check(MFCreateMediaType(out outputType), "MFCreateMediaType");
                Check(outputType.SetGUID(ref majorKey, ref videoValue), "SetGUID(MT_MAJOR_TYPE)");
                Check(outputType.SetGUID(ref subTypeKey, ref rgbValue), "SetGUID(MT_SUBTYPE)");
                ulong requestedSize = ((ulong)(uint)targetWidth << 32) | (uint)targetHeight;
                Check(outputType.SetUINT64(ref frameSizeKey, requestedSize), "SetUINT64(MT_FRAME_SIZE)");
                int setHr = reader.SetCurrentMediaType(FirstVideoStream, IntPtr.Zero, outputType);
                Marshal.ReleaseComObject(outputType);
                outputType = null;
                if (setHr < 0)
                {
                    // Some decoders reject a scaled RGB32 type; decode at native size and let GDI+ scale.
                    Check(MFCreateMediaType(out outputType), "MFCreateMediaType(native)");
                    Check(outputType.SetGUID(ref majorKey, ref videoValue), "SetGUID(MT_MAJOR_TYPE)");
                    Check(outputType.SetGUID(ref subTypeKey, ref rgbValue), "SetGUID(MT_SUBTYPE)");
                    Check(reader.SetCurrentMediaType(FirstVideoStream, IntPtr.Zero, outputType), "SetCurrentMediaType(native)");
                    Marshal.ReleaseComObject(outputType);
                    outputType = null;
                }

                int width = 0, height = 0, stride = 0;
                ReadVideoGeometry(reader, out width, out height, out stride);
                long interval = 10000000L / fps;
                long nextTarget = -1;
                int samples = 0;
                while (true)
                {
                    int actualIndex, streamFlags;
                    long timestamp;
                    IMFSample sample;
                    Check(reader.ReadSample(FirstVideoStream, 0, out actualIndex, out streamFlags, out timestamp, out sample), "ReadSample");
                    if ((streamFlags & FlagEndOfStream) != 0 || sample == null)
                    {
                        if (sample != null) Marshal.ReleaseComObject(sample);
                        break;
                    }
                    try
                    {
                        if ((streamFlags & FlagCurrentMediaTypeChanged) != 0)
                            ReadVideoGeometry(reader, out width, out height, out stride);
                        // Some MP4 tracks present their first sample after a small edit-list offset;
                        // anchor the sampling grid to the first decoded timestamp so frames stay evenly spaced.
                        if (nextTarget < 0) nextTarget = timestamp;
                        if (timestamp >= nextTarget)
                        {
                            byte[] jpeg = CaptureFrame(sample, width, height, stride, targetWidth, targetHeight);
                            if (jpeg != null && jpeg.Length > 0) frames.Add(jpeg);
                            nextTarget += interval;
                            while (nextTarget <= timestamp) nextTarget += interval;
                            if (progress != null && frames.Count % 12 == 0)
                                progress("正在生成背景帧 " + frames.Count + "…");
                        }
                    }
                    finally { Marshal.ReleaseComObject(sample); }
                    samples++;
                    if (samples > 100000) break;
                }
            }
            finally
            {
                if (outputType != null) { try { Marshal.ReleaseComObject(outputType); } catch { } }
                if (reader != null) { try { Marshal.ReleaseComObject(reader); } catch { } }
                if (attributes != null) { try { Marshal.ReleaseComObject(attributes); } catch { } }
                try { MFShutdown(); } catch { }
            }
            return frames;
        }

        private static void ReadVideoGeometry(IMFSourceReader reader, out int width, out int height, out int stride)
        {
            IMFMediaType current;
            Check(reader.GetCurrentMediaType(FirstVideoStream, out current), "GetCurrentMediaType");
            try
            {
                Guid frameSizeKey = KeyFrameSize;
                Guid strideKey = KeyDefaultStride;
                ulong size;
                Check(current.GetUINT64(ref frameSizeKey, out size), "GetUINT64(MT_FRAME_SIZE)");
                width = (int)(size >> 32);
                height = (int)(size & 0xffffffffUL);
                uint rawStride;
                int strideHr = current.GetUINT32(ref strideKey, out rawStride);
                stride = width * 4;
                if (strideHr >= 0)
                {
                    int candidate = unchecked((int)rawStride);
                    int abs = Math.Abs(candidate);
                    if (candidate != 0 && abs >= width * 4 && abs <= width * 4 + 4096) stride = candidate;
                }
                if (width <= 0 || height <= 0) throw new SwitchException("背景视频尺寸无效。");
            }
            finally { Marshal.ReleaseComObject(current); }
        }

        private static byte[] CaptureFrame(IMFSample sample, int width, int height, int stride, int targetWidth, int targetHeight)
        {
            IMFMediaBuffer buffer;
            int convertHr = sample.ConvertToContiguousBuffer(out buffer);
            if (convertHr < 0)
            {
                int bufferCount = -1;
                int countHr = sample.GetBufferCount(out bufferCount);
                int indexHr = sample.GetBufferByIndex(0, out buffer);
                if (indexHr < 0)
                    throw new SwitchException("背景视频解码失败（ConvertToContiguousBuffer=0x" + convertHr.ToString("X8") +
                        "，bufferCount=" + bufferCount + "/0x" + countHr.ToString("X8") + "，GetBufferByIndex=0x" + indexHr.ToString("X8") + "）。");
            }
            try
            {
                IntPtr pointer;
                int maxLength, currentLength;
                Check(buffer.Lock(out pointer, out maxLength, out currentLength), "Lock");
                try
                {
                    using (Bitmap native = new Bitmap(width, height, PixelFormat.Format32bppRgb))
                    {
                        BitmapData data = native.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                        try
                        {
                            int absStride = Math.Abs(stride);
                            if (absStride * (long)height > currentLength + absStride)
                            {
                                stride = width * 4;
                                absStride = stride;
                            }
                            int rowBytes = Math.Min(width * 4, absStride);
                            for (int y = 0; y < height; y++)
                            {
                                IntPtr source = stride >= 0
                                    ? IntPtr.Add(pointer, y * absStride)
                                    : IntPtr.Add(pointer, (height - 1 - y) * absStride);
                                CopyMemory(IntPtr.Add(data.Scan0, y * data.Stride), source, (UIntPtr)(uint)rowBytes);
                            }
                        }
                        finally { native.UnlockBits(data); }

                        Bitmap output = native;
                        Bitmap resized = null;
                        try
                        {
                            if (targetWidth > 0 && targetHeight > 0 && (width != targetWidth || height != targetHeight))
                            {
                                resized = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppRgb);
                                using (Graphics g = Graphics.FromImage(resized))
                                {
                                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                    g.DrawImage(native, new Rectangle(0, 0, targetWidth, targetHeight),
                                        new Rectangle(0, 0, width, height), GraphicsUnit.Pixel);
                                }
                                output = resized;
                            }
                            using (MemoryStream stream = new MemoryStream())
                            {
                                SaveJpeg(output, stream, BackgroundMedia.DefaultJpegQuality);
                                return stream.ToArray();
                            }
                        }
                        finally { if (resized != null) resized.Dispose(); }
                    }
                }
                finally { buffer.Unlock(); }
            }
            finally { Marshal.ReleaseComObject(buffer); }
        }

        private static void SaveJpeg(Bitmap bitmap, Stream stream, int quality)
        {
            ImageCodecInfo jpeg = null;
            foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders())
                if (codec.FormatID == ImageFormat.Jpeg.Guid) { jpeg = codec; break; }
            if (jpeg == null) throw new SwitchException("系统缺少 JPEG 编码器。");
            using (EncoderParameters parameters = new EncoderParameters(1))
            {
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                bitmap.Save(stream, jpeg, parameters);
            }
        }
    }

    public sealed class BackgroundUpdateState
    {
        public string Url = "";
        public string SourceMd5 = "";
        public string Source = "";
        public int Width;
        public int Height;
        public int Count;
        public int Fps;
        public string UpdatedAt = "";
        public List<string> Urls = new List<string>();

        public bool KnowsUrl(string url)
        {
            if (String.IsNullOrWhiteSpace(url)) return false;
            string value = url.Trim();
            if (String.Equals(Url ?? "", value, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string known in Urls)
                if (String.Equals((known ?? "").Trim(), value, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // Keeps every official feed URL already verified to serve the same clip, so
        // switching between CN and global channels does not re-download identical video.
        public void RememberUrl(string url)
        {
            string value = (url ?? "").Trim();
            if (value.Length == 0) return;
            Url = value;
            List<string> next = new List<string>();
            next.Add(value);
            foreach (string known in Urls)
            {
                if (next.Count >= 8) break;
                string item = (known ?? "").Trim();
                if (item.Length == 0 || String.Equals(item, value, StringComparison.OrdinalIgnoreCase)) continue;
                if (!next.Contains(item)) next.Add(item);
            }
            Urls = next;
        }

        public static BackgroundUpdateState Load(string file)
        {
            if (String.IsNullOrEmpty(file) || !File.Exists(file)) return null;
            try
            {
                IDictionary<string, object> root = JsonCodec.Object(JsonCodec.Parse(File.ReadAllText(file, Encoding.UTF8)), "背景状态");
                if (JsonCodec.Str(root, "schema") != BackgroundAutoUpdater.StateSchema) return null;
                BackgroundUpdateState state = new BackgroundUpdateState();
                state.Url = JsonCodec.Str(root, "url");
                state.SourceMd5 = JsonCodec.Str(root, "sourceMd5");
                state.Source = JsonCodec.Str(root, "source");
                state.Width = JsonCodec.Int(root, "width", false);
                state.Height = JsonCodec.Int(root, "height", false);
                state.Count = JsonCodec.Int(root, "count", false);
                state.Fps = JsonCodec.Int(root, "fps", false);
                state.UpdatedAt = JsonCodec.Str(root, "updatedAt");
                object urls;
                if (root.TryGetValue("urls", out urls))
                {
                    try
                    {
                        foreach (object item in JsonCodec.Array(urls, "背景地址列表"))
                        {
                            string value = item as string;
                            if (!String.IsNullOrWhiteSpace(value) &&
                                !String.Equals(value.Trim(), state.Url, StringComparison.OrdinalIgnoreCase) &&
                                !state.Urls.Contains(value.Trim()))
                                state.Urls.Add(value.Trim());
                        }
                    }
                    catch { }
                }
                if (String.IsNullOrEmpty(state.Url) || String.IsNullOrEmpty(state.Source)) return null;
                state.RememberUrl(state.Url);
                return state;
            }
            catch { return null; }
        }

        public void Save(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["schema"] = BackgroundAutoUpdater.StateSchema;
            root["version"] = 1;
            RememberUrl(Url);
            root["url"] = Url;
            root["urls"] = Urls;
            root["sourceMd5"] = SourceMd5;
            root["source"] = Source;
            root["width"] = Width;
            root["height"] = Height;
            root["count"] = Count;
            root["fps"] = Fps;
            root["updatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            string temp = file + ".tmp";
            File.WriteAllText(temp, JsonCodec.Stringify(root), new UTF8Encoding(false));
            if (File.Exists(file)) File.Delete(file);
            File.Move(temp, file);
        }
    }

    public enum BackgroundUpdateDecision
    {
        Skip,
        UpdateUrlOnly,
        UseEmbedded,
        Convert
    }

    public sealed class BackgroundUpdateResult
    {
        public bool Changed;
        public string Source = "";
        public string Message = "";
    }

    /// <summary>
    /// Follows the official launcher background feed: index.json → config.functionCode.background
    /// → background/&lt;code&gt;/zh-Hans.json → backgroundFile video. When the reported clip differs
    /// from the cached/included one it is downloaded, converted to a WWBG pack and swapped live.
    /// </summary>
    public static class BackgroundAutoUpdater
    {
        public const string StateSchema = "wuwa-switch-background";

        public static string CacheDir(ManagerOptions options)
        {
            return Path.Combine(options.AppRoot, "bg");
        }

        public static string PackPath(ManagerOptions options)
        {
            return Path.Combine(CacheDir(options), "current.bin");
        }

        public static string StatePath(ManagerOptions options)
        {
            return Path.Combine(CacheDir(options), "state.json");
        }

        public static string ExtractVideoUrl(string json)
        {
            try
            {
                BackgroundFeedConfig feed = BackgroundFeedConfig.Parse(json);
                if (!feed.Enabled) return "";
                if (!BackgroundMedia.IsHttpUrl(feed.BackgroundFile)) return "";
                return feed.BackgroundFile.Trim();
            }
            catch { return ""; }
        }

        public static BackgroundUpdateDecision Decide(BackgroundUpdateState state, string videoUrl, string downloadedMd5, bool cacheReady, string embeddedMd5)
        {
            bool sameUrl = state != null && state.KnowsUrl(videoUrl);
            bool stateReady = state != null &&
                ((String.Equals(state.Source, "cache", StringComparison.OrdinalIgnoreCase) && cacheReady) ||
                 String.Equals(state.Source, "embedded", StringComparison.OrdinalIgnoreCase));
            if (sameUrl && stateReady) return BackgroundUpdateDecision.Skip;
            bool sameContent = state != null && !String.IsNullOrEmpty(downloadedMd5) &&
                String.Equals(state.SourceMd5 ?? "", downloadedMd5, StringComparison.OrdinalIgnoreCase);
            if (sameContent && stateReady) return BackgroundUpdateDecision.UpdateUrlOnly;
            if (!String.IsNullOrEmpty(downloadedMd5) &&
                String.Equals(downloadedMd5, embeddedMd5, StringComparison.OrdinalIgnoreCase))
                return BackgroundUpdateDecision.UseEmbedded;
            return BackgroundUpdateDecision.Convert;
        }

        public static string ResolveVideoUrl(OfficialIndex index)
        {
            if (index == null || String.IsNullOrEmpty(index.ConfigUrl) || String.IsNullOrEmpty(index.BackgroundFunctionCode)) return "";
            string code = index.BackgroundFunctionCode.Trim();
            string[] locales = new string[] { "zh-Hans", "zh-Hant" };
            for (int i = 0; i < locales.Length; i++)
            {
                string url = BackgroundMedia.BuildConfigUrl(index.ConfigUrl, code, locales[i]);
                if (String.IsNullOrEmpty(url)) continue;
                try
                {
                    string video = ExtractVideoUrl(HttpResource.GetText(url));
                    if (!String.IsNullOrEmpty(video)) return video;
                }
                catch { }
            }
            return "";
        }

        public static BackgroundUpdateResult Refresh(ManagerOptions options, OfficialIndex index, Action<string> log)
        {
            BackgroundUpdateResult result = new BackgroundUpdateResult();
            if (options == null) return result;
            string videoUrl = ResolveVideoUrl(index);
            if (String.IsNullOrEmpty(videoUrl))
            {
                result.Message = "未获取到官方背景配置";
                return result;
            }
            string cacheDir = CacheDir(options);
            string packPath = PackPath(options);
            string statePath = StatePath(options);
            BackgroundUpdateState state = BackgroundUpdateState.Load(statePath);
            bool cacheReady = state != null &&
                String.Equals(state.Source, "cache", StringComparison.OrdinalIgnoreCase) &&
                BackgroundPackCodec.IsValidPackFile(packPath);
            if (state != null && state.KnowsUrl(videoUrl) &&
                ((String.Equals(state.Source, "cache", StringComparison.OrdinalIgnoreCase) && cacheReady) ||
                 String.Equals(state.Source, "embedded", StringComparison.OrdinalIgnoreCase)))
            {
                result.Source = state.Source;
                result.Message = "背景已是最新";
                return result;
            }
            Directory.CreateDirectory(cacheDir);
            string videoPath = Path.Combine(cacheDir, "source.tmp");
            string tempPack = Path.Combine(cacheDir, "current.tmp");
            try
            {
                if (log != null) log("发现官方背景配置：" + videoUrl);
                HttpResource.DownloadToFile(videoUrl, videoPath, null);
                string md5 = ResourceHash.Md5File(videoPath);
                BackgroundUpdateDecision decision = Decide(state, videoUrl, md5, cacheReady, BackgroundMedia.EmbeddedSourceMd5);
                if (decision == BackgroundUpdateDecision.Skip)
                {
                    result.Source = state == null ? "" : state.Source;
                    return result;
                }
                if (decision == BackgroundUpdateDecision.UpdateUrlOnly)
                {
                    state.RememberUrl(videoUrl);
                    state.Save(statePath);
                    result.Source = state.Source;
                    result.Message = "背景内容未变，只更新来源地址";
                    return result;
                }
                if (decision == BackgroundUpdateDecision.UseEmbedded)
                {
                    bool hadCache = File.Exists(packPath);
                    if (hadCache) { try { File.Delete(packPath); } catch { } }
                    BackgroundUpdateState next = new BackgroundUpdateState();
                    next.Url = videoUrl;
                    next.Urls.Add(videoUrl);
                    next.SourceMd5 = md5;
                    next.Source = "embedded";
                    next.Width = BackgroundMedia.FrameWidth;
                    next.Height = BackgroundMedia.FrameHeight;
                    next.Fps = BackgroundMedia.FrameRate;
                    next.Save(statePath);
                    result.Changed = hadCache;
                    result.Source = "embedded";
                    result.Message = "官方背景与内置版本一致";
                    return result;
                }
                if (log != null) log("正在转换新版官方背景动画…");
                byte[] pack = BackgroundVideoDecoder.BuildPack(videoPath, BackgroundMedia.FrameWidth,
                    BackgroundMedia.FrameHeight, BackgroundMedia.FrameRate,
                    delegate(string message) { if (log != null) log(message); });
                if (!BackgroundPackCodec.IsValidPack(pack)) throw new SwitchException("生成的背景帧包无效。");
                File.WriteAllBytes(tempPack, pack);
                if (File.Exists(packPath)) File.Delete(packPath);
                File.Move(tempPack, packPath);
                BackgroundUpdateState applied = new BackgroundUpdateState();
                applied.Url = videoUrl;
                applied.Urls.Add(videoUrl);
                applied.SourceMd5 = md5;
                applied.Source = "cache";
                applied.Width = BackgroundMedia.FrameWidth;
                applied.Height = BackgroundMedia.FrameHeight;
                applied.Fps = BackgroundMedia.FrameRate;
                applied.Count = BitConverter.ToInt32(pack, 8);
                applied.Save(statePath);
                result.Changed = true;
                result.Source = "cache";
                result.Message = "已切换新版官方背景动画";
                if (log != null) log(result.Message + "（" + applied.Count + " 帧）");
                return result;
            }
            finally
            {
                try { if (File.Exists(videoPath)) File.Delete(videoPath); } catch { }
                try { if (File.Exists(tempPack)) File.Delete(tempPack); } catch { }
            }
        }
    }
}
