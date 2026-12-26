using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using static FrameCover.VideoFile;
namespace FrameCover;

record Stamp(long Length, DateTime Changed)
{
    public static Stamp Read(string path)
    {
        var f = new FileInfo(path);
        return new(f.Length, f.LastWriteTimeUtc);
    }
}
static partial class Mp4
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
    static bool IsSupportedTrailer(Stream input, long position, int count)
    {
        input.Position = position;
        Span<byte> bytes = stackalloc byte[count];
        input.ReadExactly(bytes);
        return IsSupportedTrailer(bytes);
    }
    static bool IsSupportedTrailer(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > MaxTrailer) return false;
        // Four fixed-width ASCII rows. Never decode, trim or normalize the bytes.
        if (bytes.Length == 24 && bytes[0] is >= (byte)'0' and <= (byte)'9')
        {
            for (int row = 0; row < bytes.Length; row += 6)
                if (bytes[row + 5] != (byte)'\n' ||
                    bytes.Slice(row, 5).ContainsAnyExceptInRange((byte)'0', (byte)'9'))
                    return false;
            return true;
        }
        // Accept each form independently. Mixing NUL and whitespace is ambiguous.
        if (bytes[0] == 0)
            return !bytes.ContainsAnyExcept((byte)0);
        foreach (byte value in bytes)
            if (value is not (0x20 or 0x09 or 0x0D or 0x0A))
                return false;
        return true;
    }
    static List<Box> Boxes(Stream input, long from, long to, bool topLevel = false) =>
        Scan(input, from, to, topLevel).ToList();

    // Only accept ftyp at a box boundary. The full parse is still mandatory
    // before editing, even when the first box already identifies the format.
    internal static bool HasFileType(FileStream file)
    {
        try
        {
            foreach (var box in Scan(file, 0, file.Length, true))
                if (box.Id == "ftyp") return box.Size >= box.Header + 8;
        }
        catch (InvalidDataException) { }
        return false;
    }
    static IEnumerable<Box> Scan(Stream input, long from, long to, bool topLevel)
    {
        int count = 0;
        var head = new byte[16];
        while (from < to)
        {
            if (count > 100000)
                throw Bad();
            if (topLevel && count > 0 && to - from <= MaxTrailer
                && IsSupportedTrailer(input, from, (int)(to - from)))
                yield break;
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
            yield return new(from, size, Encoding.ASCII.GetString(head, 4, 4), h);
            count++;
            from += size;
        }
        if (from != to)
            throw Bad();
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
    static byte[] Rewrite(byte[] b, byte[]? jpeg, out bool exists, bool inspectFragments = false, byte[]? importMdta = null)
    {
        var mdta = Metadata(b);
        if (importMdta != null && (mdta.Raw != null || mdta.MovieMeta)) throw Bad();
        // Keep indexed keys and values together. Give the original mdta box
        // its own movie-level slot and reserve udta/meta for iTunes artwork.
        byte[]? movieMetadata = mdta.Nested ? mdta.Raw : importMdta;
        bool found = false;
        byte[] Visit(Box? parent, int level)
        {
            string[] names = { "moov", "udta", "meta", "ilst", "covr" };
            string target = names[level + 1];
            List<Box> items = parent == null ? [] : Children(b, parent.Value);
            // An unbounded child would swallow newly appended sibling boxes.
            if (items.Any(c => U32(b, c.At) == 0))
                throw Bad();
            if (items.Count(c => c.Id == target) > 1 || items.Any(c => c.Id == "cmov" ||
                (c.Id == "mvex" && !(inspectFragments && level == 0))))
                throw Bad();
            var match = items.FindIndex(c => c.Id == target);
            if (level == 1 && mdta.Nested)
            {
                items.RemoveAt(match);
                match = -1;
            }
            if (level == 2)
            {
                var handler = Unique(items, "hdlr");
                if (handler.Size > 0 && (handler.Count < handler.Header + 12 || Encoding.ASCII.GetString(b, handler.Start + 8, 4) != "mdir"))
                    throw Bad();
                // FFmpeg and Icaros skip ilst if they encounter it before hdlr.
                // Move the original mdir box intact, only when writing artwork.
                if (jpeg != null && match >= 0 && handler.Size > 0 && handler.Pos > items[match].Pos)
                {
                    items.Remove(handler);
                    items.Insert(match, handler);
                    match++; // ilst moved one slot to the right
                }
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
            if (level == 0 && movieMetadata != null)
                parts.Add(movieMetadata);
            return Pack(names[level], parts.ToArray());
        }
        var root = Boxes(new MemoryStream(b, false), 0, b.Length).Single();
        var edited = Visit(root, 0);
        exists = found;
        return edited;
    }
    // This check only enables the separate remux path. Read/Save still refuse
    // every fragmented layout for in-place updates.
    internal static bool IsFragmented(FileStream f) => IsFragmented(f, Boxes(f, 0, f.Length, topLevel: true));
    static bool IsFragmented(FileStream f, List<Box> boxes)
    {
        if (!boxes.Any(b => b.Id == "moof")) return false;
        if (boxes.Count(b => b.Id == "moov") != 1 || boxes.Count(b => b.Id == "ftyp") != 1 ||
            boxes.Any(b => b.Id is "meta" or "pssh" or "uuid")) throw Bad();
        var movie = boxes.Single(b => b.Id == "moov");
        if (movie.Size > Limit || movie.Pos > boxes.First(b => b.Id == "moof").Pos) throw Bad();
        byte[] meta = Get(f, movie.Pos, movie.Count);
        var root = Boxes(new MemoryStream(meta, false), 0, meta.Length).Single();
        var children = Children(meta, root);
        if (children.Count(b => b.Id == "mvex") != 1 || !children.Any(b => b.Id == "trak") ||
            children.Any(b => b.Id is "pssh" or "uuid") ||
            (children.Any(b => b.Id == "meta") && Metadata(meta).Raw == null)) throw Bad();
        Rewrite(meta, null, out _, inspectFragments: true);
        bool needsMedia = false;
        foreach (var box in boxes)
        {
            if (box.Id == "mdat") needsMedia = false;
            if (box.Id != "moof") continue;
            if (needsMedia || box.Size > Limit) throw Bad();
            needsMedia = true;
            var fields = Boxes(f, box.Pos + box.Header, box.End);
            if (fields.Count(b => b.Id == "mfhd") != 1 || !fields.Any(b => b.Id == "traf")) throw Bad();
            foreach (var traf in fields.Where(b => b.Id == "traf"))
            {
                var parts = Boxes(f, traf.Pos + traf.Header, traf.End);
                if (parts.Count(b => b.Id == "tfhd") != 1 || !parts.Any(b => b.Id == "trun") ||
                    parts.Any(b => b.Id is "senc" or "saiz" or "saio" or "uuid")) throw Bad();
            }
        }
        if (needsMedia) throw Bad();
        return true;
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
        return (boxes, m, Get(f, m.Pos, m.Count), ReadTrailer(f, boxes));
    }
    static byte[] ReadTrailer(FileStream f, List<Box> boxes)
    {
        long end = boxes[^1].End;
        if (end == f.Length) return [];
        if (end > f.Length || f.Length - end > MaxTrailer) throw Bad();
        var bytes = Get(f, end, (int)(f.Length - end));
        if (!IsSupportedTrailer(bytes)) throw Bad();
        return bytes;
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
    internal static bool HasExactCover(string path, byte[] jpeg)
    {
        using var f = File.OpenRead(path);
        var info = Read(f);
        var expected = Rewrite(info.meta, jpeg, out bool found);
        return found && info.meta.AsSpan().SequenceEqual(expected);
    }
    public static bool HasCover(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var info = Read(f);
        Rewrite(info.meta, null, out var exists);
        return exists;
    }
    // The audio and video chunks always stay at the same offsets. Only the movie
    // box and (if necessary) adjacent free space or a new tail can be changed.
    const int Limit = 128 * 1024 * 1024;
    const int PadLimit = 4 * 1024 * 1024;
    // Moving an index over a trailer touches two disjoint ranges. Keep the
    // original record format unless the second range is needed.
    internal const int SingleRange = 0x31434652, WithSuffix = 0x32434652;
    sealed record Undo(string Id, long Length, long Position, long PlannedLength, byte[] Original, byte[] Suffix)
    {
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
            if (!original.AsSpan(4, 4).SequenceEqual("moov"u8) || (suffix.Length > 0 && !IsSupportedTrailer(suffix)))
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
    public static void Recover(string path)
    {
        string name = RecordPath(path);
        using (var f = LockedForRecovery(path))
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
    public static bool Save(string path, Stamp before, byte[]? jpeg, Action<double>? progress = null, string? expectedId = null)
        => SaveCore(path, before, jpeg, progress, expectedId, null);

    internal static void SaveRemuxed(string path, byte[] jpeg, RemuxInput source)
        => SaveCore(path, Stamp.Read(path), jpeg, null, null, source.Mdta, source.Trailer);

    static bool SaveCore(string path, Stamp before, byte[]? jpeg, Action<double>? progress, string? expectedId, byte[]? importMdta, byte[]? importTrailer = null)
    {
        string name = RecordPath(path);
        bool moved;
        using (var f = Locked(path, VideoFormat.Mp4))
        {
            if (File.Exists(name))
                throw new IOException("检测到上次中断的保存记录，请重新打开此文件。");
            string id = Identity(f);
            if ((expectedId != null && id != expectedId) || f.Length != before.Length || File.GetLastWriteTimeUtc(f.SafeFileHandle) != before.Changed)
                throw new IOException("文件已被其他程序更改，请重新打开。");
            var (top, m, old, trailer) = Read(f);
            var originalMdta = importMdta ?? Metadata(old).Raw;
            var edited = Rewrite(old, jpeg, out bool found, importMdta: importMdta);
            if (jpeg == null && !found)
                throw new IOException("当前视频没有内嵌封面。");
            if (edited.Length > Limit)
            {
                if (jpeg != null && originalMdta != null && importMdta == null) throw new MdtaRemuxRequired();
                throw Bad();
            }
            progress?.Invoke(.15);
            long contentEnd = f.Length - trailer.Length;
            bool tail = m.End == contentEnd;
            // FFmpeg creates a new temporary MP4 with an index at EOF. Import
            // the source suffix only there, never as space in the original file.
            if (importTrailer is { Length: > 0 } &&
                (!tail || trailer.Length != 0 || !IsSupportedTrailer(importTrailer))) throw Bad();
            var outputTrailer = importTrailer is { Length: > 0 } ? importTrailer : trailer;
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
                {
                    if (jpeg != null && originalMdta != null && top[^1].Id == "mdat" && importMdta == null)
                        throw new MdtaRemuxRequired();
                    throw new IOException("末尾的数据块没有明确长度，无法快速保存。原文件未改动。");
                }
            }
            long end = tail ? checked(m.Pos + edited.Length + outputTrailer.Length) : moved ? checked(f.Length + edited.Length) : f.Length;
            var original = room == old.Length ? old : Get(f, m.Pos, (int)room);
            var undo = new Undo(id, f.Length, m.Pos, end, original, moved ? trailer : []);
            // Refuse a layout that might touch any media data.
            if (top.Any(b => b.Id == "mdat" && b.Pos < m.Pos + room && b.End > m.Pos))
                throw Bad();
            byte[] output = (tail || moved) && outputTrailer.Length > 0 ? Join(edited, outputTrailer) : edited;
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
                  || !check.trailer.AsSpan().SequenceEqual(outputTrailer)
                  || !check.all.Where(x => x.Id == "mdat").SequenceEqual(top.Where(x => x.Id == "mdat")))
                    throw new IOException("文件索引校验失败。");
                if (originalMdta != null && (!originalMdta.AsSpan().SequenceEqual(Metadata(check.meta).Raw) ||
                    !Rewrite(check.meta, jpeg, out bool has).AsSpan().SequenceEqual(check.meta) || has != (jpeg != null)))
                    throw new IOException("原有 mdta 元数据或封面校验失败。");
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


