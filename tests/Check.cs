using System;
using System.IO;
using System.Diagnostics;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
namespace FrameCover;

static partial class Check
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle f, uint cmd, IntPtr i, int ins, IntPtr o, int outs, out int len, IntPtr overlapped);
    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr proc, out IO io);
    [StructLayout(LayoutKind.Sequential)]
    struct IO
    {
        public ulong r, w, o, read, write, other;
    }
    static void Assert(bool ok, string name)
    {
        if (!ok)
            throw new Exception("FAILED: " + name);
    }
    static byte[] Hash(string file) => SHA256.HashData(File.ReadAllBytes(file));
    static byte[] Frame(string file, double at)
    {
        using var d = new Decoder(file);
        return Decoder.Encode(d.At(at).Image);
    }
    static int Find(byte[] b, string s) => b.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(s)) - 4;
    internal static readonly byte[] Trailer = System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(" \r\n", 7)));
    internal static readonly byte[] Free = [0, 0, 0, 72, .. "free"u8, .. new byte[64]];
    static readonly byte[] Digits = "01234\n98765\n00000\n54321\n"u8.ToArray();
    internal static readonly byte[] ShortTrailer = " \r\n \r\n \r\n"u8.ToArray();

    static void CheckRelocation(string path, byte[] front, byte[] jpg, byte[] other)
    {
        int mdat = Find(front, "mdat");
        int moov = Find(front, "moov");
        int afterMovie = moov + BinaryPrimitives.ReadInt32BigEndian(front.AsSpan(moov));
        Assert(afterMovie <= mdat, "front index");
        byte[] extended = [0, 0, 0, 1, .. "free"u8, 0, 0, 0, 0, 0, 0, 0, 16];
        foreach (byte[] last in new byte[][] {
            [], Free, extended, [0, 0, 0, 8, .. "skip"u8], [0, 0, 0, 12, .. "mdat"u8, 1, 2, 3, 4],
            [0, 0, 0, 24, .. "uuid"u8, .. new byte[16]] })
        foreach (byte[] suffix in new byte[][] { ShortTrailer, Digits, [0], new byte[4096], Enumerable.Repeat((byte)32, 4096).ToArray() })
        {
            byte[] content = [.. front, .. last];
            byte[] original = [.. content, .. suffix];
            File.WriteAllBytes(path, original);
            Assert(!Mp4.HasCover(path), "open front index with trailer");
            foreach (double when in new[] { .58, .78, .98 })
            {
                bool injected = false;
                try
                {
                    Mp4.Save(path, Stamp.Read(path), jpg, p =>
                    {
                        if (p != when) return;
                        injected = true;
                        throw new IOException("Simulated relocation failure");
                    });
                }
                catch (IOException) when (injected) { }
                Assert(injected && File.ReadAllBytes(path).SequenceEqual(original) && !VideoFile.Interrupted(path), "two-range rollback");
            }
            bool first = true;
            foreach (var cover in new byte[]?[] { jpg, other, null })
            {
                Assert(Mp4.Save(path, Stamp.Read(path), cover) == first, "relocate once");
                first = false;
                var bytes = File.ReadAllBytes(path);
                Assert(bytes.AsSpan(afterMovie, content.Length - afterMovie).SequenceEqual(content.AsSpan(afterMovie)), "preserve media and following boxes");
                Assert(bytes.AsSpan(content.Length + 4, 4).SequenceEqual("moov"u8), "new index before trailer");
                int end = content.Length + BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(content.Length));
                Assert(bytes.AsSpan(end).SequenceEqual(suffix) && Mp4.HasCover(path) == (cover != null), "preserve trailer after move");
            }
        }
        Console.WriteLine("Relocation, two-range rollback and trailer preservation passed.");
    }

    static void CheckCoverOrder(string root, string tail, byte[] jpeg, byte[] other)
    {
        string file = Path.Combine(root, "order-" + Guid.NewGuid().ToString("N") + ".mp4");
        bool Visible() => MkvTool("ffprobe", "-v", "error", "-show_entries",
            "stream_disposition=attached_pic", "-of", "compact", file).Contains("attached_pic=1");
        try
        {
            foreach (bool existing in new[] { false, true })
            {
                File.Copy(tail, file, true);
                if (existing) Mp4.Save(file, Stamp.Read(file), jpeg);
                byte[] normal = File.ReadAllBytes(file);
                int meta = Find(normal, "meta"), handler = meta + 12;
                int list = handler + SizeAt(normal, handler);
                int end = list + SizeAt(normal, list);
                Assert(normal.AsSpan(handler + 4, 4).SequenceEqual("hdlr"u8) &&
                    normal.AsSpan(list + 4, 4).SequenceEqual("ilst"u8) &&
                    end == meta + SizeAt(normal, meta), "fixture has adjacent handler and list");
                byte[] reversed = [.. normal[..handler], .. normal[list..end], .. normal[handler..list], .. normal[end..]];
                File.WriteAllBytes(file, reversed);
                Assert(Mp4.HasCover(file) == existing, "read existing late-handler layout");
                try
                {
                    Mp4.Save(file, Stamp.Read(file), jpeg, p => { if (p == .78) throw new IOException(); });
                    throw new Exception("expected simulated failure");
                }
                catch (IOException) { }
                Assert(File.ReadAllBytes(file).SequenceEqual(reversed) && !VideoFile.Interrupted(file), "late-handler rollback");
                Mp4.Save(file, Stamp.Read(file), jpeg);
                if (existing) Assert(File.ReadAllBytes(file).SequenceEqual(normal), "only metadata order corrected");
                Assert(Mp4.HasExactCover(file, jpeg) && Visible(), "added cover visible to FFprobe");
                Mp4.Save(file, Stamp.Read(file), other);
                Assert(Mp4.HasExactCover(file, other) && Visible(), "replacement cover visible to FFprobe");
                Mp4.Save(file, Stamp.Read(file), null);
                Assert(!Visible() && File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(tail)), "remove without losing metadata");
            }
            Console.WriteLine("Late MP4 handler: new and existing artwork, FFprobe, rollback and exact restoration passed.");
        }
        finally { File.Delete(file); }
    }
    static void CheckTrailers(string root, string tail, string front, byte[] jpg, byte[] other)
    {
        var path = Path.Combine(root, "trailer.mp4");
        var clean = File.ReadAllBytes(tail);
        int index = Find(clean, "moov");
        Assert(index + BinaryPrimitives.ReadInt32BigEndian(clean.AsSpan(index)) == clean.Length, "tail fixture");
        foreach (byte[] suffix in new byte[][] {
            Trailer, Digits, [0x20], "\t\r\n "u8.ToArray(), Enumerable.Repeat((byte)32, 4096).ToArray(),
            [0], new byte[7], new byte[8], new byte[21], new byte[4096] })
        {
            File.WriteAllBytes(path, [.. clean, .. suffix]);
            Assert(!Mp4.HasCover(path), "read trailer");
            foreach (var cover in new byte[]?[] { jpg, other, jpg, null })
            {
                var before = Hash(path);
                bool injected = false;
                try
                {
                    Mp4.Save(path, Stamp.Read(path), cover, p =>
                    {
                        if (p != .98) return;
                        injected = true;
                        throw new IOException("Test rollback after verification");
                    });
                }
                catch (IOException) when (injected) { }
                Assert(injected && before.SequenceEqual(Hash(path)) && !VideoFile.Interrupted(path), "exact trailer rollback");
                Assert(!Mp4.Save(path, Stamp.Read(path), cover), "no index relocation");
                byte[] bytes = File.ReadAllBytes(path);
                Assert(bytes.AsSpan(0, index).SequenceEqual(clean.AsSpan(0, index)), "all bytes before moov unchanged");
                int end = index + BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(index));
                Assert(bytes.AsSpan(end).SequenceEqual(suffix), "preserved trailer outside moov");
                Assert(Mp4.HasCover(path) == (cover != null), "read back artwork");
                if (cover != null) Assert(bytes.AsSpan().IndexOf(cover) >= 0, "JPEG round trip");
            }
            Assert(Frame(path, 6.2).SequenceEqual(jpg), "decode after removal");
        }
        void Reject(byte[] invalid, string label)
        {
            File.WriteAllBytes(path, invalid);
            try { Mp4.HasCover(path); throw new Exception("Unexpected read: " + label); }
            catch (InvalidDataException) { }
            try { Mp4.Save(path, Stamp.Read(path), jpg); throw new Exception("Unexpected write: " + label); }
            catch (InvalidDataException) { }
            Assert(File.ReadAllBytes(path).SequenceEqual(invalid) && !VideoFile.Interrupted(path), label);
        }
        Reject([.. clean, .. Digits[..^1]], "missing final line feed");
        Reject([.. clean, .. Digits, 0], "mixed numeric and zero trailer");
        Reject([.. clean, .. Digits, 0x20], "extra space after digits");
        Reject([.. clean, .. Digits, .. Digits], "extra numeric rows");
        Reject([.. clean, .. Digits[..12], .. "1234\n123456\n"u8], "wrong row widths");
        Reject([.. clean, .. Digits[..18], .. "1234X\n"u8], "letter in numeric trailer");
        Reject([.. clean, .. Digits[..18], .. "12345\r"u8], "wrong line terminator");
        Reject([.. clean, .. Digits, .. Free], "numeric text between boxes");
        byte[] nestedDigits = [.. clean, .. Digits];
        PutSize(nestedDigits, index, nestedDigits.Length - index);
        Reject(nestedDigits, "numeric text inside moov");
        Reject([.. clean, .. Trailer, 0], "NUL after whitespace");
        Reject([.. clean, 0, 0x20], "short mixed padding");
        Reject([.. clean, .. new byte[4], .. "    "u8], "blank box type");
        Reject([.. clean, .. new byte[8], .. Trailer], "whitespace after zeros");
        Reject([.. clean, .. new byte[32], 0x41], "text after zeros");
        Reject([.. clean, .. new byte[4097]], "oversize zeros");
        var head = File.ReadAllBytes(front);
        CheckRelocation(path, head, jpg, other);
        Reject([.. head, .. Free, .. new byte[4097]], "oversize zeros after free");
        Reject([.. head, .. Free, .. Trailer, 0], "mixed padding after free");
        Reject([.. head, .. Trailer, .. Free], "padding between boxes");
        Reject([.. head, .. Free, 0, 0, 0, 20, .. "skip"u8, .. ShortTrailer], "truncated box after free");
        Reject([.. clean, 0, 0, 0, 8, .. "moof"u8, 0], "fragment plus padding");
        Reject([.. clean, .. Trailer, 0x41, .. Trailer], "embedded text");
        Reject([.. clean, .. Enumerable.Repeat((byte)32, 4097)], "oversize trailer");
        Reject([.. clean, 0, 0, 0, 1, .. "free"u8], "truncated extended header");
        Reject([.. clean, 0, 0, 0, 8, .. "moof"u8], "fragments");
        Reject([.. clean, .. clean.AsSpan(index), .. Trailer], "duplicate movie");
        Reject([.. head, .. Enumerable.Repeat((byte)32, 4097)], "oversize whitespace after mdat");
        Reject([.. head, .. new byte[8], 0x20], "mixed padding after mdat");
        byte[] nested = [.. clean, .. Trailer];
        BinaryPrimitives.WriteInt32BigEndian(nested.AsSpan(index), nested.Length - index);
        Reject(nested, "whitespace inside movie");
        BinaryPrimitives.WriteInt32BigEndian(nested.AsSpan(index), 0);
        Reject(nested, "unbounded movie with invalid child");
        byte[] inside = [.. clean, .. new byte[8]];
        BinaryPrimitives.WriteInt32BigEndian(inside.AsSpan(index), inside.Length - index);
        Reject(inside, "zero padding inside movie");
        // A real size-to-EOF mdat is not a trailer. Keep its final zeros as media.
        var openEnded = File.ReadAllBytes(front);
        int mdat = Find(openEnded, "mdat");
        Assert(mdat + BinaryPrimitives.ReadInt32BigEndian(openEnded.AsSpan(mdat)) == openEnded.Length, "front fixture");
        BinaryPrimitives.WriteInt32BigEndian(openEnded.AsSpan(mdat), 0);
        File.WriteAllBytes(path, [.. openEnded, .. new byte[21]]);
        Assert(!Mp4.HasCover(path), "read valid open-ended mdat");
        var untouched = Hash(path);
        try { Mp4.Save(path, Stamp.Read(path), jpg); throw new Exception("Cannot append after open-ended mdat"); }
        catch (IOException) { }
        Assert(Hash(path).SequenceEqual(untouched), "open-ended mdat preserved");
        Console.WriteLine("Whitespace, zeros and numeric trailers: round trips, rollback, 4 KiB limit and unsafe layouts passed.");
    }
    static void Large(string source, string target)
    {
        var b = File.ReadAllBytes(source);
        int i = Find(b, "moov");
        long skip = 12L * 1024 * 1024 * 1024;
        using var f = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Assert(DeviceIoControl(f.SafeFileHandle, 0x900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out int len, IntPtr.Zero), "sparse");
        f.Write(b, 0, i);
        f.Write(new byte[] { 0, 0, 0, 1, 102, 114, 101, 101 });
        var ext = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(ext, skip);
        f.Write(ext);
        f.Position = i + skip;
        f.Write(b.AsSpan(i));
        f.WriteByte(0);
    }
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "ui-digits")
        {
            WindowCheck.Run(Digits);
            return;
        }
        if (args.Length == 1 && args[0] is "ui" or "ui-zero" or "ui-front")
        {
            if (args[0] == "ui-front") WindowCheck.Run(ShortTrailer, true);
            else WindowCheck.Run(args[0] == "ui" ? Trailer : [0]);
            return;
        }
        var fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var root = Path.Combine(AppContext.BaseDirectory, "scratch");
        Directory.CreateDirectory(root);
        var tail = Path.Combine(fixtures, "tail.mp4");
        var front = Path.Combine(fixtures, "front.mp4");
        var f = Path.Combine(root, "interrupt.mp4");
        var jpg = Frame(tail, 6.2);
        var other = Frame(tail, 1.3);
        var wmv = Path.Combine(fixtures, "sample.wmv");
        if (args.Length == 1 && args[0] == "trailers")
        {
            CheckTrailers(root, tail, front, jpg, other);
            return;
        }
        if (args.Length == 0 || args[0] is "large" or "order")
        {
            CheckCoverOrder(root, tail, jpg, other);
            if (args.Contains("order")) return;
        }
        if (args.Length == 0 || args[0] is "large" or "formats")
        {
            CheckFormats(root, fixtures, jpg);
            if (args.Contains("formats")) return;
        }
        if (args.Length == 1 && args[0] == "ui-disguised")
        {
            WindowCheck.Run([], ts: true, disguised: true);
            return;
        }
        if (args.Length == 1 && args[0] == "mdta-thumb")
        {
            MdtaThumbnail(root);
            return;
        }
        if (args.Length == 1 && args[0] is "stop-mdta" or "recover-mdta")
        {
            InterruptMdta(root, jpg, args[0] == "stop-mdta");
            return;
        }
        if (args.Length == 1 && args[0] is "ui-mdta" or "ui-mdta-fallback")
        {
            WindowCheck.Run([], mdta: true, fallback: args[0] == "ui-mdta-fallback");
            return;
        }
        if (args.Length == 0 || args[0] is "large" or "mdta")
        {
            CheckMdta(root, jpg, other);
            if (args.Contains("mdta")) return;
        }
        if (args.Length == 1 && args[0] == "mkv-thumb")
        {
            MakeThumbnailProbe(root);
            return;
        }
        if (args.Length == 1 && args[0] is "stop-mkv" or "recover-mkv" or "stop-mkv-tail" or "recover-mkv-tail" or "stop-renamedmkv" or "recover-renamedmkv")
        {
            InterruptMkv(root, jpg, other, args[0].StartsWith("stop"), args[0].EndsWith("tail"), args[0].Contains("renamed"));
            return;
        }
        if (args.Length == 1 && args[0] == "ui-mkv")
        {
            WindowCheck.Run([], mkv: true);
            return;
        }
        if (args.Length == 0 || args[0] is "large" or "mkv")
        {
            CheckMkv(root, jpg, other);
            if (args.Contains("mkv")) return;
        }
        if (args.Length == 1 && args[0] is "ui-ts" or "ui-fragment")
        {
            WindowCheck.Run([], ts: args[0] == "ui-ts", fragment: args[0] == "ui-fragment");
            return;
        }
        if (args.Length == 0 || args[0] is "large" or "fragment" or "recycle")
        {
            CheckRemux(root, Path.Combine(fixtures, "dual.ts"), jpg, args.Contains("recycle"));
            if (args.Length != 0 && args[0] != "large") return;
        }
        if (args.Length == 1 && args[0] == "ui-avcts")
        {
            WindowCheck.Run([], ts: true, disguised: true, lateAvc: true);
            return;
        }
        if (args.Length == 0 || args[0] is "large" or "avcts")
        {
            CheckAvcTs(root, jpg);
            if (args.Contains("avcts")) return;
        }
        if (args.Length == 0 || args[0] is "large" or "ts")
        {
            CheckTs(root, Path.Combine(fixtures, "dual.ts"));
            if (args.Contains("ts")) return;
        }
        if (args.Length == 1 && args[0] is "stop-wmv" or "recover-wmv" or "stop-renamedwmv" or "recover-renamedwmv" or "stop-dualwmv" or "recover-dualwmv")
        {
            InterruptWmv(root, wmv, jpg, other, args[0].StartsWith("stop"), args[0].Contains("renamed"), args[0].Contains("dual"));
            return;
        }
        if (args.Length == 1 && args[0] is "ui-wmv" or "ui-dualwmv")
        {
            WindowCheck.Run([], wmv: true, dual: args[0] == "ui-dualwmv");
            return;
        }
        if (args.Length == 0 || args[0] is "wmv" or "large")
        {
            CheckWmv(root, wmv, jpg, other);
            CheckAsfIndexes(root, wmv, jpg, other);
            if (args.Contains("wmv")) return;
        }
        if (args.Length == 1 && args[0] != "large")
        {
            if (args[0].EndsWith("-renamedmp4")) f = Path.ChangeExtension(f, ".ts");
            byte[] original = args[0].Split('-').Last() switch
            {
                "digits" => [.. File.ReadAllBytes(tail), .. Digits],
                "digitsfront" => [.. File.ReadAllBytes(front), .. Digits],
                "trailer" => [.. File.ReadAllBytes(tail), .. Trailer],
                "zeros" => [.. File.ReadAllBytes(tail), .. new byte[4096]],
                "free" => [.. File.ReadAllBytes(front), .. Free, .. ShortTrailer],
                "media" => [.. File.ReadAllBytes(front), .. new byte[4096]],
                _ => File.ReadAllBytes(front)
            };
            if (args[0].StartsWith("stop", StringComparison.Ordinal))
            {
                File.WriteAllBytes(f, original);
                double stopAt = args[0] is "stop-free" or "stop-digitsfront" ? .58 : .78;
                Mp4.Save(f, Stamp.Read(f), jpg, p => { if (p == stopAt) Environment.Exit(42); });
            }
            else
            {
                Assert(VideoFile.Interrupted(f), "interrupt record");
                VideoFile.Recover(f);
                Assert(Hash(f).SequenceEqual(SHA256.HashData(original)), "interrupted recovery");
                Console.WriteLine("Interrupted write recovered, SHA-256 identical.");
            }
            return;
        }
        CheckTrailers(root, tail, front, jpg, other);
        foreach (var src in Directory.GetFiles(fixtures, "*.mp4"))
        {
            var sample = Path.Combine(root, "试验 clip.mp4");
            File.Copy(src, sample, true);
            byte[] picture;
            using (var dec = new Decoder(sample))
            {
                var start = dec.At(dec.Duration * .4);
                picture = Decoder.Encode(start.Image);
                Console.WriteLine($"{Path.GetFileName(src)} {start.Image.PixelWidth}x{start.Image.PixelHeight}, {dec.Fps:F2} fps");
                foreach (int n in new[] { 1, 5, 10 })
                {
                    var next = dec.Step(n);
                    var back = dec.Step(-n);
                    Assert(Math.Abs((next.Time - start.Time) * dec.Fps - n) < .25, "step " + n);
                    Assert(Math.Abs(back.Time - start.Time) * dec.Fps < .25, "back " + n);
                }
            }
            byte[] Data()
            {
                var bytes = File.ReadAllBytes(sample);
                int at = Find(bytes, "mdat");
                return SHA256.HashData(bytes.AsSpan(at, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(at))));
            }
            var data = Data();
            Mp4.Save(sample, Stamp.Read(sample), picture);
            Assert(data.SequenceEqual(Data()), "media after add");
            Assert(File.ReadAllBytes(sample).AsSpan().IndexOf(picture) >= 0, "embedded JPEG");
            Mp4.Save(sample, Stamp.Read(sample), null);
            Assert(data.SequenceEqual(Data()), "media after remove");
        }
        var damaged = Path.Combine(root, "truncated.mp4");
        File.WriteAllBytes(damaged, File.ReadAllBytes(tail)[..200]);
        var initial = Hash(damaged);
        try
        {
            Mp4.Save(damaged, Stamp.Read(damaged), jpg);
            throw new Exception("Should reject truncated movie");
        }
        catch (InvalidDataException) { }
        Assert(Hash(damaged).SequenceEqual(initial), "truncated file unchanged");
        foreach (var src in new[] { tail, front })
        {
            var t = Path.Combine(root, "write-test.mp4");
            File.Copy(src, t, true);
            var h = Hash(t);
            foreach (double when in new[] { .35, .78, .98 })
            {
                try
                {
                    Mp4.Save(t, Stamp.Read(t), jpg, p => { if (p == when) throw new IOException("Injected"); });
                    throw new Exception("Should fail");
                }
                catch (IOException) { }
                Assert(h.SequenceEqual(Hash(t)) && !VideoFile.Interrupted(t), "rollback " + when);
            }
            using (var held = new FileStream(t, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try
                {
                    Mp4.Save(t, Stamp.Read(t), jpg);
                    throw new Exception("Should fail if locked");
                }
                catch (IOException) { }
            }
            var old = Stamp.Read(t);
            File.SetLastWriteTimeUtc(t, old.Changed.AddMinutes(-1));
            try
            {
                Mp4.Save(t, old, jpg);
                throw new Exception("Should fail if stamp changed");
            }
            catch (IOException) { }
            Assert(h.SequenceEqual(Hash(t)), "unchanged original");
            bool moved = Mp4.Save(t, Stamp.Read(t), jpg);
            Assert(moved == (src == front), "move");
            long bytes = Stamp.Read(t).Length;
            for (int j = 0; j < 6; j++)
            {
                Mp4.Save(t, Stamp.Read(t), j % 2 == 0 ? other : jpg);
                Assert(Mp4.HasCover(t), "cover presence");
            }
            Assert(Stamp.Read(t).Length == bytes, "no growth");
            Mp4.Save(t, Stamp.Read(t), null);
            Assert(!Mp4.HasCover(t), "removal");
            Assert(Frame(t, 6.2).SequenceEqual(jpg), "video unchanged");
            Console.WriteLine($"Passed: moved={moved}, rollback, locking, stale file, repeat x6, restore and decode.");
        }
        var padded = Path.Combine(root, "padding.mp4");
        byte[] pad = File.ReadAllBytes(front);
        int index = Find(pad, "moov"), end = index + BinaryPrimitives.ReadInt32BigEndian(pad.AsSpan(index));
        var wider = new byte[pad.Length + 8192];
        pad.AsSpan(0, end).CopyTo(wider);
        BinaryPrimitives.WriteInt32BigEndian(wider.AsSpan(end), 8192);
        "free"u8.CopyTo(wider.AsSpan(end + 4));
        pad.AsSpan(end).CopyTo(wider.AsSpan(end + 8192));
        int stco = Find(wider, "stco") + 16;
        BinaryPrimitives.WriteInt32BigEndian(wider.AsSpan(stco), BinaryPrimitives.ReadInt32BigEndian(wider.AsSpan(stco)) + 8192);
        foreach (byte[] suffix in new byte[][] { [], Trailer, new byte[4096] })
        {
            File.WriteAllBytes(padded, [.. wider, .. suffix]);
            foreach (var cover in new byte[]?[] { jpg, jpg, other, null })
            {
                Assert(!Mp4.Save(padded, Stamp.Read(padded), cover), "use adjacent free only");
                var bytes = File.ReadAllBytes(padded);
                Assert(bytes.Length == wider.Length + suffix.Length && bytes.AsSpan(wider.Length).SequenceEqual(suffix), "distant suffix untouched");
                Assert(bytes.AsSpan(end + 8192, pad.Length - end).SequenceEqual(pad.AsSpan(end)), "in-place media untouched");
            }
        }
        Assert(Frame(padded, 6.2).SequenceEqual(jpg), "padded video decode");
        Console.WriteLine("Padded front index preserved and video verified.");
        if (!args.Contains("large"))
            return;
        var big = Path.Combine(root, "sparse-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            Large(tail, big);
            var proc = Process.GetCurrentProcess().Handle;
            var stamp = Stamp.Read(big);
            GetProcessIoCounters(proc, out var io1);
            var timer = Stopwatch.StartNew();
            Mp4.Save(big, stamp, jpg);
            timer.Stop();
            GetProcessIoCounters(proc, out var io2);
            Console.WriteLine($"Sparse test: {stamp.Length} bytes; {io2.read - io1.read} read; {io2.write - io1.write} written; {timer.Elapsed.TotalMilliseconds:F1} ms");
            Assert(Mp4.HasCover(big) && io2.write - io1.write < 1024 * 1024, "large file");
        }
        finally { if (File.Exists(big)) File.Delete(big); }
    }
}

