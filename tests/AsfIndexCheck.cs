using System.Buffers.Binary;
using System.IO;
namespace FrameCover;

static partial class Check
{
    static readonly Guid IndexGuid = new("D6E229D3-35DA-11D1-9034-00A0C90349BE");
    static readonly Guid ParamGuid = new("D6E229DF-35DA-11D1-9034-00A0C90349BE");
    static readonly Guid SimpleGuid = new("33000890-E5B1-11CF-89F4-00A0C90349CB");
    static int AsfAt(byte[] b, Guid id) => b.AsSpan().IndexOf(id.ToByteArray());
    static int AsfSize(byte[] b, int p) => checked((int)BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(p + 16)));
    static void SetLong(byte[] b, int p, long v) => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(p), v);
    static void SetInt(byte[] b, int p, int v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(p), v);

    // Build a two-block index from the packet numbers in our tiny WMV fixture.
    internal static byte[] DualIndex(byte[] b, bool reverse = false, bool regular = false)
    {
        int props = AsfAt(b, new("8CABDCA1-A947-11CF-8EE4-00C00C205365"));
        int ext = AsfAt(b, new("5FBF03B5-A92E-11CF-8EE3-00C00C205365"));
        int header = AsfSize(b, 0), insert = ext + AsfSize(b, ext), start = AsfAt(b, SimpleGuid);
        byte[] simple = b[start..];
        int entries = (simple.Length - 56) / 6;
        var fileId = Guid.NewGuid().ToByteArray();
        fileId.CopyTo(b, props + 24);
        fileId.CopyTo(b, header + 24);
        if (regular) fileId.CopyTo(simple, 24);
        else SetInt(simple, 48, 1);
        byte[] param = new byte[34];
        ParamGuid.TryWriteBytes(param);
        SetLong(param, 16, param.Length);
        SetInt(param, 24, regular ? 1000 : 0);
        param[28] = 1; param[30] = 1; param[32] = 3;
        using var buf = new MemoryStream();
        using var w = new BinaryWriter(buf);
        w.Write(IndexGuid.ToByteArray());
        w.Write(38L + 2 * 12 + 4 * entries);
        w.Write(1000); w.Write((ushort)1); w.Write(2);
        w.Write(param, 30, 4);
        long Offset(int i) => 3200L * BinaryPrimitives.ReadUInt32LittleEndian(simple.AsSpan(56 + 6 * i));
        foreach (var (first, end) in new[] { (0, entries / 2), (entries / 2, entries) })
        {
            w.Write(end - first);
            long origin = Offset(first);
            w.Write(origin);
            for (int i = first; i < end; i++) w.Write(checked((uint)(Offset(i) - origin)));
        }
        var index = buf.ToArray();
        SetLong(b, 16, header + param.Length);
        SetLong(b, ext + 16, insert - ext + param.Length);
        SetInt(b, ext + 42, insert - ext - 46 + param.Length);
        SetLong(b, props + 40, b.Length + param.Length + index.Length);
        return [.. b[..insert], .. param, .. b[insert..start],
            .. (reverse ? simple : index), .. (reverse ? index : simple)];
    }

    static void CheckAsfIndexes(string root, string fixture, byte[] jpeg, byte[] other)
    {
        string path = Path.Combine(root, "dual-index-" + Guid.NewGuid().ToString("N") + ".wmv");
        byte[] dual = DualIndex(File.ReadAllBytes(fixture));
        int full = AsfAt(dual, IndexGuid), simple = AsfAt(dual, SimpleGuid), param = AsfAt(dual, ParamGuid);
        int header = AsfSize(dual, 0);
        byte[] standalone = File.ReadAllBytes(fixture);
        byte[] id = Guid.NewGuid().ToByteArray();
        id.CopyTo(standalone, 30 + 24);
        id.CopyTo(standalone, AsfSize(standalone, 0) + 24);
        foreach (byte[] sample in new[] { dual, DualIndex(File.ReadAllBytes(fixture), true, true), standalone })
        {
            File.WriteAllBytes(path, sample);
            Assert(!Wmv.HasCover(path), "WMV index read");
            var payload = Payload(path);
            var picture = Frame(path, 3.2);
            Assert(!Wmv.Save(path, Stamp.Read(path), jpeg, _ => false) &&
                File.ReadAllBytes(path).SequenceEqual(sample), "decline expansion");
            Assert(Wmv.Save(path, Stamp.Read(path), jpeg, _ => true), "expanded with indexes");
            Assert(Wmv.HasCover(path) && Frame(path, 3.2).SequenceEqual(picture), "seek after expansion");
            var saved = Hash(path);
            try
            {
                Wmv.Save(path, Stamp.Read(path), other, NoGrowth, p => { if (p == .78) throw new IOException(); });
                throw new Exception("expected rollback");
            }
            catch (IOException) { }
            Assert(Hash(path).SequenceEqual(saved) && !VideoFile.Interrupted(path), "WMV index rollback");
            Wmv.Save(path, Stamp.Read(path), other, NoGrowth);
            Wmv.Save(path, Stamp.Read(path), null, NoGrowth);
            Assert(!Wmv.HasCover(path) && payload.SequenceEqual(Payload(path)), "unchanged packet and index bytes");
        }
        void Reject(Action<byte[]> corrupt)
        {
            var b = dual.ToArray();
            corrupt(b);
            File.WriteAllBytes(path, b);
            try { Wmv.Save(path, Stamp.Read(path), jpeg, _ => true); throw new Exception("accepted damaged index"); }
            catch (InvalidDataException) { }
            Assert(b.SequenceEqual(File.ReadAllBytes(path)) && !VideoFile.Interrupted(path), "invalid index untouched");
        }
        Reject(b => b[simple + 24] = 1);                 // conflicting nonempty ID
        Reject(b => b[header + 24] ^= 1);               // File Properties vs Data
        Reject(b => SetInt(b, simple + 56, int.MaxValue));
        Reject(b => b[simple + 60] = 0);
        Reject(b => SetInt(b, simple + 52, int.MaxValue));
        Reject(b => SetLong(b, simple + 40, 0));
        Reject(b => SetLong(b, full + 16, long.MaxValue));
        Reject(b => SetLong(b, full + 42, long.MaxValue));
        Reject(b => SetInt(b, full + 50, 1));           // unaligned
        Reject(b => SetInt(b, full + 50, 3200));        // different packet
        Reject(b => SetInt(b, full + 38, int.MaxValue));
        Reject(b => SetInt(b, full + 50, -1));          // invalid offset sentinel
        Reject(b => SetInt(b, full + 24, 0));
        Reject(b => SetLong(b, simple + 40, 1));       // missing ID, independent time mismatch
        Reject(b => SetInt(b, full + 30, int.MaxValue));
        Reject(b => SetInt(b, full + 30, 1));           // unparsed extra block
        Reject(b => SetInt(b, param + 24, 500));
        Reject(b => b[param + 32] = 2);
        Reject(b => b[param + 30] = b[full + 34] = 17);
        Reject(b => b[full] ^= 1);
        Reject(b => b[param] ^= 1);
        File.Delete(path);
        Console.WriteLine("Dual ASF indexes, missing ID, byte preservation, seek, rollback and malformed inputs passed.");
    }
}
