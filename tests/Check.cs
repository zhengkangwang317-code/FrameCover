using System;
using System.IO;
using System.Diagnostics;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
namespace FrameCover;

static class Check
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
    }
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "ui")
        {
            WindowCheck.Run();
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
        if (args.Length == 1 && args[0] != "large")
        {
            if (args[0] == "stop")
            {
                File.Copy(front, f, true);
                Mp4.Save(f, Stamp.Read(f), jpg, p => { if (p == .78) Environment.Exit(42); });
            }
            else
            {
                Assert(Mp4.Interrupted(f), "interrupt record");
                Mp4.Recover(f);
                Assert(Hash(f).SequenceEqual(Hash(front)), "interrupted recovery");
                Console.WriteLine("Interrupted write recovered, SHA-256 identical.");
            }
            return;
        }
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
                Assert(h.SequenceEqual(Hash(t)) && !Mp4.Interrupted(t), "rollback " + when);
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
        File.WriteAllBytes(padded, wider);
        Assert(!Mp4.Save(padded, Stamp.Read(padded), jpg) && new FileInfo(padded).Length == wider.Length, "free padding");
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

