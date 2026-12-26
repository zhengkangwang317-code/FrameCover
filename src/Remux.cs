using System.Diagnostics;
using System.IO;
using System.Text.Json;
using static FrameCover.VideoFile;
namespace FrameCover;

// Inputs are read-only here. Only publish a new MP4 after every stream
// and the embedded JPEG have passed verification.
internal static class Remux
{
    static InvalidDataException InvalidTs() => new("请选择完整、未加密的 MPEG-TS 视频。原文件未改动。");
    static InvalidDataException Mismatch() => new("转封装前后的音视频轨道或数据包数量不一致，已停止导出。");
    static string Tool(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, name + ".exe");
        if (!File.Exists(path)) throw new IOException("转封装需要 FFmpeg 和 FFprobe。请重新运行安装程序。");
        return path;
    }

    internal static int PacketSize(ReadOnlySpan<byte> data, long length)
    {
        int result = 0;
        foreach (int size in new[] { 188, 192, 204 })
        {
            if (length % size != 0 || data.Length < 5 * size) continue;
            bool match = true;
            for (int p = size == 192 ? 4 : 0; p + 4 <= data.Length; p += size)
                if (data[p] != 0x47 || (data[p + 3] & 0x30) == 0) { match = false; break; }
            if (!match) continue;
            if (result != 0) throw InvalidTs();
            result = size;
        }
        return result;
    }
    internal static void CheckTools()
    {
        Tool("ffmpeg");
        Tool("ffprobe");
    }
    static void Feed(FileStream file, Stream pipe, int size, bool validate, Action<double> progress, CancellationToken token, TsAvcPrefix? prefix)
    {
        file.Position = 0;
        byte[] block = new byte[size == 0 ? 393216 : size * 2048];
        while (file.Position < file.Length)
        {
            token.ThrowIfCancellationRequested();
            int n = (int)Math.Min(block.Length, file.Length - file.Position);
            file.ReadExactly(block, 0, n);
            if (validate && size != 0)
            {
                for (int i = size == 192 ? 4 : 0; i < n; i += size)
                {
                    // Reject loss of sync, transport errors, scrambling and invalid adaptation fields.
                    if (block[i] != 0x47 || (block[i + 1] & 0x80) != 0 || (block[i + 3] & 0xc0) != 0
                        || (block[i + 3] & 0x30) == 0 || ((block[i + 3] & 0x20) != 0 && block[i + 4] > 183))
                        throw InvalidTs();
                }
            }
            if (prefix != null && file.Position == n) prefix.Apply(block.AsSpan(0, n));
            pipe.Write(block, 0, n);
            progress((double)file.Position / file.Length);
        }
    }

    // TS and fragments use one exclusively locked pipe. A non-fragmented
    // file may need backward seeks. The source remains locked against writes.
    static string Run(string name, string[] args, FileStream? source, int size, Action<double> progress, CancellationToken token, TsAvcPrefix? prefix = null)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(Tool(name))
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Remove("FFREPORT");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var child = Process.Start(start) ?? throw new IOException("无法启动转封装组件。");
        void Stop()
        {
            try { if (!child.HasExited) child.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        using var cancellation = token.Register(Stop);
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        try
        {
            if (source != null) Feed(source, child.StandardInput.BaseStream, size, name == "ffprobe", progress, token, prefix);
            child.StandardInput.Close();
            child.WaitForExit();
            token.ThrowIfCancellationRequested();
            if (child.ExitCode != 0 || errors.GetAwaiter().GetResult().Trim().Length != 0)
                throw new IOException(name == "ffprobe" ? "轨道校验失败，请确认视频完整且未加密。"
                    : "无法无损转封装。请检查轨道兼容性、时间戳和可用磁盘空间。");
            return output.GetAwaiter().GetResult();
        }
        catch (IOException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally
        {
            Stop();
            child.WaitForExit();
        }
    }

    sealed record Track(string Type, string Codec, string Width, string Height, string Rate, string Channels, long Packets);
    static Track[] Tracks(string json, bool mp4, TsAvcPrefix? prefix = null)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!mp4 && root.TryGetProperty("programs", out var programs) && programs.GetArrayLength() > 1)
            throw new InvalidDataException("这个 TS 包含多个节目，无法安全合并到同一个 MP4。");
        var result = new List<Track>();
        int covers = 0;
        if (!root.TryGetProperty("streams", out var streams)) throw InvalidTs();
        foreach (var stream in streams.EnumerateArray())
        {
            string Value(string field) => stream.TryGetProperty(field, out var v) ? v.ToString() : "";
            string type = Value("codec_type"), codec = Value("codec_name");
            if (stream.TryGetProperty("disposition", out var flags) && flags.TryGetProperty("attached_pic", out var attached)
                && attached.GetInt32() != 0)
            {
                if (!mp4 || codec != "mjpeg") throw Mismatch();
                covers++;
                continue;
            }
            if (type is not ("audio" or "video"))
                throw new InvalidDataException("检测到字幕、附件或数据轨。为避免丢失内容，已停止导出。");
            if (type == "video" && prefix != null && (codec != "h264" ||
                !Value("id").Equals($"0x{prefix.Pid:x}", StringComparison.OrdinalIgnoreCase))) throw Mismatch();
            if (type == "video" ? codec is not ("h264" or "hevc" or "mpeg2video" or "mpeg4" or "av1")
                : codec is not ("aac" or "mp2" or "mp3" or "ac3" or "eac3" or "opus"))
                throw new InvalidDataException($"暂不支持将 {codec} 轨道无损封装为 MP4。不会丢弃轨道或重新编码。");
            if (!long.TryParse(Value("nb_read_packets"), out long packets) || packets < 1) throw Mismatch();
            result.Add(new(type, codec, Value("width"), Value("height"), Value("sample_rate"), Value("channels"), packets));
        }
        if (result.Count(t => t.Type == "video") != 1)
            throw new InvalidDataException("仅支持包含一条视频轨和零条或多条音轨的视频。");
        if (mp4 && covers != 1) throw Mismatch();
        return result.ToArray();
    }
    static readonly string[] Probe = [
        "-v", "error", "-count_packets", "-show_entries",
        "program=program_id:stream=id,codec_type,codec_name,width,height,sample_rate,channels,nb_read_packets:stream_disposition=attached_pic",
        "-of", "json", "-err_detect", "explode"
    ];
    // Pin the compressed payload of each MP2 track, independent of the MPEG
    // audio label chosen by the MP4 demuxer. Mixed AAC/MP2 keeps stream order.
    static string[] Mp2Maps(Track[] tracks)
    {
        List<string> maps = [];
        int audio = 0;
        foreach (var t in tracks.Where(t => t.Type == "audio"))
        {
            if (t.Codec == "mp2") maps.AddRange(["-map", $"0:a:{audio}"]);
            audio++;
        }
        return maps.ToArray();
    }
    internal static void VerifyAudio(string source, string output, int count)
    {
        static IEnumerable<(long, string)> Rows(string text, int count)
        {
            int index = 0;
            foreach (string line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith('#')) continue;
                var fields = line.Split(',', StringSplitOptions.TrimEntries);
                if (fields.Length != 3 || !int.TryParse(fields[0], out int id) || id != index++ ||
                    !long.TryParse(fields[1], out long size) || size <= 0 ||
                    fields[2].Length != 64 || !fields[2].All(Uri.IsHexDigit)) throw Mismatch();
                yield return (size, fields[2]);
            }
            if (index != count) throw Mismatch();
        }
        if (count <= 0 || !Rows(source, count).SequenceEqual(Rows(output, count)))
            throw new IOException("MP2 音轨数据校验失败，已停止导出。");
    }
    static void CheckOutput(string path)
    {
        if (!Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).Contains(':')
            || File.Exists(path) || Directory.Exists(path) || Interrupted(path))
            throw new IOException("请选择一个尚不存在且没有待恢复记录的 MP4 文件名。");
    }
    internal static string OutputName(string path)
    {
        if (!MatchesName(path, VideoFormat.Mp4)) return Path.ChangeExtension(path, ".mp4");
        string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        for (int n = 1; n < 10000; n++)
        {
            string candidate = stem + (n == 1 ? " (封面)" : $" (封面 {n})") + ".mp4";
            if (!File.Exists(candidate) && !Directory.Exists(candidate) && !Interrupted(candidate)) return candidate;
        }
        throw new IOException("无法生成不重复的导出文件名。");
    }
    internal static string? Save(string path, string output, Stamp before, byte[] jpeg, Action<double> progress,
        CancellationToken token, bool overwrite = false, Func<string, bool>? recycle = null, string? expectedId = null, VideoFormat? expectedFormat = null)
    {
        path = Path.GetFullPath(path);
        output = Path.GetFullPath(output);
        CheckOutput(output);
        var format = expectedFormat ?? Detect(path);
        if (format is not (VideoFormat.Ts or VideoFormat.Mp4)) throw new InvalidDataException("不支持此封装的转换。");
        bool ts = format == VideoFormat.Ts;
        using var exclusive = Locked(path, format, readOnly: true);
        string id = Identity(exclusive);
        if (expectedId != null && expectedId != id) throw new IOException("文件已被替换，请重新打开。");
        var source = exclusive;
        void CheckSourceStamp()
        {
            if (source.Length != before.Length || File.GetLastWriteTimeUtc(source.SafeFileHandle) != before.Changed ||
                Identity(source) != id || Interrupted(path))
                throw new IOException("文件状态已改变或有待恢复记录，请重新打开。");
        }
        CheckSourceStamp();
        var info = ts ? default : Mp4.InspectRemux(source, forSave: true);
        bool seekable = !ts && !info.Fragmented;
        if (seekable)
        {
            if (info.Mdta == null) throw new InvalidDataException("仅允许转封装 TS、分片 MP4 或已核验的 mdta 视频。");
            if (path.StartsWith(@"\\") || path.AsSpan(2).Contains(':'))
                throw new IOException("请使用本地 MP4 视频。");
            exclusive.Dispose();
        }
        using var shared = seekable ? Locked(path, VideoFormat.Mp4, readOnly: true, shareReaders: true) : null;
        if (shared != null)
        {
            source = shared;
            CheckSourceStamp();
            var reopened = Mp4.InspectRemux(source, forSave: true);
            if (reopened.Fragmented || !info.Mdta.AsSpan().SequenceEqual(reopened.Mdta) ||
                !info.Trailer.AsSpan().SequenceEqual(reopened.Trailer)) throw Mismatch();
        }
        int size = ts ? PacketSize(Get(source, 0, (int)Math.Min(4096, source.Length)), source.Length) : 0;
        if (ts && size == 0) throw InvalidTs();
        string[] input = ts ? ["-f", "mpegts"] : ["-f", "mov", "-enable_drefs", "0", "-use_absolute_path", "0"];
        string[] read = ["-protocol_whitelist", seekable ? "file" : "pipe", .. input, "-i", seekable ? "file:" + path : "pipe:0"];
        var pipe = seekable ? null : source;
        // Preserve the original binary mdta box separately, without duplicating
        // its text fields as generated iTunes tags.
        string[] tags = info.Mdta == null ? [] : ["-map_metadata:g", "-1", "-fflags", "+bitexact"];
        var prefix = ts ? TsAvcPrefix.Inspect(source, size) : null;
        var original = Tracks(Run("ffprobe", [.. Probe, .. read],
            pipe, size, p => progress(p * .30), token, prefix), false, prefix);
        string[] mp2 = ts ? Mp2Maps(original) : [];
        string[] hashOptions = ["-c", "copy", "-f", "streamhash", "-hash", "sha256", "pipe:1"];
        string[] hashes = !ts ? ["-map", "0", .. hashOptions] : mp2.Length != 0 ? [.. mp2, .. hashOptions] : [];
        if (seekable) progress(.30);
        string temp = Path.Combine(Path.GetDirectoryName(output)!, ".framecover-" + Guid.NewGuid().ToString("N") + ".part.mp4");
        string outputId;
        Stamp after;
        try
        {
            string payload = Run("ffmpeg", ["-nostdin", "-n", "-v", "error", "-xerror", "-abort_on", "empty_output+empty_output_stream",
                "-err_detect", "explode", .. read,
                "-map", "0", "-c", "copy", .. tags, "-f", "mp4", temp, .. hashes], pipe, size, p => progress(.30 + .58 * p), token, prefix);
            token.ThrowIfCancellationRequested();
            progress(.90);
            token.ThrowIfCancellationRequested();
            Mp4.SaveRemuxed(temp, jpeg, info);
            using var verified = File.Open(temp, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Identity(verified);
            after = Stamp.Read(temp);
            if (!Mp4.HasExactCover(temp, jpeg)) throw Mismatch();
            var check = Tracks(Run("ffprobe", [.. Probe, "-protocol_whitelist", "file", "-f", "mov", "-enable_drefs", "0",
                "-ignore_editlist", "1", "-i", temp], null, 0, progress, token), true);
            if (mp2.Length != 0)
            {
                progress(.95);
                var writtenAudio = Run("ffmpeg", ["-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "file",
                    "-f", "mov", "-enable_drefs", "0", "-ignore_editlist", "1", "-i", temp, .. mp2, .. hashOptions],
                    null, 0, progress, token);
                VerifyAudio(payload, writtenAudio, mp2.Length / 2);
                // Permit only the observed MP2 -> MP3 reporting difference,
                // and only after byte count and SHA-256 match for every MP2.
                for (int i = 0; i < Math.Min(original.Length, check.Length); i++)
                    if (original[i].Codec == "mp2" && check[i].Codec == "mp3")
                        check[i] = check[i] with { Codec = "mp2" };
            }
            if (!original.SequenceEqual(check)) throw Mismatch();
            if (!ts)
            {
                progress(.95);
                var written = Run("ffmpeg", ["-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "file",
                    "-f", "mov", "-enable_drefs", "0", "-ignore_editlist", "1", "-i", temp, "-map", "0",
                    "-map", "-0:v:disp:attached_pic?", "-c", "copy", "-f", "streamhash", "-hash", "sha256", "pipe:1"],
                    null, 0, progress, token);
                if (payload.Length == 0 || payload != written) throw Mismatch();
            }
            progress(.99);
            CheckSourceStamp();
            CheckOutput(output);
            token.ThrowIfCancellationRequested();
            File.Move(temp, output, overwrite: false);
            // NTFS can inherit a previous file's creation time on rename.
            // Capture the final identity from the same verified handle.
            outputId = Identity(verified);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        Refresh(output);
        if (!overwrite) return null;
        source.Dispose();
        return RecycleOriginal.Finish(path, output, format, before, id, after, outputId, recycle);
    }
}
