#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SPrimePC.App.Views;
using SPrimePC.Core.Security;

namespace SPrimePC.App;

/// <summary>Developer aid: walks through every page with throwaway data and saves pictures of our own window only.</summary>
static class Screenshots
{
    public static async Task Run(MainWindow window, string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            window.Show();
            await Save(window, folder, "0-setup");
            var made = KeyVault.Create(KeyVault.DefaultPath, "2468");
            AppState.Vault = made.Vault;
            var demo = Path.Combine(folder, "demo");
            Directory.CreateDirectory(demo);
            var data = new byte[3 << 20];
            new Random(1).NextBytes(data);
            foreach (var n in new[] { "Holiday video.mp4", "Holiday video copy.mp4" }) File.WriteAllBytes(Path.Combine(demo, n), data);
            File.WriteAllBytes(Path.Combine(demo, "Old project.zip"), data[..(2 << 20)]);
            AppState.SetKey(made.MasterKey);
            window.Lock();
            await Save(window, folder, "1-locked");

            var gate = (LockView)((System.Windows.Controls.ContentControl)window.FindName("Gate")).Content;
            gate.Pin.Password = "2468"; // the real path: type the PIN and press Unlock
            gate.PinButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            for (var i = 0; i < 50 && !AppState.Unlocked; i++) await Task.Delay(100);
            if (!AppState.Unlocked) throw new Exception("PIN unlock did not work");

            string[] themes = ["Light", "Dark", "Midnight", "Ocean", "Forest", "Rose", "Dark", "Light"];
            string[] pages = ["Overview", "Lock files", "Big files", "Duplicates", "Clean up", "Startup apps", "Backup", "Settings"];
            var content = (System.Windows.Controls.ContentControl)window.FindName("Page");
            var nav = ((System.Windows.Controls.StackPanel)window.FindName("NavList")).Children.OfType<System.Windows.Controls.RadioButton>().ToList();
            for (var i = 0; i < pages.Length; i++)
            {
                ThemeManager.Apply(themes[i], "Default");
                nav[i].IsChecked = true;
                if (content.Content is BigFilesPage big) await big.Scan(demo, 1);
                if (content.Content is DuplicatesPage same) await same.Scan(demo, 1);
                await Task.Delay(i is 0 or 4 ? 6000 : 500);
                await Save(window, folder, $"{i + 2}-{pages[i]}");
            }
            var voice = new VoiceEnrollWindow { Owner = window };
            voice.Show();
            await Save(voice, folder, "a-voice setup");
            voice.Close();
            _ = new FaceEnrollWindow(); // loads its layout; the camera only starts when it is shown
            async void Capture(string name)
            {
                await Task.Delay(500);
                var dialog = Application.Current.Windows.OfType<Dialog>().Single();
                await Save(dialog, folder, name);
                dialog.Close();
            }
            Capture("b-choose");
            Dialog.Choose("Lock Photos", "How should it be locked?", "Lock", ("Encrypt (strongest)", "Turns it into one scrambled file."), ("Quick lock", "Instant, any size."));
            Capture("c-confirm");
            Dialog.Confirm("Delete 2 files forever?", "3.0 MB. This can't be undone.", "Delete forever", true);
            Capture("d-pin");
            Dialog.AskNewPin("Change your PIN");
            File.WriteAllText(Path.Combine(folder, "result.txt"), "ok");
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(folder, "result.txt"), e.ToString()); }
        Application.Current.Shutdown();
    }

    static async Task Save(Window window, string folder, string name)
    {
        await Task.Delay(400);
        var root = (FrameworkElement)window.Content;
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            d.DrawRectangle(window.Background, null, area);
            d.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area }, null, area);
        }
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(file);
    }
}
#endif
