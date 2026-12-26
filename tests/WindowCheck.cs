using System.IO;
using System.Windows;
using System.Windows.Controls;


namespace FrameCover;

// Compiled only into the regression runner. Never open user files here.
internal static class WindowCheck
{
    public static void Run(byte[] trailer, bool front = false, bool wmv = false, bool ts = false, bool fragment = false, bool mkv = false,
        bool mdta = false, bool fallback = false, bool disguised = false, bool dual = false, bool lateAvc = false)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var root = Path.Combine(AppContext.BaseDirectory, "scratch");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "界面测试 " + Guid.NewGuid().ToString("N") + (ts && !disguised ? ".TS" : mkv ? ".MKV" : wmv ? ".WMV" : ".mp4"));
        var movie = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", ts ? "dual.ts" : wmv ? "sample.wmv" : front ? "front.mp4" : "tail.mp4"));
        if (lateAvc) movie = Check.MakeLateAvc(file);
        if (dual) movie = Check.DualIndex(movie);
        File.WriteAllBytes(file, front ? [.. movie, .. Check.Free, .. trailer] : [.. movie, .. trailer]);
        if (mdta)
        {
            Check.MakeMdta(file, fallback ? "open" : "tail");
            movie = File.ReadAllBytes(file);
        }
        if (mkv)
        {
            Check.MakeMkv(file);
            byte[] jpeg;
            using (var d = new Decoder(file)) jpeg = Decoder.Encode(d.At(1.5).Image);
            Mkv.Save(file, Stamp.Read(file), jpeg);
        }
        if (fragment)
        {
            Check.MakeFragment(Path.Combine(AppContext.BaseDirectory, "fixtures", "dual.ts"), file);
            movie = File.ReadAllBytes(file);
        }
        if (wmv)
        {
            byte[] picture;
            using (var d = new Decoder(file)) picture = Decoder.Encode(d.At(2).Image);
            Wmv.Save(file, Stamp.Read(file), picture, _ => true);
        }
        var w = new Main
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = -12000, Top = 0, Width = 640, Height = 460
        };
        bool closed = false;
        w.Closed += (_, _) => closed = true;
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static async Task Wait(Func<bool> ready)
        {
            for (int i = 0; i < 300; ++i)
            {
                if (ready()) return;
                await Task.Delay(50);
            }
            throw new TimeoutException("UI did not reach the expected state");
        }
        w.Loaded += async (_, _) =>
        {
            try
            {
                // Exercise the same loader as opening from Explorer.
                await w.OpenForTest(file);
                await Wait(() => w.SaveButton.IsEnabled);
                if (disguised && !w.Status.Text.Contains("TS → MP4")) throw new Exception("Missing actual format");
                if (mkv && (!w.Reset.IsEnabled || w.SaveLabel.Text != "设为封面")) throw new Exception("MKV actions");
                if (w.Overwrite.IsVisible != (ts || fragment || fallback)) throw new Exception("Unexpected overwrite control");
                if (ts || fragment || fallback)
                {
                    if (w.Reset.IsVisible || w.Overwrite.IsChecked != true || w.SaveLabel.Text != (fallback ? "转封装" : "转为 MP4"))
                        throw new Exception("Default remux actions");
                    w.UpdateLayout();
                    var toggle = w.Overwrite.TranslatePoint(new Point(), w.Playback);
                    if (w.Transport.TranslatePoint(new Point(w.Transport.ActualWidth, 0), w.Playback).X > toggle.X ||
                        toggle.X + w.Overwrite.ActualWidth > w.FrameChoices.TranslatePoint(new Point(), w.Playback).X ||
                        w.FrameChoices.TranslatePoint(new Point(w.FrameChoices.ActualWidth, 0), w.Playback).X > w.Playback.ActualWidth + 1)
                        throw new Exception("Frame choices overlap");
                    w.Overwrite.IsChecked = false;
                    w.Overwrite.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    if (w.SaveLabel.Text != "另存 MP4") throw new Exception("Keep original action");
                }
                Click(w.ThemeButton);
                Click(w.ThemeButton);
                var choices = ((StackPanel)w.FrameChoices.Child).Children.Cast<RadioButton>().ToList();
                if ((string)choices.Single(x => x.IsChecked == true).Tag != "10")
                    throw new Exception("Incorrect initial frame step");
                foreach (var choice in choices)
                {
                    choice.IsChecked = true;
                    string before = w.Now.Text;
                    Click(w.ForwardButton);
                    await Wait(() => w.SaveButton.IsEnabled && w.Now.Text != before);
                }
                Click(w.SaveButton);
                await Wait(() => closed);
                if (ts || fragment || fallback)
                {
                    if (!File.ReadAllBytes(file).SequenceEqual(movie)) throw new Exception("Source modified");
                    File.Delete(file);
                    file = ts && !disguised ? Path.ChangeExtension(file, ".mp4") : Path.ChangeExtension(file, null) + " (封面).mp4";
                }
                if (!VideoFile.HasCover(file)) throw new Exception("Closed without embedded artwork");
                if (!File.ReadAllBytes(file).AsSpan().EndsWith(trailer)) throw new Exception("Lost trailing padding");
                Console.WriteLine("Window, themes, frame choices, save and auto-close passed.");
                File.Delete(file);
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        };
        Environment.ExitCode = app.Run(w);
    }
}

public partial class Main
{
    internal Task OpenForTest(string path) => LoadVideo(path);
}
