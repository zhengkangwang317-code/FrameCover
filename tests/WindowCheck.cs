using System.IO;
using System.Windows;
using System.Windows.Controls;


namespace FrameCover;

// Compiled only into the regression runner. Never open user files here.
internal static class WindowCheck
{
    public static void Run(byte[] trailer, bool front = false, bool wmv = false, bool ts = false)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var root = Path.Combine(AppContext.BaseDirectory, "scratch");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "界面测试 " + Guid.NewGuid().ToString("N") + (ts ? ".TS" : wmv ? ".WMV" : ".mp4"));
        var movie = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", ts ? "dual.ts" : wmv ? "sample.wmv" : front ? "front.mp4" : "tail.mp4"));
        File.WriteAllBytes(file, front ? [.. movie, .. Check.Free, .. trailer] : [.. movie, .. trailer]);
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
                if (ts && (w.Reset.IsVisible || w.SaveLabel.Text != "另存 MP4")) throw new Exception("TS actions");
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
                if (ts)
                {
                    if (!File.ReadAllBytes(file).SequenceEqual(movie)) throw new Exception("TS modified");
                    File.Delete(file);
                    file = Path.ChangeExtension(file, ".mp4");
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
