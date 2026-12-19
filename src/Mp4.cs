using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace FrameCover;

record Stamp(long Length, DateTime Changed)
{
    public static Stamp Read(string path)
    {
        var f = new FileInfo(path);
        return new(f.Length, f.LastWriteTimeUtc);
    }
}
static class Mp4
{
    record struct Box(long Pos, long Size, string Id, int Header)
    {
        public long End => checked(Pos + Size);
        public int At => checked((int)Pos);
        public int Start => checked((int)Pos + Header);
        public int Count => checked((int)Size);
    }
    static InvalidDataException Bad() => new("这个 MP4 的结构暂不支持安全改写，原文件已保留。");
    static uint U32(byte[] a, int at) => BinaryPrimitives.ReadUInt32BigEndian(a.AsSpan(at));
    static void Put(byte[] a, int at, uint v) => BinaryPrimitives.WriteUInt32BigEndian(a.AsSpan(at), v);
    // Only inspect bytes remaining at a parsed top-level boundary. A box with
    // size zero consumes the rest of the file, including any apparent padding.
    const int MaxTrailer = 4096;
    static bool IsPaddingTrailer(Stream input, long position, int count)
    {
        input.Position = position;
        Span<byte> bytes = stackalloc byte[count];
        input.ReadExactly(bytes);
        return IsPadding(bytes);
    }
    static bool IsPadding(ReadOnlySpan<byte> bytes)
    {
        // Accept each form independently. Mixing NUL and whitespace is ambiguous.
        if (bytes[0] == 0)
            return !bytes.ContainsAnyExcept((byte)0);
        foreach (byte value in bytes)
            if (value is not (0x20 or 0x09 or 0x0D or 0x0A))
                return false;
        return true;
    }
    static List<Box> Boxes(Stream input, long from, long to, bool topLevel = false)
    {
        List<Box> list = [];
        var head = new byte[16];
        while (from < to)
        {
            if (list.Count > 100000)
                throw Bad();
            if (topLevel && list.Count > 0 && to - from <= MaxTrailer
                && IsPaddingTrailer(input, from, (int)(to - from)))
                return list;
            if (to - from < 8)
                throw Bad();
            input.Position = from;
            input.ReadExactly(head, 0, 8);
            long size = U32(head, 0);
            int h = 8;
            if (size == 1)
            {
                if (to - from < 16)
                    throw Bad();
                input.ReadExactly(head, 8, 8);
                size = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8));
                h = 16;
            }
            else if (size == 0)
            {
                // A zero size normally extends a box to EOF. Reject invalid types
                // so long or mixed zero runs cannot bypass the bounded trailer check.
                if (topLevel)
                {
                    var type = head.AsSpan(4, 4);
                    if (type.ContainsAnyExceptInRange((byte)0x20, (byte)0x7E) || !type.ContainsAnyExcept((byte)0x20))
                        throw Bad();
                }
                size = to - from;
            }
            if (size < h || size > to - from)
                throw Bad();
            list.Add(new(from, size, Encoding.ASCII.GetString(head, 4, 4), h));
            from += size;
        }
        if (from != to)
            throw Bad();
        return list;
    }
    static List<Box> Children(byte[] b, Box parent) => Boxes(new MemoryStream(b, false), parent.Start + (parent.Id == "meta" ? 4 : 0), parent.End);
    static byte[] Join(params byte[][] blocks)
    {
        var result = new byte[blocks.Sum(x => x.Length)];
        int off = 0;
        foreach (var x in blocks)
        {
            x.CopyTo(result, off);
            off += x.Length;
        }
        return result;
    }
    static byte[] Pack(string type, params byte[][] content)
    {
        var raw = Join(new byte[8], Join(content));
        Put(raw, 0, (uint)raw.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(raw, 4);
        return raw;
    }
    static byte[] Raw(byte[] b, Box x) => b.AsSpan(x.At, x.Count).ToArray();
    static byte[] Rewrite(byte[] b, byte[]? jpeg, out bool exists)
    {
        bool found = false;
        byte[] Visit(Box? parent, int level)
        {
            string[] names = { "moov", "udta", "meta", "ilst", "covr" };
            string target = names[level + 1];
            List<Box> items = parent == null ? [] : Children(b, parent.Value);
            // An unbounded child would swallow newly appended sibling boxes.
            if (items.Any(c => U32(b, c.At) == 0))
                throw Bad();
            if (items.Count(c => c.Id == target) > 1 || items.Any(c => c.Id is "cmov" or "mvex"))
                throw Bad();
            var match = items.FindIndex(c => c.Id == target);
            if (level == 2)
            {
                var handler = items.FirstOrDefault(c => c.Id == "hdlr");
                if (handler.Size > 0 && (handler.Count < handler.Header + 12 || Encoding.ASCII.GetString(b, handler.Start + 8, 4) != "mdir"))
                    throw Bad();
            }
            byte[]? child;
            if (level == 3)
            {
                found = match >= 0;
                child = jpeg == null ? null : Pack("covr", Pack("data", [0, 0, 0, 13, 0, 0, 0, 0], jpeg));
            }
            else
                child = Visit(match < 0 ? null : items[match], level + 1);
            var parts = new List<byte[]>();
            if (level == 2)
            {
                parts.Add(parent != null ? b.AsSpan(parent.Value.Start, 4).ToArray() : new byte[4]);
                if (!items.Any(c => c.Id == "hdlr"))
                    parts.Add(Pack("hdlr", new byte[8], Encoding.ASCII.GetBytes("mdirappl"), new byte[9]));
            }
            foreach (var item in items)
            {
                if (item.Id == target)
                {
                    if (child != null)
                        parts.Add(child);
                }
                else
                    parts.Add(Raw(b, item));
            }
            if (match < 0 && child != null)
                parts.Add(child);
            return Pack(names[level], parts.ToArray());
        }
        var root = Boxes(new MemoryStream(b, false), 0, b.Length).Single();
        var edited = Visit(root, 0);
        exists = found;
        return edited;
    }
    static (List<Box> all, Box movie, byte[] meta, byte[] trailer) Read(FileStream f)
    {
        long length = f.Length;
        var boxes = Boxes(f, 0, length, topLevel: true);
        if (boxes.Count(c => c.Id == "moov") != 1 || !boxes.Any(c => c.Id == "mdat") || !boxes.Any(c => c.Id == "ftyp")
          || boxes.Any(c => c.Id is "moof" or "mfra" or "sidx" or "ssix" or "meta"))
            throw Bad();
        var m = boxes.Single(c => c.Id == "moov");
        if (m.Size > Limit)
            throw Bad();
        long end = boxes[^1].End;
        byte[] trailer = end == length ? [] : Get(f, end, checked((int)(length - end)));
        return (boxes, m, Get(f, m.Pos, m.Count), trailer);
    }
    // Build a time map from MP4 sample timestamps. Use presentation order for B-frames.
    // Unusual edit lists and multiple video streams use the decoder's own step fallback.
    internal static Func<double, int, double>? FrameMap(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var b = Read(f).meta;
            var root = Boxes(new MemoryStream(b, false), 0, b.Length).Single();
            Box One(Box p, string type) => Children(b, p).Single(x => x.Id == type);
            var track = Children(b, root).Where(x => x.Id == "trak").Single(t =>
            {
                var hand = One(One(t, "mdia"), "hdlr");
                return b.AsSpan(hand.Start + 8, 4).SequenceEqual("vide"u8);
            });
            var ed = Children(b, track).FirstOrDefault(x => x.Id == "edts");
            if (ed.Size > 0 && U32(b, One(ed, "elst").Start + 4) != 1)
                return null;
            var media = One(track, "mdia");
            var md = One(media, "mdhd");
            double scale = U32(b, md.Start + (b[md.Start] == 1 ? 20 : 12));
            if (scale <= 0)
                return null;
            var table = One(One(media, "minf"), "stbl");
            var timing = One(table, "stts");
            var ctts = Children(b, table).FirstOrDefault(x => x.Id == "ctts");
            int Entries(Box x)
            {
                int n = checked((int)U32(b, x.Start + 4));
                if (n <= 0 || x.Start + 8L + 8L * n > x.End)
                    throw Bad();
                return n;
            }
            int count = Entries(timing);
            if (count == 1)
            {
                int samples = checked((int)U32(b, timing.Start + 8));
                double dt = U32(b, timing.Start + 12) / scale;
                if (samples < 1 || dt <= 0)
                    return null;
                return (time, frames) => Math.Clamp(Math.Round(time / dt) + frames, 0, samples - 1) * dt;
            }
            long size = 0;
            for (int i = 0; i < count; i++)
                size += U32(b, timing.Start + 8 + i * 8);
            if (size < 1 || size > 4000000)
                return null;
            var pts = new long[size];
            long time = 0;
            int k = 0;
            for (int i = 0; i < count; i++)
            {
                int at = timing.Start + 8 + i * 8;
                long delta = U32(b, at + 4);
                int n = (int)U32(b, at);
                for (int j = 0; j < n; j++)
                {
                    pts[k++] = time;
                    time += delta;
                }
            }
            if (ctts.Size > 0)
            {
                int entries = Entries(ctts);
                k = 0;
                for (int i = 0; i < entries; i++)
                {
                    int at = ctts.Start + 8 + 8 * i;
                    int n = checked((int)U32(b, at));
                    long delta = U32(b, at + 4);
                    if (b[ctts.Start] == 1)
                        delta = unchecked((int)delta);
                    if (n > pts.Length - k)
                        return null;
                    for (int j = 0; j < n; j++)
                        pts[k++] += delta;
                }
                if (k != pts.Length)
                    return null;
                Array.Sort(pts);
            }
            // mpv exposes co-timed samples as one display position.
            int used = 1;
            for (int i = 1; i < pts.Length; i++)
                if (pts[i] != pts[used - 1])
                    pts[used++] = pts[i];
            return (seconds, frames) =>
            {
                long target = pts[0] + (long)Math.Round(seconds * scale);
                int idx = Array.BinarySearch(pts, 0, used, target);
                if (idx < 0)
                {
                    idx = Math.Clamp(~idx, 0, used - 1);
                    if (idx > 0 && Math.Abs(pts[idx - 1] - target) < Math.Abs(pts[idx] - target))
                        idx--;
                }
                return (pts[Math.Clamp(idx + frames, 0, used - 1)] - pts[0]) / scale;
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or OverflowException or IndexOutOfRangeException or InvalidDataException) { return null; }
    }
    public static bool HasCover(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var info = Read(f);
        Rewrite(info.meta, null, out var exists);
        return exists;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int eventId, int flags, string file, IntPtr unused);
    public static void Refresh(string path)
    {
        SHChangeNotify(0x2000, 0x2005, path, IntPtr.Zero);
    }
    // The audio and video chunks always stay at the same offsets. Only the movie
    // box and (if necessary) adjacent free space or a new tail can be changed.
    const int Limit = 128 * 1024 * 1024;
    const int PadLimit = 4 * 1024 * 1024;
    [StructLayout(LayoutKind.Sequential)]
    struct HandleInfo
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, High, Low;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out HandleInfo info);
    static string Identity(FileStream f)
    {
        if (!GetFileInformationByHandle(f.SafeFileHandle, out var x))
            throw new IOException("无法确认文件身份，未开始写入。");
        if (x.Links > 1)
            throw new IOException("文件有多个硬链接，已停止保存，避免同时修改其他文件。");
        return $"{x.Volume:X8}-{x.High:X8}{x.Low:X8}-{x.CreationHigh:X8}{x.CreationLow:X8}";
    }
    static string RecordPath(string path)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        return Path.Combine(AppContext.BaseDirectory, "Recovery", hash + ".undo");
    }
    public static bool Interrupted(string path) => File.Exists(RecordPath(path));
    static byte[] Get(FileStream f, long pos, int count)
    {
        f.Position = pos;
        var bytes = new byte[count];
        f.ReadExactly(bytes);
        return bytes;
    }
    static void Write(FileStream f, long pos, ReadOnlySpan<byte> bytes)
    {
        f.Position = pos;
        f.Write(bytes);
    }
    static void Verify(FileStream f, long pos, byte[] expected)
    {
        if (!Get(f, pos, expected.Length).AsSpan().SequenceEqual(expected))
            throw new IOException("封面数据校验失败。");
    }
    // Moving an index over a trailer touches two disjoint ranges. Keep the
    // original record format unless the second range is needed.
    sealed record Undo(string Id, long Length, long Position, long PlannedLength, byte[] Original, byte[] Suffix)
    {
        const int SingleRange = 0x31434652;
        const int WithSuffix = 0x32434652;
        public void Persist(string name)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(name)!);
            string staging = name + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using (var dest = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    using var w = new BinaryWriter(dest, Encoding.UTF8, true);
                    w.Write(Suffix.Length == 0 ? SingleRange : WithSuffix);
                    w.Write(Id);
                    w.Write(Length);
                    w.Write(Position);
                    w.Write(PlannedLength);
                    w.Write(Original.Length);
                    w.Write(Original);
                    w.Write(Suffix);
                    w.Flush();
                    dest.Position = 0;
                    byte[] hash = SHA256.HashData(dest);
                    dest.Write(hash);
                    dest.Flush(true);
                }
                File.Move(staging, name);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }
        public static Undo Load(string name, FileStream f)
        {
            var failure = new IOException("恢复记录与文件不匹配，已停止操作。请保留原文件与恢复记录。");
            if (new FileInfo(name).Length > Limit + PadLimit + 1024)
                throw failure;
            byte[] data = File.ReadAllBytes(name);
            if (data.Length < 70 || !SHA256.HashData(data.AsSpan(0, data.Length - 32)).AsSpan().SequenceEqual(data.AsSpan(data.Length - 32)))
                throw failure;
            using var input = new BinaryReader(new MemoryStream(data, 0, data.Length - 32, false));
            int format = input.ReadInt32();
            if (format is not (SingleRange or WithSuffix))
                throw failure;
            string id = input.ReadString();
            long len = input.ReadInt64(), pos = input.ReadInt64(), end = input.ReadInt64();
            int n = input.ReadInt32();
            long extra = input.BaseStream.Length - input.BaseStream.Position - n;
            if (id != Identity(f) || n < 8 || n > Limit + PadLimit || len < n || pos < 0 || pos > len - n || end < pos + 8 || end > len + Limit
              || f.Length < Math.Min(len, end) || f.Length > Math.Max(len, end))
                throw failure;
            if (format == SingleRange ? extra != 0 :
                extra is < 1 or > MaxTrailer || n > Limit || pos + n > len - extra || end - len < 8)
                throw failure;
            var original = input.ReadBytes(n);
            var suffix = input.ReadBytes((int)extra);
            if (!original.AsSpan(4, 4).SequenceEqual("moov"u8) || (suffix.Length > 0 && !IsPadding(suffix)))
                throw failure;
            return new(id, len, pos, end, original, suffix);
        }
        public void Rollback(FileStream f)
        {
            Write(f, Position, Original);
            if (Suffix.Length > 0)
                Write(f, Length - Suffix.Length, Suffix);
            if (f.Length != Length)
                f.SetLength(Length);
            f.Flush(true);
            Verify(f, Position, Original);
            if (Suffix.Length > 0)
                Verify(f, Length - Suffix.Length, Suffix);
            var valid = Read(f);
            if (valid.movie.Pos != Position)
                throw new IOException("无法核对恢复后的索引。");
        }
    }
    static FileStream Locked(string path)
    {
        var flags = File.GetAttributes(path);
        if ((flags & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Encrypted)) != 0)
            throw new IOException("请选择可直接写入的本地 MP4 文件。");
        if (!Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw Bad();
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.RandomAccess);
        }
        catch (IOException ex) when ((ex.HResult & 65535) == 32 || (ex.HResult & 65535) == 33)
        {
            throw new IOException("视频正被其他程序占用。请先关闭播放或预览窗口，再保存封面。", ex);
        }
    }
    public static void Recover(string path)
    {
        string name = RecordPath(path);
        using (var f = Locked(path))
        {
            var undo = Undo.Load(name, f);
            undo.Rollback(f);
            File.Delete(name);
        }
        Refresh(path);
    }
    static void Patch(FileStream f, long pos, byte[] old, byte[] fresh)
    {
        // Large tracks often differ only in a few size fields and the cover at the end.
        const int block = 32768;
        for (int i = 8; i < fresh.Length; i += block)
        {
            int length = Math.Min(block, fresh.Length - i);
            var payload = fresh.AsSpan(i, length);
            if (i + length <= old.Length && payload.SequenceEqual(old.AsSpan(i, length)))
                continue;
            Write(f, pos + i, payload);
        }
        if (!fresh.AsSpan(0, 8).SequenceEqual(old.AsSpan(0, 8)))
            Write(f, pos, fresh.AsSpan(0, 8));
    }
    public static bool Save(string path, Stamp before, byte[]? jpeg, Action<double>? progress = null)
    {
        string name = RecordPath(path);
        bool moved;
        using (var f = Locked(path))
        {
            if (File.Exists(name))
                throw new IOException("检测到上次中断的保存记录，请重新打开此文件。");
            string id = Identity(f);
            if (f.Length != before.Length || File.GetLastWriteTimeUtc(f.SafeFileHandle) != before.Changed)
                throw new IOException("文件已被其他程序更改，请重新打开。");
            var (top, m, old, trailer) = Read(f);
            var edited = Rewrite(old, jpeg, out bool found);
            if (jpeg == null && !found)
                throw new IOException("当前视频没有内嵌封面。");
            if (edited.Length > Limit)
                throw Bad();
            progress?.Invoke(.15);
            long contentEnd = f.Length - trailer.Length;
            bool tail = m.End == contentEnd;
            // A distant trailer is never free space next to the index.
            long room = m.Size + (tail ? trailer.Length : 0);
            bool Fits() => room == edited.Length || room >= edited.Length + 8L;
            if (!tail && !Fits())
            {
                foreach (var b in top.SkipWhile(b => b.Pos <= m.Pos))
                {
                    if (b.Id != "free" || room + b.Size > m.Size + PadLimit)
                        break;
                    room += b.Size;
                    if (Fits())
                        break;
                }
            }
            moved = !tail && !Fits();
            if (moved)
            {
                room = m.Size;
                if (U32(Get(f, top[^1].Pos, 4), 0) == 0)
                    throw new IOException("末尾的数据块没有明确长度，无法快速保存。原文件未改动。");
            }
            long end = tail ? checked(m.Pos + edited.Length + trailer.Length) : moved ? checked(f.Length + edited.Length) : f.Length;
            var original = room == old.Length ? old : Get(f, m.Pos, (int)room);
            var undo = new Undo(id, f.Length, m.Pos, end, original, moved ? trailer : []);
            // Refuse a layout that might touch any media data.
            if (top.Any(b => b.Id == "mdat" && b.Pos < m.Pos + room && b.End > m.Pos))
                throw Bad();
            byte[] output = (tail || moved) && trailer.Length > 0 ? Join(edited, trailer) : edited;
            if (!tail && !moved && room > edited.Length)
                output = Join(edited, Pack("free", new byte[checked((int)(room - edited.Length - 8))]));
            undo.Persist(name);
            try
            {
                progress?.Invoke(.35);
                if (moved)
                {
                    // Prepare and flush the new index before retiring the old one.
                    Write(f, contentEnd, output);
                    f.Flush(true);
                    Verify(f, contentEnd, output);
                    progress?.Invoke(.58);
                    Write(f, m.Pos + 4, "free"u8);
                    if (found)
                    {
                        byte[] zeros = new byte[Math.Min(m.Count - m.Header, 65536)];
                        for (int i = m.Header; i < m.Count; i += zeros.Length)
                            Write(f, m.Pos + i, zeros.AsSpan(0, Math.Min(m.Count - i, zeros.Length)));
                    }
                }
                else
                {
                    Patch(f, m.Pos, original, output);
                    if (tail && f.Length != end)
                        f.SetLength(end);
                }
                f.Flush(true);
                progress?.Invoke(.78);
                var check = Read(f);
                if (f.Length != end || check.movie.Pos != (moved ? contentEnd : m.Pos) || !check.meta.AsSpan().SequenceEqual(edited)
                  || !check.trailer.AsSpan().SequenceEqual(trailer)
                  || !check.all.Where(x => x.Id == "mdat").SequenceEqual(top.Where(x => x.Id == "mdat")))
                    throw new IOException("文件索引校验失败。");
                progress?.Invoke(.98);
                File.Delete(name);
            }
            catch (Exception problem)
            {
                try
                {
                    undo.Rollback(f);
                    File.Delete(name);
                }
                catch (Exception rollback) { throw new IOException("写入已中断，已保留恢复记录。请重新打开此视频以恢复。\n" + rollback.Message, problem); }
                throw new IOException("未能保存，原封面和索引已恢复。\n" + problem.Message, problem);
            }
        }
        Refresh(path);
        return moved;
    }
}


