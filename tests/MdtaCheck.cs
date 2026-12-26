using System.Buffers.Binary;
using System.IO;
namespace FrameCover;

static partial class Check
{
    static void MdtaThumbnail(string root)
    {
        string path = Path.Combine(root, "mdta-" + Guid.NewGuid().ToString("N") + ".mp4");
        string image = path + ".jpg";
        MkvTool("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=c=red:s=320x180:d=3:r=25",
            "-c:v", "libx264", "-metadata", "com.apple.quicktime.artwork=Artwork text only",
            "-metadata", "custom_test=TEST123", "-movflags", "use_metadata_tags", path);
        MkvTool("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=c=blue:s=320x180", "-frames:v", "1", image);
        Mp4.Save(path, Stamp.Read(path), File.ReadAllBytes(image));
        File.Delete(image);
        Console.WriteLine(path);
    }
    static int SizeAt(byte[] b, int at) => BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(at));
    static void PutSize(byte[] b, int at, int n) => BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(at), n);

    internal static void MakeMdta(string file, string mode)
    {
        string flags = mode switch
        {
            "front" or "open" => "+faststart",
            "fragment" => "+empty_moov+frag_keyframe+default_base_moof",
            _ => ""
        };
        string[] codec = mode == "hevc" ? ["-c:v", "libx265", "-x265-params", "log-level=error:pools=1"] : ["-c:v", "libx264"];
        string[] fields = Enumerable.Range(1, 9).SelectMany(i => new[] { "-metadata", $"custom_{i}=sample-{i}" }).ToArray();
        MkvTool("ffmpeg", ["-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=256x144:rate=25:duration=3",
            "-f", "lavfi", "-i", "sine=frequency=660:duration=3", .. codec, "-c:a", "aac", "-movflags", "use_metadata_tags" + flags,
            "-metadata", "title=中文测试", "-metadata", "com.apple.quicktime.artwork=Artwork text only", .. fields, file]);
        var b = File.ReadAllBytes(file);
        if (mode == "open")
        {
            int mdat = Find(b, "mdat");
            Assert(mdat + SizeAt(b, mdat) == b.Length, "open-ended mdat fixture");
            PutSize(b, mdat, 0);
        }
        if (mode == "outer")
        {
            int movie = Find(b, "moov"), user = Find(b, "udta"), meta = Find(b, "meta");
            Assert(meta == user + 8 && meta + SizeAt(b, meta) == b.Length, "file-level fixture");
            PutSize(b, movie, user - movie);
            b = [.. b[..user], .. b[meta..]];
        }
        if (mode == "front") b = [.. b, .. ShortTrailer];
        File.WriteAllBytes(file, b);
    }

    static byte[] KeyedBox(string path)
    {
        using var input = File.OpenRead(path);
        return Mp4.InspectRemux(input, true).Mdta ?? throw new Exception("Missing mdta");
    }
    static void CheckMdta(string root, byte[] jpeg, byte[] other)
    {
        var path = Path.Combine(root, "标签 " + Guid.NewGuid().ToString("N") + ".mp4");
        void Reject(Action act)
        {
            try { act(); throw new Exception("Unexpected mdta success"); }
            catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException) { }
        }
        foreach (string mode in new[] { "tail", "front", "hevc", "open", "outer", "fragment" })
        {
            MakeMdta(path, mode);
            if (mode is "outer" or "fragment")
            {
                using var append = File.Open(path, FileMode.Append, FileAccess.Write);
                append.Write(Digits);
            }
            var original = File.ReadAllBytes(path);
            byte[] meta = KeyedBox(path);
            Assert(original.AsSpan().IndexOf(meta) >= 0, "original metadata");
            var streams = StreamHashes(path, 2);
            bool fallback = mode is "open" or "outer" or "fragment";
            Assert(VideoFile.NeedsRemux(path) == fallback, "routing " + mode);
            string output = fallback ? Remux.OutputName(path) : path;
            if (fallback)
            {
                Reject(() => Mp4.Save(path, Stamp.Read(path), jpeg));
                using var cts = new CancellationTokenSource();
                Reject(() => Remux.Save(path, output, Stamp.Read(path), jpeg, p => { if (p >= .99) cts.Cancel(); }, cts.Token, true));
                Assert(cts.IsCancellationRequested && !File.Exists(output), "cancel " + mode);
                Remux.Save(path, output, Stamp.Read(path), jpeg, _ => { }, default);
                Assert(File.ReadAllBytes(path).SequenceEqual(original), "fallback source untouched");
                if (mode is "outer" or "fragment")
                    Assert(File.ReadAllBytes(output).AsSpan().EndsWith(Digits), "remux preserves numeric trailer");
            }
            else
            {
                Assert(!Mp4.HasCover(path), "text is not a cover");
                Reject(() => Mp4.Save(path, Stamp.Read(path), jpeg, expectedId: "changed"));
                foreach (double stage in new[] { .35, .78, .98 })
                {
                    Reject(() => Mp4.Save(path, Stamp.Read(path), jpeg, p => { if (p >= stage) throw new IOException(); }));
                    Assert(File.ReadAllBytes(path).SequenceEqual(original) && !VideoFile.Interrupted(path), "mdta rollback");
                }
                bool moved = Mp4.Save(path, Stamp.Read(path), jpeg);
                Assert(moved == (mode == "front"), "mdta placement " + mode);
                int media = Find(original, "mdat");
                var edited = File.ReadAllBytes(path);
                Assert(edited.AsSpan(media, SizeAt(original, media)).SequenceEqual(original.AsSpan(media, SizeAt(original, media))), "unchanged mdat");
                if (mode == "front") Assert(edited.AsSpan().EndsWith(ShortTrailer), "trailer");
            }
            Assert(Mp4.HasExactCover(output, jpeg) && KeyedBox(output).SequenceEqual(meta), "exact mdta and artwork");
            string probe = MkvTool("ffprobe", "-v", "error", "-show_entries",
                "format_tags=custom_9,com.apple.quicktime.artwork:stream_disposition=attached_pic", "-of", "compact", output);
            // FFprobe hides textual QuickTime artwork even on the original.
            // Check those bytes directly and use the probe for the other fields.
            Assert(probe.Contains("attached_pic=1") && probe.Contains("sample-9") &&
                meta.AsSpan().IndexOf("Artwork text only"u8) >= 0, "metadata still readable");
            if (mode == "fragment")
            {
                // FFmpeg exposes the final AAC frame's padding in the empty-moov
                // input but honors the short last packet in ordinary MP4.
                string Compressed(string file) => MkvTool("ffmpeg", "-v", "error", "-i", file, "-map", "0:V",
                    "-map", "0:a", "-c", "copy", "-f", "streamhash", "-hash", "sha256", "-");
                string Clock(string file) => MkvTool("ffprobe", "-v", "error", "-select_streams", "a",
                    "-show_entries", "stream=time_base,start_pts,duration_ts", "-of", "compact", file);
                string samples = MkvTool("ffmpeg", "-v", "error", "-i", path, "-map", "0:a", "-af", "atrim=end_sample=133324",
                    "-f", "streamhash", "-hash", "sha256", "-");
                var decoded = StreamHashes(output, 2);
                Assert(Compressed(path) == Compressed(output) && Clock(path) == Clock(output) && streams[0] == decoded[0]
                    && samples.Contains(decoded[1][1..]) && decoded[1].Contains("266648,"), "AAC duration, payload and decoded samples");
            }
            else Assert(StreamHashes(output, 2).SequenceEqual(streams), "decoded audio/video " + mode);
            Mp4.Save(output, Stamp.Read(output), other);
            Assert(Mp4.HasExactCover(output, other) && KeyedBox(output).SequenceEqual(meta), "replace");
            Mp4.Save(output, Stamp.Read(output), null);
            Assert(!Mp4.HasCover(output) && KeyedBox(output).SequenceEqual(meta), "remove");
            if (fallback) File.Delete(output);
            if (mode == "tail")
            {
                foreach (int at in new[] { Find(original, "keys") + 12, Find(original, "keys") + 16, Find(original, "ilst") + 12 })
                {
                    byte[] invalid = original.ToArray();
                    PutSize(invalid, at, int.MaxValue);
                    File.WriteAllBytes(path, invalid);
                    Reject(() => Mp4.Save(path, Stamp.Read(path), jpeg));
                    Reject(() => Remux.Save(path, Remux.OutputName(path), Stamp.Read(path), jpeg, _ => { }, default));
                    Assert(File.ReadAllBytes(path).SequenceEqual(invalid) && !VideoFile.Interrupted(path), "invalid mdta untouched");
                }
            }
            File.Delete(path);
            Console.WriteLine("mdta " + mode + " passed");
        }
    }

    static void InterruptMdta(string root, byte[] jpeg, bool stop)
    {
        string path = Path.Combine(root, "interrupt-mdta.mp4");
        if (stop)
        {
            MakeMdta(path, "front");
            File.WriteAllBytes(path + ".sha256", Hash(path));
            Mp4.Save(path, Stamp.Read(path), jpeg, p => { if (p == .58) Environment.Exit(42); });
        }
        else
        {
            Assert(VideoFile.Interrupted(path), "mdta journal");
            VideoFile.Recover(path);
            Assert(!VideoFile.Interrupted(path) && File.ReadAllBytes(path + ".sha256").SequenceEqual(Hash(path)), "mdta exact recovery");
            File.Delete(path);
            File.Delete(path + ".sha256");
            Console.WriteLine("mdta interrupted write recovered, SHA-256 identical.");
        }
    }
}
