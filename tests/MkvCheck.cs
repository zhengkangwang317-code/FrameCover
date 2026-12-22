using System.Diagnostics;
using System.IO;
using System.Text.Json;
namespace FrameCover;

static partial class Check
{
    static string MkvTool(string name, params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, name + ".exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var p = Process.Start(start)!;
        var errors = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception(errors.GetAwaiter().GetResult());
        return output;
    }
    static void MakeThumbnailProbe(string root)
    {
        string path = Path.Combine(root, "mkv-thumb-" + Guid.NewGuid().ToString("N") + ".mkv");
        string cover = path + ".jpg";
        MkvTool("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=c=red:s=320x180:d=3:r=25", "-c:v", "libx264", path);
        MkvTool("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=c=blue:s=320x180", "-frames:v", "1", cover);
        Mkv.Save(path, Stamp.Read(path), File.ReadAllBytes(cover));
        File.Delete(cover);
        Console.WriteLine(path);
    }
    internal static void MakeMkv(string path, bool extra = true)
    {
        var src = Path.Combine(AppContext.BaseDirectory, "fixtures", "dual.ts");
        if (!extra)
        {
            MkvTool("ffmpeg", "-v", "error", "-y", "-i", src, "-map", "0:v", "-c", "copy", path);
            return;
        }
        string text = path + ".srt", meta = path + ".ffmeta";
        File.WriteAllText(text, "1\n00:00:00,000 --> 00:00:04,000\nSubtitle test\n");
        File.WriteAllText(meta, ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=4200\ntitle=Chapter One\n");
        try
        {
            string font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
            MkvTool("ffmpeg", "-v", "error", "-y", "-i", src, "-i", text, "-f", "ffmetadata", "-i", meta,
                "-map", "0", "-map", "1:s", "-map_chapters", "2", "-c", "copy", "-bsf:a", "aac_adtstoasc",
                "-attach", font, "-metadata:s:t:0", "mimetype=application/x-truetype-font",
                "-metadata:s:t:0", "filename=TestFont.ttf", path);
        }
        finally { File.Delete(text); File.Delete(meta); }
    }

    static string MkvProbe(string path, bool cover)
    {
        string json = MkvTool("ffprobe", "-v", "error", "-show_chapters", "-show_data_hash", "sha256",
            "-show_entries", "stream=codec_name,extradata_hash:stream_tags=filename,language,mimetype:stream_disposition=attached_pic",
            "-of", "json", path);
        using var doc = JsonDocument.Parse(json);
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToList();
        var chapters = doc.RootElement.GetProperty("chapters").ToString();
        Assert(chapters.Contains("Chapter One") && json.Contains("TestFont.ttf") && json.Contains("extradata_hash") &&
            json.Contains("subrip") && streams.Count == (cover ? 6 : 5), "MKV chapters, font and subtitle");
        Assert(json.Contains("cover.jpg") == cover, "MKV indexed JPEG attachment");
        string subtitle = MkvTool("ffmpeg", "-v", "error", "-i", path, "-map", "0:s", "-c", "copy", "-f", "srt", "pipe:1");
        Assert(subtitle.Contains("Subtitle test"), "MKV subtitle payload");
        return chapters + subtitle + string.Join("", streams.Where(s => !s.ToString().Contains("cover.jpg")));
    }
    static void CheckMkv(string root, byte[] jpeg, byte[] other)
    {
        string path = Path.Combine(root, "封面 多轨 " + Guid.NewGuid().ToString("N") + ".MKV");
        void Reject(Action act)
        {
            try { act(); throw new Exception("Unsafe MKV accepted"); }
            catch (Exception err) when (err is IOException or InvalidDataException) { }
        }
        foreach (bool extra in new[] { false, true })
        {
            MakeMkv(path, extra);
            var before = Stamp.Read(path);
            byte[] original = File.ReadAllBytes(path);
            Assert(VideoFile.IsFolderCandidate(path) && !VideoFile.HasCover(path) && !VideoFile.NeedsRemux(path), "MKV dispatch");
            string metadata = extra ? MkvProbe(path, false) : "";
            int tracks = extra ? 3 : 1;
            var decoded = StreamHashes(path, tracks);
            using (var held = File.OpenRead(path)) Reject(() => Mkv.Save(path, before, jpeg));
            Reject(() => Mkv.Save(path, before with { Length = 1 }, jpeg));
            Reject(() => Mkv.Save(path, before, jpeg, expectedId: "replaced"));
            Reject(() => Mkv.Save(path, before, [1, 2, 3]));
            Assert(File.ReadAllBytes(path).SequenceEqual(original), "MKV guards");
            void FailAt(double at, byte[]? picture)
            {
                byte[] hash = Hash(path);
                Reject(() => Mkv.Save(path, Stamp.Read(path), picture, p => { if (p >= at) throw new IOException("test"); }));
                Assert(!VideoFile.Interrupted(path) && Hash(path).SequenceEqual(hash), "MKV exact rollback");
            }
            foreach (var point in new[] { .35, .4, .6, .78, .98 }) FailAt(point, jpeg);
            long allocated = 0;
            for (int n = 0; n < 3; n++)
            {
                foreach (var picture in new[] { jpeg, other })
                {
                    Mkv.Save(path, Stamp.Read(path), picture);
                    Assert(VideoFile.HasCover(path) && !VideoFile.Interrupted(path), "MKV complete save");
                    using var f = File.OpenRead(path);
                    Assert(new Matroska(f).Picture!.SequenceEqual(picture), "selected JPEG");
                }
                if (n == 0)
                {
                    if (extra) Assert(metadata == MkvProbe(path, true), "metadata and font unchanged");
                    Assert(StreamHashes(path, tracks).SequenceEqual(decoded), "decoded video and audio match");
                    using (var player = new Decoder(path))
                    {
                        var frame = player.At(1.0);
                        Assert(player.Step(5).Time > frame.Time && player.Fps > 1, "real video preview with cover");
                    }
                    FailAt(.78, null);
                    FailAt(.98, jpeg);
                }
                Mkv.Save(path, Stamp.Read(path), null);
                Assert(!VideoFile.HasCover(path), "MKV reset");
                long size = new FileInfo(path).Length;
                if (n == 0) allocated = size;
                else Assert(size == allocated, "MKV reuses the original allocation");
            }
            if (extra) Assert(metadata == MkvProbe(path, false), "only artwork removed");
            Assert(StreamHashes(path, tracks).SequenceEqual(decoded), "MKV reset streams");
            if (!extra) Assert(allocated <= original.Length + Math.Max(jpeg.Length, other.Length) + 2048, "bounded growth");
            foreach (byte[] broken in new[] { original[..^1], original[..50], new byte[128], original.ToArray() })
            {
                if (broken.Length == original.Length) broken[60] ^= 1;
                File.WriteAllBytes(path, broken);
                Reject(() => Mkv.Save(path, Stamp.Read(path), jpeg));
                Assert(File.ReadAllBytes(path).SequenceEqual(broken) && !VideoFile.Interrupted(path), "bad MKV rejected");
            }
            File.Delete(path);
        }
        // Independently muxed, CRC-free PNG artwork, then an ambiguous pair.
        string png = path + ".png";
        var src = Path.Combine(AppContext.BaseDirectory, "fixtures", "dual.ts");
        MkvTool("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=c=blue:s=320x180", "-frames:v", "1", png);
        foreach (bool duplicate in new[] { false, true })
        {
            string[] duplicateArgs = duplicate ? ["-attach", png, "-metadata:s:t:1", "mimetype=image/png",
                "-metadata:s:t:1", "filename=cover_land.png"] : [];
            MkvTool("ffmpeg", ["-v", "error", "-y", "-i", src, "-map", "0:v", "-c", "copy",
                "-attach", png, "-metadata:s:t:0", "mimetype=image/png", "-metadata:s:t:0", "filename=cover.png",
                .. duplicateArgs, "-write_crc32", "0", path]);
            if (duplicate)
            {
                var unchanged = Hash(path);
                Reject(() => Mkv.Save(path, Stamp.Read(path), jpeg));
                Assert(Hash(path).SequenceEqual(unchanged), "multiple covers refused");
            }
            else
            {
                Assert(Mkv.HasCover(path), "existing PNG");
                Mkv.Save(path, Stamp.Read(path), jpeg);
                using var f = File.OpenRead(path);
                Assert(new Matroska(f).Picture!.SequenceEqual(jpeg), "existing PNG replaced");
            }
        }
        File.Delete(png);
        File.Delete(path);
        Console.WriteLine("MKV JPEG, PNG, removal, multi-audio, chapters, font, subtitle, locks, CRC and rollback passed.");
    }
    static void InterruptMkv(string root, byte[] jpeg, byte[] other, bool stop, bool tail, bool renamed)
    {
        string path = Path.Combine(root, tail ? "interrupt-tail.mkv" : "interrupt.mkv");
        string fixture = path;
        if (renamed) path = Path.Combine(root, "interrupt-mkv.wmv");
        if (stop)
        {
            MakeMkv(fixture, !tail);
            if (renamed) File.Move(fixture, path, true);
            if (!tail) Mkv.Save(path, Stamp.Read(path), other);
            File.WriteAllBytes(path + ".sha256", Hash(path));
            Mkv.Save(path, Stamp.Read(path), jpeg, p => { if (p >= (tail ? .4 : .78)) Environment.Exit(42); });
        }
        else
        {
            Assert(VideoFile.Interrupted(path), "MKV pending journal");
            string record = VideoFile.RecordPath(path);
            byte[] saved = File.ReadAllBytes(record), original = Hash(path);
            var broken = saved.ToArray();
            broken[^1] ^= 1;
            File.WriteAllBytes(record, broken);
            try { VideoFile.Recover(path); throw new Exception("Bad journal accepted"); }
            catch (IOException) { }
            Assert(VideoFile.Interrupted(path) && Hash(path).SequenceEqual(original), "refuse damaged journal");
            File.WriteAllBytes(record, saved);
            VideoFile.Recover(path);
            Assert(!VideoFile.Interrupted(path) && File.ReadAllBytes(path + ".sha256").SequenceEqual(Hash(path)), "MKV exact recovery");
            Console.WriteLine("MKV interrupted write recovered, SHA-256 identical.");
            File.Delete(path);
            File.Delete(path + ".sha256");
        }
    }
}
