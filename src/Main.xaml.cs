using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.ComponentModel;
using System.Globalization;
namespace FrameCover;

public partial class Main : Window
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool SetDllDirectory(string dir);
    int frameStep = 10;
    bool remux, mdtaFallback;
    VideoFormat format;
    string? sourceId;
    string Hint => remux
        ? (format == VideoFormat.Ts ? "TS → MP4" : mdtaFallback ? "mdta · 无损转封装" : "分片 MP4 → 普通 MP4") +
          (Overwrite.IsChecked == true ? "  ·  校验后原文件移入回收站" : "  ·  保留原文件，另存 MP4")
        : (!VideoFile.MatchesName(file, format) ? $"识别为 {format.ToString().ToUpperInvariant()}  ·  " : "") +
          $"← →  移动 {frameStep} 帧     ·     Ctrl + ← →  微调 1 帧";
    void ShowSaveMode()
    {
        Overwrite.Visibility = remux ? Visibility.Visible : Visibility.Collapsed;
        Reset.Visibility = remux ? Visibility.Collapsed : Visibility.Visible;
        SaveLabel.Text = remux ? (Overwrite.IsChecked == true ? (mdtaFallback ? "转封装" : "转为 MP4") : "另存 MP4") : "设为封面";
        SaveButton.ToolTip = remux ? Hint + "   Enter" : "保存到当前视频并关闭窗口   Enter";
    }
    void OverwriteChanged(object s, RoutedEventArgs e)
    {
        ShowSaveMode();
        Info(Hint);
    }
    CancellationTokenSource? export;
    void CancelExportClick(object s, RoutedEventArgs e)
    {
        if (!CancelExport.IsEnabled) return;
        export?.Cancel();
        CancelExport.IsEnabled = false;
        Info("正在取消导出…");
    }
    bool light;
    static readonly string themeFile = Path.Combine(AppContext.BaseDirectory, "theme.txt");
    void SetTheme(bool useLight)
    {
        light = useLight;
        void Paint(string name, string dark, string bright)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? bright : dark));
            brush.Freeze();
            Resources[name] = brush;
        }
        Paint("Surface", "#202020", "#FAFAFA");
        Paint("Canvas", "#191919", "#F1F1F1");
        Paint("Ink", "#F5F5F5", "#1B1B1B");
        Paint("Panel", "#2E2E2E", "#E8E8E8");
        Paint("Selected", "#4A4A4A", "#FFFFFF");
        Paint("Hover", "#16FFFFFF", "#12000000");
        Paint("Muted", "#757575", "#A2A2A2");
        Paint("Line", "#3D3D3D", "#DADADA");
        Paint("Subtle", "#B2B2B2", "#606060");
        Paint("Success", "#84DDB9", "#137657");
        ThemeIcon.Data = Geometry.Parse(light ? "M18 13 A9 9 0 1 1 7 1 A9 9 0 0 0 18 13Z" :
          "M10 5 A5 5 0 1 1 10 15 A5 5 0 1 1 10 5 M10 0 V2 M10 18 V20 M0 10 H2 M18 10 H20 M3 3 L4.4 4.4 M15.6 15.6 L17 17 M3 17 L4.4 15.6 M15.6 4.4 L17 3");
        ThemeButton.ToolTip = light ? "切换到深色" : "切换到浅色";
    }
    void SwitchTheme(object s, RoutedEventArgs e)
    {
        SetTheme(!light);
        try
        {
            File.WriteAllText(themeFile, light ? "light" : "dark");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    void HelpClick(object s, RoutedEventArgs e) => Shortcuts.IsOpen = !Shortcuts.IsOpen;
    void ClipRounded(object s, SizeChangedEventArgs e)
    {
        if (s is FrameworkElement el)
            el.Clip = new RectangleGeometry(new Rect(e.NewSize), 10, 10);
    }
    void SetEditor(bool ready, bool busy = false)
    {
        Playback.Visibility = Actions.Visibility = Track.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        Navigation.Visibility = list.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Visibility = Illustration.Visibility = Choose.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        if (ready)
            Stage.Background = Brushes.Black;
        else
            Stage.SetResourceReference(Panel.BackgroundProperty, "Canvas");
    }
    void ChooseStep(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var value) || value is not (1 or 5 or 10))
            return;
        frameStep = value;
        if (BackButton != null)
            BackButton.ToolTip = $"后退 {value} 帧  (←)";
        if (ForwardButton != null)
            ForwardButton.ToolTip = $"前进 {value} 帧  (→)";
        if (Status != null && decoder != null && !loading && !saving)
            Info(Hint);
    }
    static readonly string settings = Path.Combine(AppContext.BaseDirectory, "window.txt");

    public static void Run(string[] args)
    {
        SetDllDirectory(AppContext.BaseDirectory);
        var a = new Application();
        var w = new Main();
        if (args.Length > 0)
            w.Loaded += async (_, _) => await w.LoadVideo(args[0]);
        a.Run(w);
    }
    string file = ""; Stamp? stamp; Decoder? decoder; Shot? shot; bool covered, saving, loading, drag, playing, running, closed;
    string[] list = []; int ix = -1; double duration = 0, head = 0;
    int seq; double? pending; int step; bool manual;
    int dragStart; bool seenDragFrame; double? resumeFrom;
    CancellationTokenSource filmStop = new(); Task filmJob = Task.CompletedTask;
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(36) };
    public Main()
    {
        InitializeComponent();
        bool useLight = false;
        try
        {
            useLight = File.Exists(themeFile) ? File.ReadAllText(themeFile).Trim() == "light" :
              Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is 1;
        }
        catch { }
        SetTheme(useLight);
        clock.Tick += (_, _) => { if (!running && decoder != null && playing) Pump(); };
        try
        {
            var p = File.ReadAllText(settings).Split('|').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            if (p.Length == 4 && p[0] + p[2] > SystemParameters.VirtualScreenLeft + 125 && p[1] >= SystemParameters.VirtualScreenTop && p[0] < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 160 && p[1] < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = p[0];
                Top = p[1];
                Width = p[2];
                Height = p[3];
            }
        }
        catch { }
        if (Height > SystemParameters.WorkArea.Height)
            Height = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
        if (Width > SystemParameters.WorkArea.Width)
            Width = Math.Max(MinWidth, SystemParameters.WorkArea.Width - 24);
    }
    void ChangeState(object? s, EventArgs e)
    {
        if (Outer != null)
            Outer.Margin = new Thickness(WindowState == WindowState.Maximized ? 7 : 0);
    }
    void Min(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Exit(object s, RoutedEventArgs e) => Close();
    void CloseWindow(object? s, CancelEventArgs e)
    {
        if (saving)
        {
            e.Cancel = true;
            return;
        }
        closed = true;
        clock.Stop();
        seq++;
        filmStop.Cancel();
        if (!running)
            decoder?.Dispose();
        try
        {
            var p = RestoreBounds;
            File.WriteAllText(settings, string.Join("|", new[] { p.Left, p.Top, p.Width, p.Height }.Select(x => x.ToString(CultureInfo.InvariantCulture))));
        }
        catch { }
    }
    void Info(string str, bool success = false)
    {
        Status.Text = str;
        Status.ToolTip = str;
        Status.SetResourceReference(TextBlock.ForegroundProperty, success ? "Success" : "Subtle");
    }
    void Controls()
    {
        bool ready = !saving && !loading && !closed, ok = ready && decoder != null;
        OpenButton.IsEnabled = ready;
        Choose.IsEnabled = ready;
        PrevButton.IsEnabled = ready && ix > 0;
        NextButton.IsEnabled = ready && ix >= 0 && ix < list.Length - 1;
        FrameChoices.IsEnabled = ready;
        Overwrite.IsEnabled = ok;
        Transport.IsEnabled = ok;
        Track.IsEnabled = ok;
        SaveButton.IsEnabled = ok && !running && !drag && shot != null && !playing;
        Reset.IsEnabled = ok && !running && !drag && covered && !playing;
    }
    void Open(object s, RoutedEventArgs e)
    {
        if (saving || loading)
            return;
        Pause();
        var dlg = new OpenFileDialog { Filter = "支持的视频|*.mp4;*.mkv;*.wmv;*.ts|MP4 视频|*.mp4|Matroska 视频|*.mkv|WMV 视频|*.wmv|MPEG-TS 视频|*.ts|所有文件（按内容识别）|*.*", Title = "选择要设置封面的视频", CheckFileExists = true };
        if (dlg.ShowDialog(this) == true)
            _ = LoadVideo(dlg.FileName);
    }
    void DropVideo(object s, DragEventArgs e)
    {
        if (!loading && !saving && e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            _ = LoadVideo(paths[0]);
    }
    async Task Release()
    {
        drag = false;
        seenDragFrame = false;
        resumeFrom = null;
        Pause();
        pending = null;
        step = 0;
        seq++;
        filmStop.Cancel();
        while (running)
            await Task.Delay(15);
        await filmJob;
        var old = decoder;
        decoder = null;
        if (old != null)
            await Task.Run(old.Dispose);
    }
    static string Time(double value, bool ms = true)
    {
        var t = TimeSpan.FromMilliseconds(Math.Round(Math.Max(0, value) * 1000));
        return (t.TotalHours >= 1 ? ((int)t.TotalHours).ToString("00") + ":" : "") + t.ToString(@"mm\:ss") + (ms ? t.ToString(@"\.fff") : "");
    }
    void Head(double x)
    {
        head = Math.Clamp(x, 0, duration);
        Now.Text = Time(head);
        double pos = duration == 0 ? 0 : head / duration * Track.ActualWidth;
        MarkerX.X = pos - 7;
        Filled.Width = pos;
    }
    void Reposition(object s, SizeChangedEventArgs e)
    {
        if (Filled != null)
            Head(head);
    }
    void ShowShot(Shot frame)
    {
        shot = frame;
        Preview.Source = frame.Image;
        Head(frame.Time);
    }
    async Task LoadVideo(string path, double? at = null, string? message = null)
    {
        if (saving || loading || closed)
            return;
        if (!File.Exists(path) || Path.GetFileName(path).Contains(':'))
        {
            Info("请选择本地 MP4、MKV、WMV 或 TS 视频。");
            return;
        }
        bool keepFilm = at.HasValue && file.Equals(path, StringComparison.OrdinalIgnoreCase) && Film.Children.Count > 0
          && Film.Children.OfType<Border>().All(t => t.Child is Image img && img.Source != null);
        loading = true;
        Controls();
        await Release();
        if (closed)
            return;
        if (!at.HasValue)
        {
            list = [];
            ix = -1;
        }
        path = Path.GetFullPath(path);
        file = path;
        format = default;
        remux = false;
        mdtaFallback = false;
        sourceId = null;
        ShowSaveMode();
        NameText.Text = Path.GetFileName(path);
        NameText.ToolTip = path;
        Title = NameText.Text + " · FrameCover";
        if (message == null)
            Info("正在读取视频…");
        else
            Info(message, message != "封面未保存");
        Marker.Visibility = Visibility.Collapsed;
        if (!keepFilm)
            Film.Children.Clear();
        SetEditor(at.HasValue, true);
        EmptyText.Text = "正在读取视频…";
        if (at == null)
        {
            Preview.Source = null;
            shot = null;
            duration = 0;
            Head(0);
            Total.Text = "";
        }
        else
            Empty.Visibility = Visibility.Collapsed;
        try
        {
            if (VideoFile.Interrupted(path))
            {
                if (MessageBox.Show(this, "上一次保存没有完成。是否用恢复记录还原保存前的封面和索引？", "恢复视频索引", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
                    throw new IOException("已保留恢复记录。请重新打开此文件以恢复。");
                Info("正在恢复原索引…");
                saving = true;
                try
                {
                    await Task.Run(() => VideoFile.Recover(path));
                }
                finally { saving = false; }
                message = "已恢复保存前的封面和索引";
                keepFilm = false;
            }
            stamp = Stamp.Read(path);
            if (!keepFilm)
                list = await Task.Run(() =>
                {
                    try
                    {
                        return Directory.EnumerateFiles(Path.GetDirectoryName(path)!).Where(f =>
                            VideoFile.IsFolderCandidate(f) || f.Equals(path, StringComparison.OrdinalIgnoreCase)).OrderBy(f => Path.GetFileName(f), Comparer<string>.Create(StrCmpLogicalW)).ToArray();
                    }
                    catch { return new[] { path }; }
                });
            ix = Array.FindIndex(list, x => x.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (closed)
                return;
            var result = await Task.Run(() =>
            {
                using var input = File.OpenRead(path);
                var id = VideoFile.Identity(input);
                var detected = VideoFile.Detect(input);
                bool convert = VideoFile.NeedsRemux(input, detected, out bool fallback);
                bool has = !convert && VideoFile.HasCover(path, detected);
                var player = new Decoder(path, detected: detected);
                try
                {
                    var frame = at.HasValue ? player.At(at.Value) : player.Capture();
                    return (player, frame, has, convert, id, fallback, detected);
                }
                catch { player.Dispose(); throw; }
            });
            if (closed)
            {
                result.player.Dispose();
                return;
            }
            decoder = result.player;
            format = result.detected;
            remux = result.convert;
            mdtaFallback = result.fallback;
            sourceId = result.id;
            ShowSaveMode();
            duration = decoder.Duration;
            covered = result.has;
            SetEditor(true);
            UpdateLayout();
            Marker.Visibility = Visibility.Visible;
            ShowShot(result.frame);
            Total.Text = "  /  " + Time(duration, false);
            Info(message ?? (covered ? "已有封面  ·  " + Hint : Hint), message != null && message != "封面未保存");
            if (!keepFilm)
            {
                Film.Children.Clear();
                StartFilm();
            }
        }
        catch (Exception err)
        {
            Preview.Source = null;
            SetEditor(false);
            EmptyTitle.Text = "无法打开视频";
            EmptyText.Text = err is DllNotFoundException ? "缺少 libmpv-2.dll，请重新运行安装程序。" : err.Message;
            Info("请尝试其他 MP4、MKV、WMV 或 TS 文件。");
        }
        finally { loading = false; Controls(); }
    }
    void StartFilm()
    {
        filmStop.Dispose();
        filmStop = new();
        var cancel = filmStop.Token;
        string path = file;
        var detected = format;
        double seconds = duration;
        int count = Math.Clamp((int)(Track.ActualWidth / 95), 7, 16);
        var imgs = new Image[count];
        for (int i = 0; i < count; i++)
        {
            var im = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
            imgs[i] = im;
            Film.Children.Add(new Border { Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0), Background = Brushes.Transparent, Child = im, ClipToBounds = true });
        }
        filmJob = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(110, cancel);
                using var d = new Decoder(path, true, detected);
                for (int i = 0; i < count; i++)
                {
                    if (cancel.IsCancellationRequested)
                        break;
                    var pic = d.At(seconds * (i + .5) / count, seconds > 100);
                    int slot = i;
                    _ = Dispatcher.InvokeAsync(() => { if (!cancel.IsCancellationRequested) imgs[slot].Source = pic.Image; });
                }
            }
            catch { }
        });
    }
    void Pause()
    {
        playing = false;
        clock.Stop();
        if (manual && !running && decoder != null)
        {
            decoder.Play(false);
            manual = false;
        }
        PlayIcon.Data = Geometry.Parse("M2,0 L17,9 2,18Z");
        Controls();
    }
    void Toggle(object s, RoutedEventArgs? e)
    {
        if (loading || saving || decoder == null || drag)
            return;
        if (playing)
        {
            Pause();
            return;
        }
        if (head >= duration - 1.1 / decoder.Fps)
        {
            pending = 0;
            seq++;
        }
        playing = true;
        PlayIcon.Data = Geometry.Parse("M2,1 H7 V17 H2Z M12,1 H17 V17 H12Z");
        clock.Start();
        Pump();
    }
    void VideoClick(object s, MouseButtonEventArgs e)
    {
        if (Empty.Visibility != Visibility.Visible)
            Toggle(s, e);
    }
    async void Pump()
    {
        if (running || decoder == null || loading || saving || closed)
            return;
        var d = decoder;
        running = true;
        Controls();
        try
        {
            do
            {
                if (manual && (!playing || pending != null || step != 0))
                {
                    d.Play(false);
                    manual = false;
                }
                double? seek = pending;
                int dir = seek == null ? step : 0;
                int token = seq;
                pending = null;
                if (seek == null)
                    step = 0;
                double? align = resumeFrom;
                resumeFrom = null;
                if (align != null && seek == null)
                {
                    await Task.Run(() => d.At(Math.Max(0, align.Value - .00005)));
                    if (closed || loading || saving)
                        break;
                    if (token != seq)
                        continue;
                }
                if (playing && !manual && seek == null)
                {
                    d.Play(true);
                    manual = true;
                }
                var frame = await Task.Run(() => seek != null ? d.At(seek.Value) : dir != 0 ? d.Step(dir) : d.Capture());
                if (closed || loading || saving)
                    break;
                if (drag)
                {
                    if (seek != null && token >= dragStart)
                    {
                        Preview.Source = frame.Image;
                        shot = frame;
                        seenDragFrame = true;
                        Now.Text = Time(frame.Time);
                    }
                }
                else if (token == seq)
                {
                    ShowShot(frame);
                    if (playing && frame.Time >= duration - 1.05 / d.Fps)
                        Pause();
                }
            } while (pending != null || step != 0);
        }
        catch (Exception ex) { Pause(); Info(ex.Message); if (shot != null) ShowShot(shot); }
        finally
        {
            running = false;
            if (manual && !playing && !closed)
            {
                d.Play(false);
                manual = false;
            }
            if (closed)
                d.Dispose();
            Controls();
        }
    }
    void Seek(double seconds)
    {
        if (loading || saving || decoder == null)
            return;
        Pause();
        step = 0;
        seq++;
        pending = Math.Clamp(seconds, 0, duration);
        Head(pending.Value);
        if (drag && shot != null)
            Now.Text = Time(shot.Time);
        Info(Hint);
        Pump();
    }

    void Nudge(int frames)
    {
        if (loading || saving || decoder == null || drag)
            return;
        Pause();
        Info(Hint);
        if (pending != null)
        {
            step += frames;
            return;
        }
        step += frames;
        Pump();
    }
    double TrackTime(MouseEventArgs e) => duration * e.GetPosition(Track).X / Math.Max(1, Track.ActualWidth);
    void PressTrack(object s, MouseButtonEventArgs e)
    {
        if (loading || saving || decoder == null)
            return;
        if (!Track.CaptureMouse())
            return;
        drag = true;
        seenDragFrame = false;
        dragStart = seq + 1;
        Seek(TrackTime(e));
        e.Handled = true;
    }
    void MoveTrack(object s, MouseEventArgs e)
    {
        if (!drag || e.LeftButton != MouseButtonState.Pressed)
            return;
        double target = Math.Clamp(TrackTime(e), 0, duration);
        if (Math.Abs(target - head) > .00001)
            Seek(target);
    }
    void FinishDrag()
    {
        if (!drag)
            return;
        drag = false;
        if (seenDragFrame && shot != null)
        {
            // Freeze the actual preview. A late decoding result must not replace it.
            seq++;
            pending = null;
            step = 0;
            if (running)
                resumeFrom = shot.Time;
            ShowShot(shot);
        }
        // A short click with no new preview yet keeps its single exact request.
        seenDragFrame = false;
        Controls();
    }
    void ReleaseTrack(object s, MouseButtonEventArgs e)
    {
        if (!drag)
            return;
        FinishDrag();
        Track.ReleaseMouseCapture();
        e.Handled = true;
    }
    void Lost(object s, MouseEventArgs e) => FinishDrag();
    void Wheel(object s, MouseWheelEventArgs e)
    {
        Nudge(e.Delta > 0 ? -1 : 1);
        e.Handled = true;
    }
    void Back(object s, RoutedEventArgs? e) => Nudge(-frameStep);
    void Forward(object s, RoutedEventArgs? e) => Nudge(frameStep);
    void Previous(object s, RoutedEventArgs? e)
    {
        if (ix > 0)
            _ = LoadVideo(list[ix - 1]);
    }
    void Next(object s, RoutedEventArgs? e)
    {
        if (ix >= 0 && ix < list.Length - 1)
            _ = LoadVideo(list[ix + 1]);
    }
    void Keys(object s, KeyEventArgs e)
    {
        if (Shortcuts.IsOpen && e.Key is not (Key.F1 or Key.Escape))
        {
            Shortcuts.IsOpen = false;
            e.Handled = true;
            return;
        }
        if (export != null && e.Key == Key.Escape)
        {
            CancelExportClick(s, e);
            e.Handled = true;
            return;
        }
        if (saving || loading || e.IsRepeat && e.Key != Key.Left && e.Key != Key.Right)
            return;
        switch (e.Key)
        {
            case Key.F1:
                HelpClick(s, e);
                break;
            case Key.O when Keyboard.Modifiers == ModifierKeys.Control:
                Open(s, e);
                break;
            case Key.Space:
                Toggle(s, e);
                break;
            case Key.Left:
            case Key.Right:
                int dir = e.Key == Key.Left ? -1 : 1;
                if (Keyboard.Modifiers == ModifierKeys.Shift)
                    Seek(head + dir);
                else
                    Nudge(dir * (Keyboard.Modifiers == ModifierKeys.Control ? 1 : frameStep));
                break;
            case Key.PageUp:
                Previous(s, e);
                break;
            case Key.PageDown:
                Next(s, e);
                break;
            case Key.Enter:
                if (SaveButton.IsEnabled)
                    Save(s, e);
                break;
            case Key.Escape:
                if (Shortcuts.IsOpen)
                    Shortcuts.IsOpen = false;
                else
                    Close();
                break;
            default:
                return;
        }
        e.Handled = true;
    }
    void Save(object s, RoutedEventArgs e) => Commit(false);
    void Restore(object s, RoutedEventArgs e) => Commit(true);
    async void Commit(bool remove)
    {
        if (saving || loading || drag || running || playing || decoder == null || stamp == null || shot == null)
            return;
        if (remove && MessageBox.Show(this, "移除这个视频的内嵌封面，恢复自动取帧？", "恢复自动缩略图", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            return;
        var pick = shot;
        var before = stamp;
        string path = file;
        if (remux && remove) return;
        bool overwrite = remux && Overwrite.IsChecked == true;
        string output;
        try { output = remux ? Remux.OutputName(path) : path; }
        catch (Exception ex) { Info(ex.Message); return; }
        if (remux && (File.Exists(output) || Directory.Exists(output)))
        {
            Info("同名 MP4 已存在，请选择其他文件名。");
            var dialog = new SaveFileDialog
            {
                Title = "选择新的 MP4 文件名（不覆盖已有文件）",
                FileName = Path.GetFileNameWithoutExtension(path) + " (1).mp4",
                InitialDirectory = Path.GetDirectoryName(path),
                DefaultExt = ".mp4", Filter = "MP4 视频|*.mp4", OverwritePrompt = false
            };
            if (dialog.ShowDialog(this) != true) return;
            output = dialog.FileName;
        }
        void BeginRemux()
        {
            export = new CancellationTokenSource();
            SaveButton.Visibility = Visibility.Collapsed;
            CancelExport.Visibility = Visibility.Visible;
            CancelExport.IsEnabled = true;
        }
        if (remux) BeginRemux();
        saving = true;
        Controls();
        Info(remux ? "正在检查音视频轨道…" : "正在快速保存…");
        Progress.Value = 0;
        Progress.Visibility = Visibility.Visible;
        string done = "";
        bool closeAfterSave = false;
        try
        {
            await Release();
            double last = -1;
            bool moved = false, expanding = false, saved = true;
            string? notice = null;
            await Task.Run(() =>
            {
                byte[]? jpg = remove ? null : Decoder.Encode(pick.Image);
                void ProgressChanged(double p)
                {
                    if (p - last < .012)
                        return;
                    last = p;
                    if (remux && p >= .99)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            CancelExport.IsEnabled = false;
                            Info(overwrite ? "校验完成，正在保存并回收原文件…" : "校验完成，正在保存…");
                        });
                        return;
                    }
                    string label = remux ? (p < .3 ? "正在检查音视频轨道…" : p < .89 ? "正在无损转封装…" : "正在校验轨道和封面…")
                        : expanding ? (p < .54 ? "正在扩展 WMV 文件头并复制视频…" : "正在校验音视频数据…")
                        : p < .35 ? "正在准备索引…" : p < .78 ? "正在写入封面…" : "正在核对封面…";
                    _ = Dispatcher.InvokeAsync(() => { if (saving) { Progress.Value = p; Info(label); } });
                }
                bool ConfirmGrowth(long bytes)
                {
                    expanding = Dispatcher.Invoke(() => MessageBox.Show(this,
                        $"这个 WMV 的文件头空间不足。需要在同一目录临时写入约 {Math.Ceiling(bytes / 1048576d):N0} MB，校验后替换原文件。\n\n音视频不会重新编码。大文件可能耗时较长，是否继续？",
                        "扩展 WMV 文件头", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);
                    return expanding;
                }
                void Export() => notice = Remux.Save(path, output, before, jpg!, ProgressChanged, export!.Token, overwrite, expectedId: sourceId, expectedFormat: format);
                if (remux) Export();
                else if (format == VideoFormat.Mkv) Mkv.Save(path, before, jpg, ProgressChanged, sourceId);
                else if (format == VideoFormat.Wmv) saved = Wmv.Save(path, before, jpg, ConfirmGrowth, ProgressChanged, sourceId);
                else
                {
                    try { moved = Mp4.Save(path, before, jpg, ProgressChanged, sourceId); }
                    catch (Mp4.MdtaRemuxRequired) when (!remove)
                    {
                        // Only a pre-write capacity failure can reach here. The
                        // normal save UI did not offer a recycle checkbox.
                        output = Remux.OutputName(path);
                        saved = Dispatcher.Invoke(() =>
                        {
                            if (MessageBox.Show(this, "索引空间不足，无法快速保存。是否无损转封装并另存为带封面的 MP4？原文件会保留。",
                                "另存 MP4", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return false;
                            remux = mdtaFallback = true;
                            Overwrite.IsChecked = false;
                            ShowSaveMode();
                            BeginRemux();
                            Info("正在检查音视频轨道…");
                            return true;
                        });
                        if (saved) { last = -1; Export(); }
                    }
                }
            });
            closeAfterSave = saved && !remove;
            if (notice != null) MessageBox.Show(this, notice, "已另存 MP4", MessageBoxButton.OK, MessageBoxImage.Warning);
            done = saved ? "已恢复自动缩略图" + (moved ? "  ·  索引已移至片尾" : "") : "封面未保存";
        }
        catch (OperationCanceledException) when (remux) { done = "已取消导出，原文件已保留"; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, remux ? "未能导出 MP4" : "未能保存封面", MessageBoxButton.OK, MessageBoxImage.Warning); done = "封面未保存"; }
        finally
        {
            export?.Dispose();
            export = null;
            CancelExport.Visibility = Visibility.Collapsed;
            SaveButton.Visibility = Visibility.Visible;
            saving = false;
            Progress.Visibility = Visibility.Collapsed;
            Controls();
        }
        if (closeAfterSave)
        {
            // Close only after verifying the write and releasing the file.
            Close();
            return;
        }
        await LoadVideo(path, pick.Time, done);
    }
}
static class Entry
{
    [STAThread] static void Main(string[] args) => FrameCover.Main.Run(args);
}
