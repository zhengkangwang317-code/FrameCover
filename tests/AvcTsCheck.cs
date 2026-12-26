using System.IO;
namespace FrameCover;

static partial class Check
{
    static byte[] PackTs(byte[] input, int width)
    {
        byte[] output = new byte[input.Length / 188 * width];
        for (int i = 0; i < input.Length / 188; i++)
            Array.Copy(input, i * 188, output, i * width + (width == 192 ? 4 : 0), 188);
        return output;
    }
    // Generate real AVC timing SEI, then reproduce a late SPS/PPS pair in
    // the first access unit. Packets and timestamps are otherwise unchanged.
    internal static byte[] MakeLateAvc(string path, bool mixed = false)
    {
        string[] extra = mixed ? ["-map", "0:a:0", "-map", "0:a:1", "-c:a:1", "aac", "-c:a:2", "mp2"] : [];
        MkvTool("ffmpeg", ["-nostdin", "-v", "error", "-y", "-i", Path.Combine(AppContext.BaseDirectory, "fixtures", "dual.ts"),
            "-map", "0:v", "-map", "0:a:0", "-c:v", "libx264", "-g", "25", "-b:v", "512k", "-minrate", "512k",
            "-maxrate", "512k", "-bufsize", "1024k", "-x264-params", "nal-hrd=cbr:aud=1",
            "-c:a", "mp2", "-ar", "48000", "-b:a", "192k", .. extra, "-f", "mpegts", path]);
        var bytes = File.ReadAllBytes(path);
        Assert(TsAvcPrefix.Find(bytes, 188) == null, "ordinary AVC untouched");
        var map = new List<int>();
        for (int p = 0; p < bytes.Length && map.Count < 4096; p += 188)
        {
            if (((bytes[p + 1] & 31) * 256 + bytes[p + 2]) != 256) continue;
            int start = p + 4;
            if ((bytes[p + 3] & 32) != 0) start += bytes[start] + 1;
            if ((bytes[p + 1] & 64) != 0)
            {
                if (map.Count > 0) break;
                start += 9 + bytes[start + 8];
            }
            for (int j = start; j < p + 188; j++) map.Add(j);
        }
        var data = map.Select(i => bytes[i]).ToArray();
        int AtNal(int type)
        {
            for (int i = 1; i + 4 < data.Length; i++)
                if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && (data[i + 3] & 31) == type)
                    return data[i - 1] == 0 ? i - 1 : i;
            throw new Exception("missing synthetic NAL");
        }
        int first = AtNal(7), sei = AtNal(6), idr = AtNal(5);
        Assert(first < AtNal(8) && AtNal(8) < sei && sei < idr, "synthetic prefix order");
        byte[] swapped = [.. data[sei..idr], .. data[first..sei]];
        var late = bytes.ToArray();
        for (int i = 0; i < swapped.Length; i++) late[map[first + i]] = swapped[i];
        foreach (int size in new[] { 188, 192, 204 })
        {
            var altered = PackTs(late, size);
            var patch = TsAvcPrefix.Find(altered, size) ?? throw new Exception("missing correction");
            patch.Apply(altered);
            Assert(altered.SequenceEqual(PackTs(bytes, size)), "exact cross-packet prefix repair");
        }
        var truncated = late.AsSpan(0, map[idr]);
        Assert(TsAvcPrefix.Find(truncated, 188) == null, "no incomplete repair");
        return PackTs(late, 192);
    }

    static void CheckAvcTs(string root, byte[] jpeg)
    {
        string name = Path.Combine(root, "avc-" + Guid.NewGuid().ToString("N"));
        string original = name + ".ts", input = name + ".mp4", output = Remux.OutputName(input);
        string Decoded(string path, string track, params string[] decoder) =>
            MkvTool("ffmpeg", ["-v", "error", "-nostdin", "-xerror", .. decoder, "-i", path,
                "-map", track, "-f", "hash", "-hash", "sha256", "-"]).Trim();
        foreach (bool mixed in new[] { false, true })
        {
            var late = MakeLateAvc(original, mixed);
            File.WriteAllBytes(input, late);
            Assert(VideoFile.Detect(input) == VideoFormat.Ts, "M2TS named MP4");
            void Save() => Remux.Save(input, output, Stamp.Read(input), jpeg, _ => { }, default);
            using (var cancel = new CancellationTokenSource())
            {
                try
                {
                    Remux.Save(input, output, Stamp.Read(input), jpeg, p => { if (p >= .95) cancel.Cancel(); },
                        cancel.Token, true, _ => throw new Exception("recycled before audio verification"));
                    throw new Exception("expected cancel");
                }
                catch (OperationCanceledException) { }
                Assert(!File.Exists(output) && File.ReadAllBytes(input).SequenceEqual(late) &&
                    !Directory.EnumerateFiles(root, ".framecover-*.part.mp4").Any(), "cancel MP2 verification");
            }
            Save();
            Assert(Mp4.HasExactCover(output, jpeg) && File.ReadAllBytes(input).SequenceEqual(late), "art and source");
            Assert(Decoded(original, "0:v:0") == Decoded(output, "0:v:0"), "all decoded frames");
            foreach (int i in mixed ? new[] { 0, 2 } : new[] { 0 })
                Assert(Decoded(original, $"0:a:{i}", $"-c:a:{i}", "mp2") ==
                    Decoded(output, $"0:a:{i}", "-ignore_editlist", "1", $"-c:a:{i}", "mp2"), "all MP2 samples with same decoder");
            if (!mixed) Assert(Decoded(original, "0:a", "-c:a", "mp2") == Decoded(output, "0:a", "-c:a", "mp2"),
                "single MP2 track default timeline");
            File.Delete(output);
            var bad = late.ToArray();
            bad[192 * 4 + 7] |= 0x80;
            File.WriteAllBytes(input, bad);
            try { Save(); throw new Exception("scrambled packet accepted"); }
            catch (InvalidDataException) { }
            Assert(!File.Exists(output) && File.ReadAllBytes(input).SequenceEqual(bad), "bad TS safe");
            // An already conventional SPS/PPS must also export MP2 without correction.
            File.Copy(original, input, true);
            Save();
            Assert(Mp4.HasExactCover(output, jpeg) && Hash(input).SequenceEqual(Hash(original)), "ordinary TS MP2");
            File.Delete(output);
            File.Delete(input);
            File.Delete(original);
        }
        string row = "0, 123, " + new string('a', 64);
        foreach (var invalid in new[] { "", row[..^1] + "b", row.Replace("123", "122"), row + "\n" + row })
        {
            try { Remux.VerifyAudio(row, invalid, 1); throw new Exception("accepted invalid hash"); }
            catch (Exception e) when (e is InvalidDataException or IOException) { }
        }
        Console.WriteLine("AVC across packets, M2TS, MP2, mixed tracks, SHA-256 and rejection tests passed.");
    }
}
