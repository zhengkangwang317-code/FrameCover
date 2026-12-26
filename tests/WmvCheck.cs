using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
namespace FrameCover;

static partial class Check
{
    static byte[] Payload(string path)
    {
        var bytes = File.ReadAllBytes(path);
        int start = checked((int)BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(16)));
        return SHA256.HashData(bytes.AsSpan(start));
    }
    static bool NoGrowth(long size) => throw new Exception("Unexpected WMV copy");
    static void CheckWmv(string root, string fixture, byte[] jpg, byte[] other)
    {
        var f = Path.Combine(root, "sample.wmv");
        File.Copy(fixture, f, true);
        Assert(!Wmv.HasCover(f), "no artwork");
        var payload = Payload(f);
        var before = Hash(f);
        var expected = Frame(f, 3.2);
        Assert(!Wmv.Save(f, Stamp.Read(f), jpg, _ => false) && before.SequenceEqual(Hash(f)), "decline copy");
        foreach (double point in new[] { .54, .98 })
        {
            bool failed = false;
            try
            {
                Wmv.Save(f, Stamp.Read(f), jpg, _ => true, p =>
                {
                    if (p < point - .001) return;
                    failed = true;
                    throw new IOException("Inject staged failure");
                });
            }
            catch (IOException) when (failed) { }
            Assert(failed && before.SequenceEqual(Hash(f)) && !Directory.EnumerateFiles(root, ".framecover-*.part").Any(), "staging rollback");
        }
        Assert(Wmv.Save(f, Stamp.Read(f), jpg, _ => true), "expand header");
        Assert(Wmv.HasCover(f) && Frame(f, 3.2).SequenceEqual(expected), "decode video with cover");
        using (var player = new Decoder(f))
        {
            var initial = player.At(3.2);
            Console.WriteLine($"WMV {initial.Image.PixelWidth}x{initial.Image.PixelHeight}, {player.Fps} fps");
            foreach (int n in new[] { 1, 5, 10 })
            {
                var next = player.Step(n);
                var prev = player.Step(-n);
                Console.WriteLine($"WMV step {n}: {initial.Time:F3} -> {next.Time:F3} -> {prev.Time:F3}");
                Assert(Math.Abs((next.Time - initial.Time) * 15 - n) < .35, "WMV forward");
                Assert(Math.Abs(prev.Time - initial.Time) < .025, "WMV backward");
            }
        }
        var expanded = Stamp.Read(f);
        var original = Hash(f);
        foreach (double point in new[] { .35, .78, .98 })
        {
            bool failed = false;
            try
            {
                Wmv.Save(f, Stamp.Read(f), other, NoGrowth, p =>
                {
                    if (p != point) return;
                    failed = true;
                    throw new IOException("Inject WMV failure");
                });
            }
            catch (IOException) when (failed) { }
            Assert(failed && original.SequenceEqual(Hash(f)) && !VideoFile.Interrupted(f), "WMV rollback");
        }
        byte[] large = [.. jpg, .. new byte[70000]];
        foreach (var cover in new byte[]?[] { large, other, null, jpg })
        {
            Wmv.Save(f, Stamp.Read(f), cover, NoGrowth);
            using var stream = File.OpenRead(f);
            var head = AsfHeader.Read(stream);
            Assert(head.Picture.AsSpan().SequenceEqual(cover) && stream.Length == expanded.Length, "WMV picture readback");
            Assert(payload.SequenceEqual(Payload(f)), "WMV media and index bytes");
        }
        var stale = Stamp.Read(f);
        File.SetLastWriteTimeUtc(f, stale.Changed.AddMinutes(-1));
        try { Wmv.Save(f, stale, null, NoGrowth); throw new Exception("stale file"); }
        catch (IOException) { }
        using (var held = File.OpenRead(f))
        {
            try { Wmv.Save(f, Stamp.Read(f), null, NoGrowth); throw new Exception("occupied file"); }
            catch (IOException) { }
        }
        var invalid = Path.Combine(root, "invalid.wmv");
        void Reject(byte[] bytes)
        {
            File.WriteAllBytes(invalid, bytes);
            try { Wmv.Save(invalid, Stamp.Read(invalid), other, NoGrowth); throw new Exception("unsafe WMV accepted"); }
            catch (InvalidDataException) { }
            Assert(File.ReadAllBytes(invalid).SequenceEqual(bytes) && !VideoFile.Interrupted(invalid), "WMV reject unchanged");
        }
        var clean = File.ReadAllBytes(fixture);
        Reject(clean[..^1]);
        Reject(clean[..64]);
        Reject(new byte[256]);
        var encrypted = clean.ToArray();
        var streamId = new Guid("B7DC0791-A9B7-11CF-8EE6-00C00C205365").ToByteArray();
        int streamOffset = encrypted.AsSpan().IndexOf(streamId);
        Assert(streamOffset >= 30, "WMV fixture stream");
        encrypted[streamOffset + 73] |= 0x80;
        Reject(encrypted);
        var badPicture = File.ReadAllBytes(f);
        int name = badPicture.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes("WM/Picture\0"));
        Assert(name >= 30, "WM/Picture fixture");
        badPicture[name + 27] ^= 1;
        Reject(badPicture);
        foreach (int i in new[] { 0, 16, 24, 46, 70, 88, 176, 853, 893 })
        {
            var bad = clean.ToArray();
            bad[i] ^= 1;
            Reject(bad);
        }
        Console.WriteLine("WMV staged and in-place writes, metadata, packet hashes, locking and rollback passed.");
    }
    static void InterruptWmv(string root, string fixture, byte[] jpg, byte[] other, bool stop, bool renamed, bool dual)
    {
        string file = Path.Combine(root, dual ? "interrupt-dual.wmv" : renamed ? "interrupt-wmv.ts" : "interrupt.wmv");
        if (stop)
        {
            if (dual) File.WriteAllBytes(file, DualIndex(File.ReadAllBytes(fixture)));
            else File.Copy(fixture, file, true);
            Wmv.Save(file, Stamp.Read(file), jpg, _ => true);
            File.WriteAllBytes(file + ".sha256", Hash(file));
            Wmv.Save(file, Stamp.Read(file), other, NoGrowth, p => { if (p == .78) Environment.Exit(42); });
        }
        else
        {
            Assert(VideoFile.Interrupted(file), "WMV journal");
            if (dual)
            {
                // Damaged indexes must also block a journal restore before any write.
                var original = File.ReadAllBytes(file);
                var broken = original.ToArray();
                broken[AsfAt(broken, SimpleGuid) + 24] = 1;
                using (var output = File.OpenWrite(file)) output.Write(broken);
                try { VideoFile.Recover(file); throw new Exception("restored through conflicting file ID"); }
                catch (InvalidDataException) { }
                Assert(VideoFile.Interrupted(file) && File.ReadAllBytes(file).SequenceEqual(broken), "keep pending recovery");
                using (var output = File.OpenWrite(file)) output.Write(original);
            }
            if (renamed)
            {
                // A torn header cannot be used to select the recovery reader.
                using var stream = File.OpenWrite(file);
                stream.Write(new byte[16]);
            }
            VideoFile.Recover(file);
            Assert(!VideoFile.Interrupted(file) && File.ReadAllBytes(file + ".sha256").SequenceEqual(Hash(file)), "WMV recovery");
            Console.WriteLine("WMV interrupted write recovered, SHA-256 identical.");
        }
    }
}
