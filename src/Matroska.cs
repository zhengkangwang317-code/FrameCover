using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using static FrameCover.VideoFile;

namespace FrameCover;

// All offsets are absolute except SeekPosition, which is relative to Segment data.
// Never move a Cluster or rewrite tracks, chapters, cues or tags.
internal sealed class Matroska
{
    internal const int AttachmentLimit = 64 * 1024 * 1024, ImageLimit = 8 * 1024 * 1024;
    const int IndexLimit = 1024 * 1024;
    const uint Ebml = 0x1A45DFA3, Segment = 0x18538067, SeekHead = 0x114D9B74,
        Info = 0x1549A966, Tracks = 0x1654AE6B, Cluster = 0x1F43B675, Attachments = 0x1941A469,
        Chapters = 0x1043A770, Tags = 0x1254C367, Cues = 0x1C53BB6B, Void = 0xEC, Crc = 0xBF,
        FileEntry = 0x61A7, FileName = 0x466E, Mime = 0x4660, FileData = 0x465C, Uid = 0x46AE;
    internal record Range(long Pos, byte[] Bytes);
    readonly record struct Element(uint Id, long Pos, long Start, long End)
    {
        public int Size => checked((int)(End - Pos));
        public int Length => checked((int)(End - Start));
    }
    readonly FileStream file;
    readonly long length;
    readonly Range[] overlay;
    readonly Element segment, index, attachment;
    readonly int indexRoom, attachmentRoom;
    readonly List<Element> top;
    readonly List<Element> indexed = [];
    readonly List<Element> others = [];
    readonly HashSet<ulong> ids = [];
    Element cover;
    ulong coverId;
    bool indexCrc, attachmentCrc;
    internal byte[]? Picture { get; private set; }

