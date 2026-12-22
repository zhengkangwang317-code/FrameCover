using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace FrameCover;

enum VideoFormat { Mp4, Mkv, Wmv, Ts }

static class VideoFile
{
    // Extensions are only hints for folder navigation, messages and output names.
    internal static bool MatchesName(string path, VideoFormat format) =>
        Path.GetExtension(path).Equals("." + format, StringComparison.OrdinalIgnoreCase);
    internal static bool IsFolderCandidate(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".wmv" or ".ts" or ".mkv";

    internal static VideoFormat Detect(string path)
    {
        using var file = File.OpenRead(path);
        return Detect(file);
    }
    internal static VideoFormat Detect(FileStream file)
    {
        long position = file.Position;
        try
        {
            var head = Get(file, 0, (int)Math.Min(4096, file.Length));
            VideoFormat? found = null;
            void Match(VideoFormat format)
            {
                if (found != null) throw new InvalidDataException("检测到多个封装格式，无法安全处理。");
                found = format;
            }
            if (head.Length >= 16 && new Guid(head.AsSpan(0, 16)) == AsfHeader.Header) Match(VideoFormat.Wmv);
            if (head is [0x1A, 0x45, 0xDF, 0xA3, ..]) Match(VideoFormat.Mkv);
            if (Remux.PacketSize(head, file.Length) != 0) Match(VideoFormat.Ts);
            if (Mp4.HasFileType(file)) Match(VideoFormat.Mp4);
            return found ?? throw new InvalidDataException("无法识别视频封装。请选择完整的 MP4、MKV、WMV 或 MPEG-TS 视频。");
        }
        finally { file.Position = position; }
    }
    public static bool NeedsRemux(string path)
    {
        using var file = File.OpenRead(path);
        return NeedsRemux(file, Detect(file), out _);
    }
    internal static bool NeedsRemux(FileStream file, VideoFormat format, out bool mdtaFallback)
    {
        mdtaFallback = false;
        if (format is VideoFormat.Wmv or VideoFormat.Mkv) return false;
        if (format == VideoFormat.Mp4)
        {
            var info = Mp4.InspectRemux(file);
            if (!info.Required) return false;
            mdtaFallback = !info.Fragmented;
        }
        Remux.CheckTools();
        return true;
    }
    public static bool HasCover(string path) => HasCover(path, Detect(path));
    internal static bool HasCover(string path, VideoFormat format) => format switch
    {
        VideoFormat.Mkv => Mkv.HasCover(path),
        VideoFormat.Wmv => Wmv.HasCover(path),
        VideoFormat.Mp4 => Mp4.HasCover(path),
        VideoFormat.Ts => false,
        _ => throw new InvalidDataException()
    };

    public static void Recover(string path)
    {
        // A partial write may have damaged the header. Dispatch by journal,
        // then let each reader verify the complete record and file identity.
        int magic;
        using (var reader = new BinaryReader(File.OpenRead(RecordPath(path))))
            magic = reader.ReadInt32();
        switch (magic)
        {
            case Mkv.Magic: Mkv.Recover(path); break;
            case Wmv.Magic: Wmv.Recover(path); break;
            case Mp4.SingleRange or Mp4.WithSuffix: Mp4.Recover(path); break;
            default: throw new IOException("无法识别恢复记录，请保留视频和恢复记录。");
        }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int eventId, int flags, string file, IntPtr unused);
    public static void Refresh(string path)
    {
        SHChangeNotify(0x2000, 0x2005, path, IntPtr.Zero);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct HandleInfo
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, High, Low;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out HandleInfo info);
    internal static string Identity(FileStream f, bool withSafetyLink = false)
    {
        if (!GetFileInformationByHandle(f.SafeFileHandle, out var x))
            throw new IOException("无法确认文件身份，未开始写入。");
        if (x.Links != (withSafetyLink ? 2 : 1))
            throw new IOException("文件有多个硬链接，已停止保存，避免同时修改其他文件。");
        return $"{x.Volume:X8}-{x.High:X8}{x.Low:X8}-{x.CreationHigh:X8}{x.CreationLow:X8}";
    }
    internal static string RecordPath(string path)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        return Path.Combine(AppContext.BaseDirectory, "Recovery", hash + ".undo");
    }
    public static bool Interrupted(string path) => File.Exists(RecordPath(path));
    internal static byte[] Get(FileStream f, long pos, int count)
    {
        f.Position = pos;
        var bytes = new byte[count];
        f.ReadExactly(bytes);
        return bytes;
    }
    internal static void Write(FileStream f, long pos, ReadOnlySpan<byte> bytes)
    {
        f.Position = pos;
        f.Write(bytes);
    }
    internal static void Verify(FileStream f, long pos, byte[] expected)
    {
        if (!Get(f, pos, expected.Length).AsSpan().SequenceEqual(expected))
            throw new IOException("封面数据校验失败。");
    }
    internal static FileStream Locked(string path, VideoFormat expected, bool readOnly = false, bool shareReaders = false)
    {
        var file = OpenGuarded(path, readOnly || expected == VideoFormat.Ts, shareReaders && expected == VideoFormat.Mp4);
        try
        {
            if (Detect(file) != expected)
                throw new InvalidDataException("视频封装已改变，请重新打开文件。");
            return file;
        }
        catch { file.Dispose(); throw; }
    }
    internal static FileStream LockedForRecovery(string path) => OpenGuarded(path, false, false);
    static FileStream OpenGuarded(string path, bool readOnly, bool shareReaders)
    {
        var flags = File.GetAttributes(path);
        if ((flags & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Encrypted)) != 0)
            throw new IOException("请选择可直接写入的本地视频文件。");
        if (Path.GetFileName(path).Contains(':'))
            throw new InvalidDataException("请选择普通的本地视频文件。");
        try
        {
            if (readOnly && shareReaders)
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (readOnly)
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 65536, FileOptions.SequentialScan);
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.RandomAccess);
        }
        catch (IOException ex) when ((ex.HResult & 65535) == 32 || (ex.HResult & 65535) == 33)
        {
            throw new IOException("视频正被其他程序占用。请先关闭播放或预览窗口，再保存封面。", ex);
        }
    }
}
