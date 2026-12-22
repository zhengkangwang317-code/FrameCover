using System.IO;
using System.Diagnostics;
namespace FrameCover;

static partial class Check
{
    static string[] StreamHashes(string path, int count = 3)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-v", "error", "-nostdin", "-i", path, "-map", "0:V", "-map", "0:a?", "-f", "streamhash", "-hash", "sha256", "-" })
            start.ArgumentList.Add(arg);
        using var child = Process.Start(start)!;
        var hashes = child.StandardOutput.ReadToEnd().Split('\n').Where(s => s.Length > 0 && char.IsDigit(s[0])).ToArray();
        child.WaitForExit();
        Assert(child.ExitCode == 0 && hashes.Length == count, "decode all streams");
        return hashes;
    }
    static void CheckTs(string root, string fixture)
    {
        var path = Path.Combine(root, "无损 双音轨 " + Guid.NewGuid().ToString("N") + ".TS");
        var output = Path.ChangeExtension(path, ".mp4");
        var original = File.ReadAllBytes(fixture);
        File.Copy(fixture, path, true);
        var stamp = Stamp.Read(path);
        Assert(VideoFile.IsFolderCandidate(path) && !VideoFile.HasCover(path), "TS open");
        byte[] jpeg;
        using (var player = new Decoder(path))
        {
            var start = player.At(2.0);
            jpeg = Decoder.Encode(start.Image);
            foreach (int n in new[] { 1, 5, 10 })
            {
                var next = player.Step(n);
                var back = player.Step(-n);
                Assert(Math.Abs((next.Time - start.Time) * 25 - n) < .3 && Math.Abs(back.Time - start.Time) < .01, "TS frame step");
            }
        }
        void Export(Action<double>? progress = null, CancellationToken token = default) =>
            Remux.Save(path, output, Stamp.Read(path), jpeg, progress ?? (_ => { }), token);
        void Reject(Action test)
        {
            try { test(); throw new Exception("Unexpected TS success"); }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (OperationCanceledException) { }
        }
        foreach (double cutoff in new[] { .15, .5, .90, .99 })
        {
            using var cts = new CancellationTokenSource();
            Reject(() => Export(p => { if (p >= cutoff) cts.Cancel(); }, cts.Token));
            Assert(cts.IsCancellationRequested && !File.Exists(output) && Stamp.Read(path) == stamp, "TS cancellation");
        }
        using (var held = File.OpenRead(path)) Reject(() => Export());
        Reject(() => Remux.Save(path, output, stamp with { Length = stamp.Length + 1 }, jpeg, _ => { }, default));
        Reject(() => Export(p => { if (p == .99) File.WriteAllText(output, "reserved"); }));
        Assert(File.ReadAllText(output) == "reserved", "TS racing destination");
        Reject(() => Export());
        Assert(File.ReadAllText(output) == "reserved", "TS existing destination");
        File.Delete(output);
        foreach (var invalid in new byte[][] { original[..^1], new byte[1880], original.ToArray() })
        {
            if (invalid.Length == original.Length) invalid[188 * 200 + 3] |= 0x80;
            File.WriteAllBytes(path, invalid);
            Reject(() => Export());
            Assert(!File.Exists(output) && File.ReadAllBytes(path).SequenceEqual(invalid), "TS invalid source");
        }
        File.Copy(fixture, path, true);
        Export();
        Assert(File.ReadAllBytes(path).SequenceEqual(original), "TS preserved");
        Assert(Mp4.HasCover(output) && File.ReadAllBytes(output).AsSpan().IndexOf(jpeg) >= 0, "TS chosen picture");
        // Seeks may round to adjacent frames across time bases. Compare the
        // complete decoded video stream and both audio streams in playback order.
        Assert(StreamHashes(path).SequenceEqual(StreamHashes(output)), "TS decoded video and audio match");
        File.Delete(output);
        void Generate(params string[] options)
        {
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true
            };
            string[] args = ["-nostdin", "-v", "error", "-i", fixture, .. options, "-f", "mpegts", "-y", path];
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var proc = Process.Start(start)!;
            proc.WaitForExit();
            Assert(proc.ExitCode == 0, "generate TS");
        }
        void Unsupported(string reason)
        {
            var hash = Hash(path);
            try { Export(); throw new Exception("Unexpected success for " + reason); }
            catch (InvalidDataException ex) when (ex.Message.Contains(reason)) { }
            Assert(!File.Exists(output) && Hash(path).SequenceEqual(hash), "TS reject " + reason);
        }
        Generate("-map", "0", "-c", "copy", "-program", "program_num=1:st=0:st=1", "-program", "program_num=2:st=2");
        Unsupported("多个节目");
        Generate("-f", "data", "-i", fixture, "-map", "0", "-map", "1:d", "-c", "copy");
        Unsupported("数据轨");
        Generate("-map", "0:v", "-c:v", "libx265", "-x265-params", "log-level=error:pools=1", "-t", "2");
        Export();
        Assert(StreamHashes(path, 1).SequenceEqual(StreamHashes(output, 1)), "HEVC no audio");
        File.Delete(output);
        File.Delete(path);
        Assert(!Directory.EnumerateFiles(root, ".framecover-*.part.mp4").Any(), "TS staging cleanup");
        Console.WriteLine("TS dual audio, frame steps, JPEG, original, cancellation, stale input, malformed packets and no overwrite passed.");
    }
}
