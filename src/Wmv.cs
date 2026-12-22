using System.IO;
using System.Security.Cryptography;
using System.Text;
using static FrameCover.VideoFile;
namespace FrameCover;

internal static class Wmv
{
    internal const int Magic = 0x31564D57;
    internal static bool HasCover(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return AsfHeader.Read(f).Picture != null;
    }
    static void CheckStamp(FileStream f, Stamp before)
    {
        if (f.Length != before.Length || File.GetLastWriteTimeUtc(f.SafeFileHandle) != before.Changed)
            throw new IOException("文件已被其他程序更改，请重新打开。");
    }
    static void Persist(string name, string id, long length, byte[] header)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(name)!);
        string staging = name + "." + Guid.NewGuid().ToString("N") + ".part";
        using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            using var w = new BinaryWriter(file, Encoding.UTF8, true);
            w.Write(Magic);
            w.Write(id);
            w.Write(length);
            w.Write(header);
            w.Flush();
            file.Position = 0;
            file.Write(SHA256.HashData(file));
            file.Flush(true);
        }
        try { File.Move(staging, name); }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }
    static void Restore(FileStream f, byte[] original)
    {
        // Validate the saved header against the untouched Data Object before writing.
        AsfHeader.Read(f, original);
        Write(f, 0, original);
        f.Flush(true);
        Verify(f, 0, original);
        AsfHeader.Read(f);
    }
    internal static void Recover(string path)
    {
        var name = RecordPath(path);
        using (var f = LockedForRecovery(path))
        {
            var bad = new IOException("恢复记录与 WMV 文件不匹配，请保留原文件和记录。");
            if (new FileInfo(name).Length is < 100 or > AsfHeader.Limit + 1024) throw bad;
            byte[] record = File.ReadAllBytes(name);
            int end = record.Length - 32;
            if (!SHA256.HashData(record.AsSpan(0, end)).AsSpan().SequenceEqual(record.AsSpan(end))) throw bad;
            using var r = new BinaryReader(new MemoryStream(record, 0, end, false));
            if (r.ReadInt32() != Magic || r.ReadString() != Identity(f) || r.ReadInt64() != f.Length) throw bad;
            Restore(f, record[(int)r.BaseStream.Position..end]);
            File.Delete(name);
        }
        Refresh(path);
    }
    static void Validate(FileStream f, byte[] header, byte[]? jpeg)
    {
        f.Flush(true);
        var read = AsfHeader.Read(f);
        if (!read.Bytes.AsSpan().SequenceEqual(header) || !read.Picture.AsSpan().SequenceEqual(jpeg))
            throw new IOException("WMV 封面校验失败。");
    }
    static void InPlace(FileStream f, string name, string id, byte[] original, byte[] edited, byte[]? jpeg, Action<double>? progress)
    {
        Persist(name, id, f.Length, original);
        try
        {
            progress?.Invoke(.35);
            Write(f, 0, edited);
            f.Flush(true);
            progress?.Invoke(.78);
            Validate(f, edited, jpeg);
            progress?.Invoke(.98);
            File.Delete(name);
        }
        catch (Exception problem)
        {
            try
            {
                Restore(f, original);
                File.Delete(name);
            }
            catch (Exception recovery)
            {
                throw new IOException("写入已中断，请重新打开此视频以恢复。\n" + recovery.Message, problem);
            }
            throw new IOException("未能保存，原 WMV 文件头已恢复。\n" + problem.Message, problem);
        }
    }
    // Header growth shifts all packets. Stage a complete file on the same volume
    // and compare its entire suffix with the source before replacing anything.
    static void Stage(FileStream source, FileStream dest, int offset, byte[] header, byte[]? jpeg, Action<double>? progress)
    {
        dest.Write(header);
        source.Position = offset;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] block = new byte[1024 * 1024];
        long size = source.Length - offset;
        byte[] expected = [];
        for (int pass = 0; pass < 2; pass++)
        {
            var input = pass == 0 ? source : dest;
            if (pass == 1)
            {
                Validate(dest, header, jpeg);
                dest.Position = header.Length;
            }
            for (long done = 0; done < size;)
            {
                int n = (int)Math.Min(block.Length, size - done);
                input.ReadExactly(block, 0, n);
                hash.AppendData(block, 0, n);
                if (pass == 0) dest.Write(block, 0, n);
                done += n;
                progress?.Invoke(.1 + .44 * (pass + (double)done / size));
            }
            if (pass == 0) expected = hash.GetHashAndReset();
            else if (!hash.GetHashAndReset().AsSpan().SequenceEqual(expected))
                throw new IOException("视频数据校验失败，原文件未改动。");
        }
    }
    // Return false only when the user declines the full-file operation.
    internal static bool Save(string path, Stamp before, byte[]? jpeg, Func<long, bool> confirmGrowth, Action<double>? progress = null, string? expectedId = null)
    {
        string name = RecordPath(path);
        string? temp = null;
        try
        {
            using (var f = Locked(path, VideoFormat.Wmv))
            {
                if (File.Exists(name)) throw new IOException("检测到中断的保存，请重新打开此文件。");
                string id = Identity(f);
                if (expectedId != null && id != expectedId) throw new IOException("文件已被替换，请重新打开。");
                CheckStamp(f, before);
                var old = AsfHeader.Read(f);
                var edited = old.Edit(jpeg);
                if (edited.Length == old.Bytes.Length)
                    InPlace(f, name, id, old.Bytes, edited, jpeg, progress);
                else
                {
                    long size = checked(f.Length + edited.Length - old.Bytes.Length);
                    if (!confirmGrowth(size)) return false;
                    string candidate = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
                        ".framecover-" + Guid.NewGuid().ToString("N") + ".part");
                    using var dest = new FileStream(candidate, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536);
                    temp = candidate;
                    Stage(f, dest, old.Bytes.Length, edited, jpeg, progress);
                    CheckStamp(f, before);
                    if (Identity(f) != id || File.Exists(name)) throw new IOException("文件状态已变化，请重新打开。");
                }
            }
            if (temp != null)
            {
                File.Replace(temp, path, null);
                temp = null;
            }
        }
        finally { if (temp != null && File.Exists(temp)) File.Delete(temp); }
        Refresh(path);
        return true;
    }
}
