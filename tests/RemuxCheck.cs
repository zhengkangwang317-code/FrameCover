using System.IO;
using System.Diagnostics;
namespace FrameCover;

static partial class Check
{
    internal static void MakeFragment(string fixture, string path)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (string arg in new[] { "-nostdin", "-v", "error", "-y", "-i", fixture, "-map", "0", "-c", "copy",
            "-bsf:a", "aac_adtstoasc", "-movflags", "frag_keyframe+delay_moov+default_base_moof+separate_moof", "-frag_duration", "800000", path })
            start.ArgumentList.Add(arg);
        using var child = Process.Start(start)!;
        child.WaitForExit();
        Assert(child.ExitCode == 0, "generate fMP4");
    }

    static void CheckRemux(string root, string fixture, byte[] jpeg, bool real)
    {
        foreach (var ext in new[] { ".mp4", ".ts" })
        {
            bool ts = ext == ".ts";
            string path = Path.Combine(root, "FrameCover-test-" + Guid.NewGuid().ToString("N") + ext);
            if (ts) File.Copy(fixture, path);
            else MakeFragment(fixture, path);
            var stamp = Stamp.Read(path);
            var bytes = File.ReadAllBytes(path);
            var streams = StreamHashes(path);
            var output = Remux.OutputName(path);
            Assert(VideoFile.NeedsRemux(path), "remux detection");
            if (!ts)
            {
                try { Mp4.Save(path, stamp, jpeg); throw new Exception("In-place fMP4 accepted"); }
                catch (InvalidDataException) { }
                Assert(File.ReadAllBytes(path).SequenceEqual(bytes), "plain MP4 writer rejected fMP4");
            }
            void CheckNew(string name)
            {
                Assert(!VideoFile.NeedsRemux(name) && Mp4.HasCover(name), "ordinary MP4 with artwork");
                Assert(File.ReadAllBytes(name).AsSpan().IndexOf(jpeg) >= 0, "exact chosen artwork");
                Assert(streams.SequenceEqual(StreamHashes(name)), "decoded audio/video SHA-256");
            }
            string? Convert(bool overwrite, Func<string, bool>? send = null) =>
                Remux.Save(path, output, stamp, jpeg, _ => { }, default, overwrite, send);
            if (real)
            {
                Console.WriteLine("Synthetic recycle check " + Path.GetFileName(path) + " " +
                    System.Convert.ToHexString(Hash(path)));
                Assert(Convert(true) == null, "Windows Recycle Bin");
                Assert(ts ? !File.Exists(path) : !File.Exists(output), "published under correct name");
                CheckNew(ts ? output : path);
                File.Delete(ts ? output : path);
                continue;
            }
            if (!ts)
            {
                using var token = new CancellationTokenSource();
                try
                {
                    Remux.Save(path, output, stamp, jpeg, p => { if (p >= .99) token.Cancel(); },
                        token.Token, true, _ => throw new Exception("recycled after cancel"));
                    throw new Exception("cancel failed");
                }
                catch (OperationCanceledException) { }
                Assert(!File.Exists(output) && File.ReadAllBytes(path).SequenceEqual(bytes), "late cancel");
                File.WriteAllBytes(path, bytes[..^3]);
                try { VideoFile.NeedsRemux(path); throw new Exception("accepted truncated fragment"); }
                catch (InvalidDataException) { }
                File.WriteAllBytes(path, bytes);
                stamp = Stamp.Read(path);
            }
            Assert(Convert(false) == null && File.ReadAllBytes(path).SequenceEqual(bytes), "keep source");
            CheckNew(output);
            File.Delete(output);
            foreach (bool disappear in new[] { false, true })
            {
                bool called = false;
                var notice = Convert(true, p =>
                {
                    called = true;
                    if (disappear) File.Delete(p); // only this freshly generated test file
                    return false;
                });
                Assert(called && notice != null && File.ReadAllBytes(path).SequenceEqual(bytes),
                    $"recycle failure restores original (called={called}, disappear={disappear}, warning={notice != null})");
                CheckNew(output);
                File.Delete(output);
            }
            var bin = path + ".test-bin";
            Assert(Convert(true, p => { File.Move(p, bin); return true; }) == null, "successful overwrite");
            Assert(File.ReadAllBytes(bin).SequenceEqual(bytes), "recycled original identical");
            Assert(ts ? !File.Exists(path) : !File.Exists(output), "overwrite result name");
            CheckNew(ts ? output : path);
            File.Delete(bin);
            File.Delete(ts ? output : path);
        }
        Console.WriteLine("Fragmented MP4 and TS remux checks passed.");
    }
}
