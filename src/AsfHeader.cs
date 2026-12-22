using System.Buffers.Binary;
using System.IO;
using System.Text;
using static FrameCover.VideoFile;
namespace FrameCover;

// ASF stores WM/Picture records in the header. Only rebuild the descriptor
// lists we edit. The Data Object and all packet indexes stay byte-identical.
internal sealed class AsfHeader
{
    internal const int Limit = 32 * 1024 * 1024;
    internal static readonly Guid Header = new("75B22630-668E-11CF-A6D9-00AA0062CE6C");
    static readonly Guid Data = new("75B22636-668E-11CF-A6D9-00AA0062CE6C");
    static readonly Guid Properties = new("8CABDCA1-A947-11CF-8EE4-00C00C205365");
    static readonly Guid Stream = new("B7DC0791-A9B7-11CF-8EE6-00C00C205365");
    static readonly Guid Video = new("BC19EFC0-5B4D-11CF-A8FD-00805F5C442B");
    static readonly Guid Extension = new("5FBF03B5-A92E-11CF-8EE3-00C00C205365");
    static readonly Guid Extended = new("D2D0A440-E307-11D2-97F0-00A0C95EA850");
    static readonly Guid Metadata = new("C5F8CBEA-5BAF-4877-8467-AA8C44FA4CCA");
    static readonly Guid Library = new("44231C94-9498-49D1-A141-1D134E457054");
    static readonly Guid Padding = new("1806D474-CADF-4509-A4BA-9AABCB96AAE8");
    static readonly HashSet<Guid> Protected = [
        new("2211B3FB-BD23-11D2-B4B7-00A0C955FC6E"), new("298AE614-2622-4C17-B935-DAE07EE9289C"),
        new("FBF23F1C-AEA3-4E0E-8CE4-17DB000C2D90"), new("2211B3FC-BD23-11D2-B4B7-00A0C955FC6E") ];
    static readonly Guid Marker = new("F487CD01-A951-11CF-8EE6-00C00C205365");
    static readonly Guid SimpleIndex = new("33000890-E5B1-11CF-89F4-00A0C90349CB");
    static readonly byte[] PictureName = Encoding.Unicode.GetBytes("WM/Picture\0");
    static readonly byte[] Mime = Encoding.Unicode.GetBytes("image/jpeg\0\0");
    internal readonly byte[] Bytes;
    internal byte[]? Picture { get; private set; }
    readonly long fileSize;
    readonly List<byte[]> objects = [], children = [];
    int extension = -1, properties = -1;
    static InvalidDataException Bad() => new("这个 WMV 的结构暂不支持安全改写，原文件已保留。");
    static void Require(bool ok) { if (!ok) throw Bad(); }
    static int U16(ReadOnlySpan<byte> a, int p) => BinaryPrimitives.ReadUInt16LittleEndian(a[p..]);
    static int Int(ReadOnlySpan<byte> a, int p) => BinaryPrimitives.ReadInt32LittleEndian(a[p..]);
    static long Long(ReadOnlySpan<byte> a, int p) => BinaryPrimitives.ReadInt64LittleEndian(a[p..]);
    static void Put(byte[] a, int p, long v) => BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(p), v);
    static void Put32(byte[] a, int p, int v) => BinaryPrimitives.WriteInt32LittleEndian(a.AsSpan(p), v);
    static Guid Id(ReadOnlySpan<byte> a) => new(a[..16]);
    internal static AsfHeader Read(FileStream f, byte[]? recovery = null)
    {
        Require(f.Length >= 80);
        var first = recovery ?? Get(f, 0, 30);
        Require(first.Length >= 30 && Id(first) == Header);
        long length = Long(first, 16);
        Require(length is >= 30 and <= Limit && length <= f.Length - 50);
        var bytes = recovery ?? Get(f, 0, (int)length);
        Require(bytes.Length == length && Long(bytes, 16) == length && Id(bytes) == Header);
        return new AsfHeader(f, bytes);
    }
    AsfHeader(FileStream f, byte[] bytes)
    {
        Bytes = bytes;
        fileSize = f.Length;
        ParseObjects(bytes.AsSpan(30), false);
        Require(objects.Count == Int(bytes, 24) && properties >= 0 && extension >= 0);
        Require(objects.Any(o => Id(o) == Stream && Id(o.AsSpan(24)) == Video));
        var props = objects[properties];
        Require(props.Length == 104 && Long(props, 40) == fileSize && (Int(props, 88) & 1) == 0);
        var data = Get(f, bytes.Length, 50);
        long dataSize = Long(data, 16), packets = Long(data, 40);
        Require(Id(data) == Data && dataSize > 50 && dataSize <= fileSize - bytes.Length
            && data.AsSpan(24, 16).SequenceEqual(props.AsSpan(24, 16))
            && packets > 0 && packets == Long(props, 56));
        int min = Int(props, 92), max = Int(props, 96);
        Require(min > 0 && max >= min && packets <= (dataSize - 50) / min
            && packets >= (dataSize - 51) / max + 1);
        // Only support packet-relative simple indexes. Unknown top-level
        // objects could contain absolute offsets invalidated by header growth.
        long pos = bytes.Length + dataSize;
        int indexes = 0;
        while (pos < fileSize)
        {
            Require(++indexes <= 128 && fileSize - pos >= 56);
            var index = Get(f, pos, 56);
            long size = Long(index, 16);
            Require(Id(index) == SimpleIndex && size >= 56 && size <= fileSize - pos
                && size == 56L + 6L * Int(index, 52)
                && index.AsSpan(24, 16).SequenceEqual(props.AsSpan(24, 16)));
            pos += size;
        }
    }
    void ParseObjects(ReadOnlySpan<byte> rest, bool nested)
    {
        var list = nested ? children : objects;
        var seen = new HashSet<Guid>();
        int count = 0;
        while (!rest.IsEmpty)
        {
            Require(rest.Length >= 24 && ++count <= 4096);
            long size = Long(rest, 16);
            Require(size >= 24 && size <= rest.Length);
            var o = rest[..(int)size];
            rest = rest[(int)size..];
            Guid id = Id(o);
            Require(!Protected.Contains(id) && id != Header && id != Data);
            if (id == Padding)
            {
                Require(!o[24..].ContainsAnyExcept((byte)0));
                list.Add(o.ToArray());
                continue;
            }
            if (id == Properties || id == Extension || id == Extended || id == Library || id == Metadata)
                Require(seen.Add(id));
            if (id == Properties)
            {
                Require(!nested);
                properties = list.Count;
            }
            if (id == Stream)
            {
                Require(!nested && size >= 78 && (U16(o, 72) & 0x8000) == 0);
                Require(Int(o, 64) >= 0 && Int(o, 68) >= 0 && 78L + Int(o, 64) + Int(o, 68) == size);
            }
            if (id == Extension)
            {
                Require(!nested && size >= 46 && Int(o, 42) == size - 46);
                extension = list.Count;
                ParseObjects(o[46..], true);
            }
            if (id == Extended || id == Metadata || id == Library)
            {
                Require(nested == (id != Extended));
                list.Add(WithoutPicture(o, id == Extended));
            }
            else list.Add(o.ToArray());
        }
    }
    // Extended Content Description uses WORD sizes. Metadata and Metadata
    // Library records use DWORD value lengths and include stream information.
    byte[] WithoutPicture(ReadOnlySpan<byte> o, bool simple)
    {
        Require(o.Length >= 26);
        int p = 26, count = U16(o, 24), removeStart = 0, removeEnd = 0;
        for (int i = 0; i < count; i++)
        {
            int start = p;
            Require(o.Length - p >= (simple ? 2 : 12));
            int nameLength = U16(o, p + (simple ? 0 : 4));
            p += simple ? 2 : 12;
            Require(nameLength >= 2 && nameLength % 2 == 0 && nameLength <= o.Length - p);
            var name = o.Slice(p, nameLength);
            p += nameLength;
            Require(U16(name, nameLength - 2) == 0 && (!simple || o.Length - p >= 4));
            int type = U16(o, simple ? p : start + 6);
            int length = simple ? U16(o, p + 2) : Int(o, start + 8);
            if (simple) p += 4;
            Require(length >= 0 && length <= o.Length - p);
            var value = o.Slice(p, length);
            p += length;
            if (nameLength != PictureName.Length ||
                !Encoding.Unicode.GetString(name).Equals("WM/Picture\0", StringComparison.OrdinalIgnoreCase)) continue;
            Require(type == 1 && length >= 10 && (simple || U16(o, start + 2) == 0));
            int at = 5;
            for (int field = 0; field < 2; field++)
            {
                while (at <= length - 2 && U16(value, at) != 0) at += 2;
                Require(at <= length - 2);
                at += 2;
            }
            Require(at < length && Int(value, 1) == length - at);
            // Do not silently overwrite back covers, other artwork or ambiguous duplicates.
            Require(Picture == null && value[0] is 0 or 3);
            Picture = value[at..].ToArray();
            removeStart = start;
            removeEnd = p;
        }
        Require(p == o.Length);
        if (removeEnd == 0) return o.ToArray();
        byte[] result = [.. o[..removeStart], .. o[removeEnd..]];
        Put(result, 16, result.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(24), (ushort)(count - 1));
        return result;
    }
    static byte[] NewObject(Guid id, int size)
    {
        var o = new byte[size];
        id.TryWriteBytes(o);
        Put(o, 16, size);
        return o;
    }
    static void AddPicture(List<byte[]> list, Guid kind, byte[] jpeg)
    {
        int ix = list.FindIndex(o => Id(o) == kind);
        var obj = ix < 0 ? NewObject(kind, 26) : list[ix];
        int count = U16(obj, 24), length = 5 + Mime.Length + jpeg.Length;
        Require(count < ushort.MaxValue);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(obj);
        if (kind == Extended)
        {
            writer.Write((ushort)PictureName.Length);
            writer.Write(PictureName);
            writer.Write((ushort)1);
            writer.Write(checked((ushort)length));
        }
        else
        {
            writer.Write(0);
            writer.Write((ushort)PictureName.Length);
            writer.Write((ushort)1);
            writer.Write(length);
            writer.Write(PictureName);
        }
        writer.Write((byte)3);
        writer.Write(jpeg.Length);
        writer.Write(Mime);
        writer.Write(jpeg);
        var edited = stream.ToArray();
        Put(edited, 16, edited.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(edited.AsSpan(24), (ushort)(count + 1));
        if (ix < 0) list.Add(edited);
        else list[ix] = edited;
    }
    internal byte[] Edit(byte[]? jpeg)
    {
        if (jpeg == null && Picture == null) throw new IOException("当前视频没有内嵌封面。");
        var top = new List<byte[]>(objects);
        var nested = new List<byte[]>(children);
        nested.RemoveAll(o => Id(o) == Padding);
        if (jpeg != null)
        {
            Require(jpeg.Length is > 0 and <= 8 * 1024 * 1024);
            if (jpeg.Length + 5 + Mime.Length <= ushort.MaxValue)
                AddPicture(top, Extended, jpeg);
            else AddPicture(nested, Library, jpeg);
        }
        var ext = top[extension][..46];
        var newExt = new byte[46 + nested.Sum(o => o.Length)];
        ext.CopyTo(newExt, 0);
        int at = 46;
        foreach (var o in nested) { o.CopyTo(newExt, at); at += o.Length; }
        Put(newExt, 16, at);
        Put32(newExt, 42, at - 46);
        top[extension] = newExt;
        top[properties] = top[properties].ToArray();
        var props = top[properties];
        top.RemoveAll(o => Id(o) == Padding);
        int required = 30 + top.Sum(o => o.Length);
        int room = Bytes.Length - required;
        // Leave space for future replacements when the header has to grow.
        if (room < 0 || room is > 0 and < 24)
        {
            Require(!top.Any(o => Id(o) == Marker));
            room = 256 * 1024;
        }
        Require(required + room <= Limit);
        if (room >= 24) top.Add(NewObject(Padding, room));
        var output = new byte[required + room];
        Bytes.AsSpan(0, 30).CopyTo(output);
        Put(output, 16, output.Length);
        Put32(output, 24, top.Count);
        Put(props, 40, checked(fileSize + output.Length - Bytes.Length));
        at = 30;
        foreach (var o in top) { o.CopyTo(output, at); at += o.Length; }
        return output;
    }
}
