using System.IO;
using System.Security.Cryptography;
using System.Text;
using static FrameCover.VideoFile;
using Region = FrameCover.Matroska.Range;
namespace FrameCover;

internal static class Mkv
{
    internal const int Magic = 0x31564B4D;
    const int MaxRecord = 2 * Matroska.AttachmentLimit + Matroska.ImageLimit + 2 * 1024 * 1024;
    static IOException InvalidRecord() => new("恢复记录与 MKV 文件不匹配。请保留视频和恢复记录。");
    internal static bool HasCover(string path)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new Matroska(file).Picture != null;
    }

    sealed record Journal(long Length, Region[] Original, byte[]? Jpeg)
    {
        public void Persist(string name, string id)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(name)!);
            string stage = name + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    using var w = new BinaryWriter(file, Encoding.UTF8, true);
                    w.Write(Magic);
                    w.Write(id);
                    w.Write(Length);
                    w.Write(Original.Length);
                    foreach (var r in Original)
                    {
                        w.Write(r.Pos);
                        w.Write(r.Bytes.Length);
                        w.Write(r.Bytes);
                    }
                    w.Write(Jpeg?.Length ?? 0);
                    if (Jpeg != null) w.Write(Jpeg);
                    w.Flush();
                    if (file.Length + 32 > MaxRecord) throw InvalidRecord();
                    file.Position = 0;
                    file.Write(SHA256.HashData(file));
                    file.Flush(true);
                }
                File.Move(stage, name, overwrite: false);
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
        public static Journal Read(string name, FileStream file)
        {
            using var input = File.OpenRead(name);
            if (input.Length is < 64 or > MaxRecord) throw InvalidRecord();
            byte[] record = Get(input, 0, (int)input.Length);
            int end = record.Length - 32;
            if (!SHA256.HashData(record.AsSpan(0, end)).AsSpan().SequenceEqual(record.AsSpan(end))) throw InvalidRecord();
            using var r = new BinaryReader(new MemoryStream(record, 0, end, false));
            if (r.ReadInt32() != Magic || r.ReadString() != Identity(file)) throw InvalidRecord();
            long length = r.ReadInt64();
            int count = r.ReadInt32();
            if (length < 1 || file.Length < length || count is < 1 or > 4) throw InvalidRecord();
            byte[] Blob(int max)
            {
                int n = r.ReadInt32();
                if (n < 0 || n > max || n > end - r.BaseStream.Position) throw InvalidRecord();
                return r.ReadBytes(n);
            }
            Region[] original = new Region[count];
            for (int i = 0; i < count; i++)
            {
                long pos = r.ReadInt64();
                var data = Blob(Matroska.AttachmentLimit);
                if (pos < 0 || pos > length - data.Length) throw InvalidRecord();
                original[i] = new(pos, data);
            }
            var jpeg = Blob(Matroska.ImageLimit);
            if (r.BaseStream.Position != end) throw InvalidRecord();
            return new(length, original, jpeg.Length == 0 ? null : jpeg);
        }
        public void Restore(FileStream file)
        {
            // Recreate the write plan from a virtual view of the original file.
            // Reject changed offsets, unexpected trailing data and unrelated edits.
            var plan = new Matroska(file, Length, Original).Plan(Jpeg);
            if (plan.Length != Original.Length || file.Length < Length ||
                file.Length > Math.Max(Length, plan.Max(p => checked(p.Pos + p.Bytes.Length)))) throw InvalidRecord();
            for (int i = 0; i < plan.Length; i++)
            {
                var old = Original[i];
                var edit = plan[i];
                if (old.Pos != edit.Pos || old.Bytes.Length != Math.Min(edit.Bytes.Length, Length - old.Pos))
                    throw InvalidRecord();
                byte[] current = Get(file, edit.Pos, (int)Math.Min(edit.Bytes.Length, file.Length - edit.Pos));
                for (int j = 0; j < current.Length; j++)
                    if (current[j] != edit.Bytes[j] && (j >= old.Bytes.Length || current[j] != old.Bytes[j]))
                        throw InvalidRecord();
            }
            foreach (var r in Original)
                if (r.Bytes.Length > 0) Write(file, r.Pos, r.Bytes);
            if (file.Length != Length) file.SetLength(Length);
            file.Flush(true);
            foreach (var r in Original) Verify(file, r.Pos, r.Bytes);
            _ = new Matroska(file);
        }
    }

    internal static void Recover(string path)
    {
        string name = RecordPath(path);
        using (var file = LockedForRecovery(path))
        {
            Journal.Read(name, file).Restore(file);
            File.Delete(name);
        }
        Refresh(path);
    }

    internal static void Save(string path, Stamp before, byte[]? jpeg, Action<double>? progress = null, string? expectedId = null)
    {
        string name = RecordPath(path);
        using (var file = Locked(path, VideoFormat.Mkv))
        {
            if (File.Exists(name)) throw new IOException("检测到中断的保存，请重新打开此文件。");
            string id = Identity(file);
            if ((expectedId != null && expectedId != id) || file.Length != before.Length ||
                File.GetLastWriteTimeUtc(file.SafeFileHandle) != before.Changed)
                throw new IOException("文件已被其他程序更改，请重新打开。");
            var layout = new Matroska(file);
            if (jpeg == null && layout.Picture == null) return;
            var plan = layout.Plan(jpeg);
            var original = plan.Select(r => new Region(r.Pos,
                Get(file, r.Pos, (int)Math.Min(r.Bytes.Length, file.Length - r.Pos)))).ToArray();
            long finalLength = Math.Max(file.Length, plan.Max(r => checked(r.Pos + r.Bytes.Length)));
            var log = new Journal(file.Length, original, jpeg);
            log.Persist(name, id);
            try
            {
                progress?.Invoke(.35);
                for (int i = 0; i < plan.Length; i++)
                {
                    Write(file, plan[i].Pos, plan[i].Bytes);
                    file.Flush(true);
                    progress?.Invoke(.35 + .43 * (i + 1) / plan.Length);
                }
                foreach (var r in plan) Verify(file, r.Pos, r.Bytes);
                if (file.Length != finalLength || Identity(file) != id ||
                    !new Matroska(file).Picture.AsSpan().SequenceEqual(jpeg))
                    throw new IOException("MKV 封面校验失败。");
                progress?.Invoke(.98);
                File.Delete(name);
            }
            catch (Exception problem)
            {
                try { log.Restore(file); File.Delete(name); }
                catch (Exception failed)
                {
                    throw new IOException("写入已中断，请保留恢复记录并重新打开此 MKV。\n" + failed.Message, problem);
                }
                throw new IOException("未能保存，原 MKV 已恢复。\n" + problem.Message, problem);
            }
        }
        Refresh(path);
    }
}
