using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace FrameCover;

static class VideoFile
{
    public static bool IsWmv(string path) => Path.GetExtension(path).Equals(".wmv", StringComparison.OrdinalIgnoreCase);
    public static bool IsTs(string path) => Path.GetExtension(path).Equals(".ts", StringComparison.OrdinalIgnoreCase);
    public static bool IsMkv(string path) => Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase);
    public static bool Supported(string path) => IsTs(path) || IsWmv(path) || IsMkv(path) || Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
    public static bool NeedsRemux(string path) => NeedsRemux(path, out _);
    public static bool NeedsRemux(string path, out bool mdtaFallback)
    {
        mdtaFallback = false;
        if (IsWmv(path) || IsMkv(path)) return false;
        if (!IsTs(path))
        {
            using var f = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var info = Mp4.InspectRemux(f);
            if (!info.Required) return false;
            mdtaFallback = !info.Fragmented;
        }
        Remux.CheckSource(path);
        return true;
    }
    public static bool HasCover(string path)
    {
        if (IsMkv(path)) return Mkv.HasCover(path);
        if (!IsTs(path)) return IsWmv(path) ? Wmv.HasCover(path) : Mp4.HasCover(path);
        Remux.CheckSource(path);
        return false;
    }
    public static void Recover(string path)
    {
        if (IsTs(path)) throw new IOException("TS 原文件不参与改写，请保留现有恢复记录。");
        if (IsMkv(path)) Mkv.Recover(path);
        else if (IsWmv(path)) Wmv.Recover(path);
        else Mp4.Recover(path);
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
    internal static FileStream Locked(string path, string extension, bool readOnly = false, bool shareReaders = false)
    {
        var flags = File.GetAttributes(path);
        if ((flags & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Encrypted)) != 0)
            throw new IOException("请选择可直接写入的本地视频文件。");
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("视频格式不匹配。");
        try
        {
            if (readOnly && shareReaders && extension == ".mp4")
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (IsTs(path) || readOnly)
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 65536, FileOptions.SequentialScan);
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.RandomAccess);
        }
        catch (IOException ex) when ((ex.HResult & 65535) == 32 || (ex.HResult & 65535) == 33)
        {
            throw new IOException("视频正被其他程序占用。请先关闭播放或预览窗口，再保存封面。", ex);
        }
    }
}