    internal static InvalidDataException Bad() => new("这个 MKV 的结构暂不支持安全改写。请检查附件、索引和文件完整性。");
    // During recovery parse the pre-edit view without changing a single byte.
    byte[] Bytes(long pos, int count)
    {
        if (pos < 0 || count < 0 || count > AttachmentLimit || pos > length - count) throw Bad();
        byte[] data = Get(file, pos, count);
        foreach (var saved in overlay)
        {
            long start = Math.Max(pos, saved.Pos), end = Math.Min(pos + count, saved.Pos + saved.Bytes.Length);
            if (end > start) Array.Copy(saved.Bytes, start - saved.Pos, data, start - pos, end - start);
        }
        return data;
    }
    byte[] Raw(Element e) => Bytes(e.Pos, e.Size);
    byte[] Value(Element e) => Bytes(e.Start, e.Length);
    static int Width(byte first, int max)
    {
        for (int i = 1; i <= max; i++) if ((first & (0x80 >> (i - 1))) != 0) return i;
        throw Bad();
    }
    static ulong Number(ReadOnlySpan<byte> value)
    {
        if (value.Length is < 1 or > 8) throw Bad();
        ulong n = 0;
        foreach (byte b in value) n = (n << 8) | b;
        return n;
    }
    Element Header(long at, long end)
    {
        if (end - at < 2) throw Bad();
        var b = Bytes(at, (int)Math.Min(12, end - at));
        int i = Width(b[0], 4);
        if (i >= b.Length) throw Bad();
        int s = Width(b[i], 8);
        if (i + s > b.Length) throw Bad();
        long mask = (1L << (7 * s)) - 1;
        long size = (long)(Number(b.AsSpan(i, s)) & (ulong)mask);
        long start = at + i + s;
        if (size == mask || size > end - start) throw Bad();
        return new((uint)Number(b.AsSpan(0, i)), at, start, start + size);
    }
    List<Element> Children(Element parent, int max = 10000, bool verifyCrc = true)
    {
        List<Element> result = [];
        for (long p = parent.Start; p < parent.End;)
        {
            if (result.Count >= max) throw Bad();
            var child = Header(p, parent.End);
            if (child.Id == Crc)
            {
                if (!verifyCrc || p != parent.Start || child.Length != 4 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(Value(child)) !=
                        Checksum(Bytes(child.End, checked((int)(parent.End - child.End))))) throw Bad();
            }
            result.Add(child);
            p = child.End;
        }
        return result;
    }
    static Element One(List<Element> items, uint id)
    {
        var found = items.Where(x => x.Id == id).Take(2).ToArray();
        return found.Length == 1 ? found[0] : throw Bad();
    }
    static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
    {
        uint n = (uint)i;
        for (int j = 0; j < 8; j++) n = (n >> 1) ^ ((n & 1) == 0 ? 0u : 0xedb88320u);
        return n;
    }).ToArray();
    static uint Checksum(byte[] data)
    {
        uint n = uint.MaxValue;
        foreach (byte b in data) n = Table[(n ^ b) & 255] ^ (n >> 8);
        return ~n;
    }
    int Room(Element e, int limit)
    {
        if (e.End - e.Pos > limit) throw Bad();
        long end = e.End;
        foreach (var next in top.Skip(top.IndexOf(e) + 1))
        {
            if (next.Id != Void || next.End - e.Pos > limit) break;
            end = next.End;
        }
        return checked((int)(end - e.Pos));
    }
    internal Matroska(FileStream f, long? oldLength = null, Range[]? original = null)
    {
        file = f;
        length = oldLength ?? f.Length;
        overlay = original ?? [];
        var header = Header(0, length);
        if (header.Id != Ebml || header.End > 4096) throw Bad();
        var fields = Children(header, 64);
        if (!Value(One(fields, 0x4282)).AsSpan().SequenceEqual("matroska"u8)) throw Bad();
        foreach (var field in fields)
        {
            if (field.Id == 0x42F7 && Number(Value(field)) > 1 ||
                field.Id == 0x4285 && Number(Value(field)) > 4 ||
                field.Id == 0x42F2 && Number(Value(field)) != 4 ||
                field.Id == 0x42F3 && Number(Value(field)) is < 1 or > 8) throw Bad();
        }
        segment = Header(header.End, length);
        if (segment.Id != Segment || segment.End != length) throw Bad();
        top = Children(segment, 500000, false);
        if (top.Count == 0 || top[0].Id != SeekHead ||
            top.Any(x => x.Id is not (SeekHead or Info or Tracks or Cluster or Cues or Chapters or Tags or Attachments or Void)) ||
            !top.Any(x => x.Id == Cluster && x.End > x.Start) || top.Count(x => x.Id == SeekHead) > 2 ||
            top.Count(x => x.Id == Attachments) > 1) throw Bad();
        One(top, Info);
        var tracks = One(top, Tracks);
        if (tracks.End - tracks.Pos > 16 * 1024 * 1024) throw Bad();
        var entries = Children(tracks).Where(t => t.Id == 0xAE).ToList();
        bool video = false;
        foreach (var entry in entries)
        {
            var props = Children(entry);
            if (Number(Value(One(props, 0x83))) == 1) video = true;
            foreach (var enc in props.Where(x => x.Id == 0x6D80))
                foreach (var item in Children(enc).Where(x => x.Id == 0x6240))
                    if (Children(item).Any(x => x.Id == 0x5035 || (x.Id == 0x5033 && Number(Value(x)) != 0)))
                        throw new InvalidDataException("暂不支持加密的 MKV 轨道。");
        }
        if (!video) throw Bad();
        index = top[0];
        indexRoom = Room(index, IndexLimit);
        var positions = top.ToDictionary(x => x.Pos);
        var seen = new HashSet<long>();
        foreach (var head in top.Where(x => x.Id == SeekHead))
        {
            if (head.End - head.Pos > IndexLimit || (head != index && !seen.Contains(head.Pos))) throw Bad();
            foreach (var field in Children(head, 60000))
            {
                if (field.Id == Crc) { if (head == index) indexCrc = true; continue; }
                if (field.Id == Void) continue;
                if (field.Id != 0x4DBB) throw Bad();
                var data = Children(field, 8);
                if (data.Any(x => x.Id is not (0x53AB or 0x53AC or Crc or Void))) throw Bad();
                var id = One(data, 0x53AB);
                var offset = Number(Value(One(data, 0x53AC)));
                if (id.Length != 4 || offset >= (ulong)(length - segment.Start) ||
                    !positions.TryGetValue(segment.Start + (long)offset, out var target) ||
                    target.Id != Number(Value(id)) || target == index || !seen.Add(target.Pos) ||
                    (head != index && target.Id != Cluster)) throw Bad();
                if (head == index && target.Id != Attachments) indexed.Add(target);
            }
        }
        foreach (var e in top)
            if (e != index && e.Id is not (Attachments or Void or Cluster) && !seen.Contains(e.Pos)) indexed.Add(e);
        attachment = top.FirstOrDefault(e => e.Id == Attachments);
        if (attachment.Id == 0) return;
        attachmentRoom = Room(attachment, AttachmentLimit);
        foreach (var item in Children(attachment, 4096))
        {
            if (item.Id == Crc) { attachmentCrc = true; continue; }
            if (item.Id == Void) continue;
            if (item.Id != FileEntry) throw Bad();
            var info = Children(item, 128);
            var name = One(info, FileName);
            var mime = One(info, Mime);
            var data = One(info, FileData);
            ulong uid = Number(Value(One(info, Uid)));
            if (uid == 0 || !ids.Add(uid) || name.Length is < 1 or > 4096 || mime.Length is < 1 or > 256) throw Bad();
            string filename = Encoding.UTF8.GetString(Value(name)).TrimEnd('\0').ToLowerInvariant();
            if (filename is "cover.jpg" or "cover.jpeg" or "cover.png" or "cover_land.jpg" or "cover_land.jpeg" or "cover_land.png")
            {
                if (cover.Id != 0) throw new InvalidDataException("检测到多张 MKV 主封面，已停止以免覆盖错误的附件。");
                var kind = Encoding.ASCII.GetString(Value(mime)).TrimEnd('\0').ToLowerInvariant();
                if (kind is not ("image/jpeg" or "image/png" or "image/jpg") || data.Length is < 1 or > ImageLimit ||
                    info.Any(x => x.Id is not (FileName or FileData or Uid or Mime or 0x467E or Crc or Void))) throw Bad();
                cover = item;
                coverId = uid;
                Picture = Value(data);
                if (kind == "image/png" ? !Picture.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                    : Picture.Length < 3 || Picture[0] != 255 || Picture[1] != 216 || Picture[2] != 255) throw Bad();
            }
            else
            {
                if (filename is "small_cover.jpg" or "small_cover.png" or "small_cover_land.jpg" or "small_cover_land.png")
                    throw new InvalidDataException("MKV 含独立的小封面，暂不支持同时更新多张封面。");
                others.Add(item);
            }
        }
    }

    static byte[] Unsigned(ulong n)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(data, n);
        int offset = 0;
        while (offset < 7 && data[offset] == 0) offset++;
        return data[offset..];
    }
    static byte[] Vint(long n, int width = 0)
    {
        if (n < 0) throw Bad();
        if (width == 0)
        {
            width = 1;
            while (width < 8 && n >= (1L << (7 * width)) - 1) width++;
        }
        long bit = 1L << (7 * width);
        if (width > 8 || n >= bit - 1) throw Bad();
        return Unsigned((ulong)(n | bit));
    }
    static byte[] Pack(uint type, byte[] value, int width = 0) => [.. Unsigned(type), .. Vint(value.Length, width), .. value];
    static byte[] Master(uint type, byte[] data, bool crc, int room = 0)
    {
        if (crc)
        {
            byte[] sum = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(sum, Checksum(data));
            data = [.. Pack(Crc, sum), .. data];
        }
        var bytes = Pack(type, data);
        if (room == 0) return bytes;
        if (room < bytes.Length) throw new InvalidDataException("MKV 的索引预留空间不足，已停止保存。");
        if (room - bytes.Length == 1) return Pack(type, data, Vint(data.Length).Length + 1);
        return [.. bytes, .. Padding(room - bytes.Length)];
    }
    static byte[] Padding(int size)
    {
        if (size == 0) return [];
        for (int w = 1; w <= 8; w++)
        {
            int n = size - 1 - w;
            if (n >= 0 && n < (1L << (7 * w)) - 1) return Pack(Void, new byte[n], w);
        }
        throw Bad();
    }
    byte[] Files(byte[]? jpeg)
    {
        using var data = new MemoryStream();
        if (jpeg != null)
        {
            if (jpeg.Length is < 4 or > ImageLimit || jpeg[0] != 255 || jpeg[1] != 216 ||
                jpeg[^2] != 255 || jpeg[^1] != 217) throw Bad();
            ulong id = coverId;
            if (id == 0)
            {
                id = Number(SHA256.HashData(jpeg).AsSpan(0, 8));
                while (id == 0 || ids.Contains(id)) id++;
            }
            using var entry = new MemoryStream();
            if (cover.Id != 0)
                foreach (var field in Children(cover).Where(x => x.Id == 0x467E)) entry.Write(Raw(field));
            entry.Write(Pack(FileName, "cover.jpg"u8.ToArray()));
            entry.Write(Pack(Mime, "image/jpeg"u8.ToArray()));
            entry.Write(Pack(FileData, jpeg));
            entry.Write(Pack(Uid, Unsigned(id)));
            data.Write(Pack(FileEntry, entry.ToArray()));
        }
        foreach (var other in others) data.Write(Raw(other));
        if (data.Length > AttachmentLimit - 32) throw Bad();
        return data.ToArray();
    }
    byte[] SeekTable(long? location)
    {
        using var result = new MemoryStream();
        void Add(uint id, long pos)
        {
            result.Write(Pack(0x4DBB, [.. Pack(0x53AB, Unsigned(id)), .. Pack(0x53AC, Unsigned((ulong)(pos - segment.Start)))]));
        }
        foreach (var entry in indexed) Add(entry.Id, entry.Pos);
        if (location.HasValue) Add(Attachments, location.Value);
        return Master(SeekHead, result.ToArray(), indexCrc, indexRoom);
    }

    // Reuse the attachment plus adjacent Void. If it won't fit, append without
    // moving a single media byte. A previous removal may have left a tail Void.
    internal Range[] Plan(byte[]? jpeg)
    {
        var data = Files(jpeg);
        var list = new List<Range>();
        long? position = null;
        long finalLength = length;
        if (data.Length == 0)
        {
            if (attachment.Id == 0) return [];
            list.Add(new(attachment.Pos, Padding(attachmentRoom)));
        }
        else
        {
            bool crc = attachment.Id == 0 || attachmentCrc;
            var packed = Master(Attachments, data, crc);
            var last = top[^1];
            int room = attachmentRoom;
            long at = attachment.Pos;
            if (attachment.Id == 0 || (packed.Length > room && at + room != length))
            {
                if (attachment.Id != 0) list.Add(new(at, Padding(room)));
                bool reuse = last.Id == Void && last.End - last.Pos <= AttachmentLimit &&
                    last.Pos >= index.Pos + indexRoom && (attachment.Id == 0 || last.Pos >= at + room);
                at = reuse ? last.Pos : length;
                room = reuse ? last.Size : 0;
            }
            if (room < packed.Length)
            {
                if (at + room != length) throw Bad();
                finalLength = checked(at + packed.Length);
                room = packed.Length;
            }
            list.Add(new(at, room == packed.Length ? packed : Master(Attachments, data, crc, room)));
            position = at;
        }
        list.Add(new(index.Pos, SeekTable(position)));
        if (finalLength > length)
        {
            long sizePos = segment.Pos + 4;
            list.Add(new(sizePos, Vint(finalLength - segment.Start, (int)(segment.Start - sizePos))));
        }
        return list.ToArray();
    }
}
