using System.IO;
namespace FrameCover;

static partial class Check
{
    static void CheckFormats(string root, string fixtures, byte[] jpeg)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        string Local(string name) => Path.Combine(dir, name);
        string Fixture(string name) => Path.Combine(fixtures, name);
        void Reject(Action action)
        {
            try { action(); throw new Exception("Unsafe format accepted"); }
            catch (InvalidDataException) { }
            catch (IOException) { }
        }

        var ts = Local("renamed.MP4");
        File.Copy(Fixture("dual.ts"), ts);
        byte[] original = File.ReadAllBytes(ts);
        Assert(VideoFile.Detect(ts) == VideoFormat.Ts && VideoFile.NeedsRemux(ts), "TS in MP4");
        using (var stream = File.OpenRead(ts))
        {
            stream.Position = 21;
            Assert(VideoFile.Detect(stream) == VideoFormat.Ts && stream.Position == 21, "non-destructive detection");
        }
        Reject(() => Mp4.Save(ts, Stamp.Read(ts), jpeg));
        var reserved = Remux.OutputName(ts);
        File.WriteAllText(reserved, "reserved");
        var output = Remux.OutputName(ts);
        string? Export(bool replace, VideoFormat expected = VideoFormat.Ts) =>
            Remux.Save(ts, output, Stamp.Read(ts), jpeg, _ => { }, default, replace,
                recycle: p => { File.Move(p, Local("original.bin")); return true; }, expectedFormat: expected);
        Reject(() => Export(true, VideoFormat.Mp4));
        Assert(!File.Exists(output) && !VideoFile.Interrupted(ts), "wrong writer refused");
        Assert(Export(false) == null && File.ReadAllBytes(ts).SequenceEqual(original), "preserve mislabeled source");
        Assert(Mp4.HasExactCover(output, jpeg) && StreamHashes(ts).SequenceEqual(StreamHashes(output)), "lossless TS export");
        File.Delete(output);
        Assert(Export(true) == null && !File.Exists(output) && Mp4.HasExactCover(ts, jpeg), "verified MP4 under original name");
        Assert(File.ReadAllBytes(Local("original.bin")).SequenceEqual(original) && File.ReadAllText(reserved) == "reserved", "original and collision protected");

        foreach (int size in new[] { 192, 204 })
        {
            var path = Local($"packets-{size}.wmv");
            using (var stream = File.Create(path))
                for (int i = 0; i < 10; i++)
                {
                    if (size == 192) stream.Write(new byte[4]);
                    stream.Write(original, i * 188, 188);
                    if (size == 204) stream.Write(new byte[16]);
                }
            Assert(VideoFile.Detect(path) == VideoFormat.Ts, "TS packet detection");
        }

        string mp4 = Local("movie.ts"), wmv = Local("movie.mkv"), mkv = Local("no-extension");
        File.Copy(Fixture("tail.mp4"), mp4);
        File.Copy(Fixture("sample.wmv"), wmv);
        MakeMkv(Local("sample.mkv"));
        File.Move(Local("sample.mkv"), mkv);
        foreach (var (path, format) in new[] { (mp4, VideoFormat.Mp4), (wmv, VideoFormat.Wmv), (mkv, VideoFormat.Mkv) })
        {
            Assert(VideoFile.Detect(path) == format && !VideoFile.NeedsRemux(path), "native route");
            using (var decoder = new Decoder(path)) Assert(decoder.At(1).Image.PixelWidth > 0, "preview");
            void Save(byte[]? image)
            {
                var before = Stamp.Read(path);
                if (format == VideoFormat.Mp4) Mp4.Save(path, before, image);
                if (format == VideoFormat.Wmv) Wmv.Save(path, before, image, _ => true);
                if (format == VideoFormat.Mkv) Mkv.Save(path, before, image);
            }
            Save(jpeg);
            Assert(VideoFile.HasCover(path), "native cover");
            Save(null);
            Assert(!VideoFile.HasCover(path) && !VideoFile.Interrupted(path), "native removal");
        }

        var fragment = Local("fragment.wmv");
        MakeFragment(Fixture("dual.ts"), Local("part.mp4"));
        File.Move(Local("part.mp4"), fragment);
        Assert(VideoFile.NeedsRemux(fragment), "renamed fragmented MP4");
        output = Remux.OutputName(fragment);
        Assert(Remux.Save(fragment, output, Stamp.Read(fragment), jpeg, _ => { }, default, true,
            p => { File.Move(p, p + ".original"); return true; }) == null, "replace fragment");
        Assert(!File.Exists(fragment) && Mp4.HasExactCover(output, jpeg), "published with MP4 suffix");

        string bad = Local("bad.mp4");
        byte[] leadingFree = [0, 0, 0, 1, .. "free"u8, 0, 0, 0, 0, 0, 0, 0, 16];
        File.WriteAllBytes(bad, [.. leadingFree, .. File.ReadAllBytes(Fixture("tail.mp4"))]);
        Assert(VideoFile.Detect(bad) == VideoFormat.Mp4, "extended size leading box");
        // Simultaneous 192-byte sync pattern and top-level MP4 signature.
        byte[] ambiguous = File.ReadAllBytes(Local("packets-192.wmv"));
        PutSize(ambiguous, 0, 8);
        PutSize(ambiguous, 8, 16);
        "ftyp"u8.CopyTo(ambiguous.AsSpan(12));
        foreach (var bytes in new byte[][] { [], ambiguous, "prefix-ftyp"u8.ToArray(), original[..^1], new byte[1880] })
        {
            File.WriteAllBytes(bad, bytes);
            Reject(() => VideoFile.Detect(bad));
            Reject(() => Mp4.Save(bad, Stamp.Read(bad), jpeg));
            Assert(File.ReadAllBytes(bad).SequenceEqual(bytes) && !VideoFile.Interrupted(bad), "unknown input preserved");
        }
        foreach (var file in Directory.GetFiles(dir)) File.Delete(file);
        Directory.Delete(dir);
        Console.WriteLine("Mislabeled containers, safe dispatch, remux names and collisions passed.");
    }
}
