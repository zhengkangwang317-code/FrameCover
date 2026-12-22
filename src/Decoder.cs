using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Globalization;
namespace FrameCover;

record Shot(BitmapSource Image, double Time);
sealed unsafe class Decoder : IDisposable
{
    const string lib = "libmpv-2.dll";
    [StructLayout(LayoutKind.Sequential)]
    struct Node
    {
        public nint Value; public int Format;
    }
    [DllImport(lib)] static extern nint mpv_create();
    [DllImport(lib)] static extern int mpv_initialize(nint h);
    [DllImport(lib)] static extern void mpv_terminate_destroy(nint h);
    [DllImport(lib)] static extern int mpv_set_option_string(nint h, string key, string val);
    [DllImport(lib)] static extern int mpv_get_property(nint h, string key, int type, out double val);
    [DllImport(lib)] static extern int mpv_command(nint h, nint[] a);
    [DllImport(lib)] static extern int mpv_command_ret(nint h, nint[] a, out Node result);
    [DllImport(lib)] static extern void mpv_free_node_contents(ref Node node);
    [DllImport(lib)] static extern nint mpv_wait_event(nint h, double seconds);
    nint ctx; readonly Lazy<Func<double, int, double>?> frameMap;
    public double Duration
    {
        get; private set;
    }
    public double Fps
    {
        get; private set;
    }
    public Decoder(string path, bool tiny = false, VideoFormat? detected = null)
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, lib)))
            throw new DllNotFoundException(lib);
        string format = (detected ?? VideoFile.Detect(path)) switch
        {
            VideoFormat.Mkv => "matroska",
            VideoFormat.Ts => "mpegts",
            VideoFormat.Wmv => "asf",
            VideoFormat.Mp4 => "mov",
            _ => throw new InvalidDataException()
        };
        frameMap = new(() => format == "mov" ? Mp4.FrameMap(path) : null);
        ctx = mpv_create();
        if (ctx == 0)
            throw new Exception("无法初始化解码器");
        try
        {
            foreach (string entry in new[] { "config=no", "load-scripts=no", "ytdl=no", "sub-auto=no", "audio-file-auto=no", "audio=no", "vo=null", "pause=yes", "keep-open=always", "keep-open-pause=yes", "idle=yes", "osc=no", "input-default-bindings=no", "input-terminal=no", "terminal=no", "resume-playback=no", "save-position-on-quit=no", "cache=no", "autoload-files=no", "osd-level=0", "access-references=no", "demuxer-lavf-format=" + format, format == "mov" ? "demuxer-lavf-o=enable_drefs=0" : "audio-display=no", "demuxer-max-bytes=12MiB", "demuxer-readahead-secs=0.1", "video-auto=no", "vd-lavc-threads=" + (tiny ? 2 : 4) })
            {
                var kv = entry.Split('=', 2);
                mpv_set_option_string(ctx, kv[0], kv[1]);
            }
            if (format == "matroska")
            {
                mpv_set_option_string(ctx, "ordered-chapters", "no");
                mpv_set_option_string(ctx, "sid", "no");
                mpv_set_option_string(ctx, "embeddedfonts", "no");
            }
            if (tiny)
                mpv_set_option_string(ctx, "vf", "lavfi=[scale=w=176:h=100:force_original_aspect_ratio=decrease]");
            if (mpv_initialize(ctx) < 0)
                throw new Exception("解码器启动失败");
            Command("loadfile", path, "replace");
            Ready();
            Duration = Get("duration");
            Fps = Get("container-fps");
            if (Fps < 1 || Fps > 500)
                Fps = 30;
            if (Duration <= 0 || !double.IsFinite(Duration))
                throw new Exception("无法读取视频时长");
        }
        catch { Dispose(); throw; }
    }
    public void Dispose()
    {
        if (ctx != 0)
        {
            mpv_terminate_destroy(ctx);
            ctx = 0;
        }
    }
    double Get(string key) => mpv_get_property(ctx, key, 5, out double x) < 0 ? 0 : x;
    public double Position => Math.Max(0, Get("time-pos"));
    Node Command(params string[] s)
    {
        var arr = new nint[s.Length + 1];
        try
        {
            for (int i = 0; i < s.Length; i++)
                arr[i] = Marshal.StringToCoTaskMemUTF8(s[i]);
            Node n = default;
            int res = s[0] == "screenshot-raw" ? mpv_command_ret(ctx, arr, out n) : mpv_command(ctx, arr);
            if (res < 0)
                throw new Exception("无法读取该画面，请换一个位置重试。");
            return n;
        }
        finally { foreach (var p in arr) if (p != 0) Marshal.FreeCoTaskMem(p); }
    }
    void Ready()
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 16)
        {
            int id = Marshal.ReadInt32(mpv_wait_event(ctx, 0.08));
            if (id == 21)
                return;
            if (id == 7 || id == 1)
                throw new Exception("无法解码此文件。请确认它是完整的 MP4、MKV、WMV 或 TS 视频。");
        }
        throw new Exception("读取超时，请重试或选择其他视频。");
    }
    public Shot At(double sec, bool fast = false)
    {
        sec = Math.Clamp(sec, 0, Math.Max(Duration - 0.5 / Fps, 0));
        if (Math.Abs(sec - Position) > 0.0001)
        {
            while (Marshal.ReadInt32(mpv_wait_event(ctx, 0)) != 0)
            {
            }
            Command("seek", sec.ToString("F7", CultureInfo.InvariantCulture), fast ? "absolute+keyframes" : "absolute+exact");
            Ready();
        }
        return Capture();
    }
    public void Play(bool on) => Command("set", "pause", on ? "no" : "yes");
    public Shot Step(int frames)
    {
        if (frameMap.Value is { } map)
        {
            double goal = map(Position, frames);
            return At(Math.Max(0, goal - .00005));
        }
        for (int i = 0; i < Math.Abs(frames); i++)
        {
            double initial = Position;
            if (frames < 0)
            {
                if (initial < .00001)
                    break;
                while (Marshal.ReadInt32(mpv_wait_event(ctx, 0)) != 0)
                {
                }
                Command("frame-back-step");
                Ready();
            }
            else
            {
                if (initial >= Duration - .00001)
                    break;
                Command("frame-step");
                var sw = Stopwatch.StartNew();
                while (Math.Abs(initial - Position) < 0.000001 && sw.ElapsedMilliseconds < 500)
                    mpv_wait_event(ctx, .002);
            }
            if (Math.Abs(initial - Position) < .000001)
                break;
        }
        return Capture();
    }
    public Shot Capture()
    {
        Node n = Command("screenshot-raw", "video", "bgr0");
        try
        {
            if (n.Format != 8 || n.Value == 0)
                throw new Exception("没有可用的画面");
            int len = Marshal.ReadInt32(n.Value);
            Node* vals = (Node*)Marshal.ReadIntPtr(n.Value, 8);
            nint* keys = (nint*)Marshal.ReadIntPtr(n.Value, 16);
            int w = 0, h = 0, stride = 0;
            nint data = 0;
            for (int i = 0; i < len; i++)
            {
                switch (Marshal.PtrToStringUTF8(keys[i]))
                {
                    case "w":
                        w = (int)vals[i].Value;
                        break;
                    case "h":
                        h = (int)vals[i].Value;
                        break;
                    case "stride":
                        stride = (int)vals[i].Value;
                        break;
                    case "data":
                        data = vals[i].Value;
                        break;
                }
            }
            if (w <= 0 || h <= 0 || w > 16384 || h > 16384 || stride < w * 4 || data == 0 || checked(h * stride) > Marshal.ReadIntPtr(data, 8))
                throw new Exception("画面格式不受支持");
            var img = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, Marshal.ReadIntPtr(data), h * stride, stride);
            img.Freeze();
            return new(img, Position);
        }
        finally { mpv_free_node_contents(ref n); }
    }
    public static byte[] Encode(BitmapSource source)
    {
        double scale = Math.Min(1, 1280d / Math.Max(source.PixelWidth, source.PixelHeight));
        if (scale < 1)
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var enc = new JpegBitmapEncoder { QualityLevel = 92 };
        enc.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        enc.Save(stream);
        return stream.ToArray();
    }
}





