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
    public static async Task Run(MainWindow window, string folder, bool quick = false)
    {
        try
        {
            Directory.CreateDirectory(folder);
            AppState.Settings.AutoSpeed = false; // must not change real apps on this PC
            AppState.Settings.AutoLockMinutes = 0;
            AppState.Settings.LockWithWindows = false;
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

            var today = DateOnly.FromDateTime(DateTime.Now);
            var rent = new Core.Tools.Bill { Name = "Rent", Amount = 15000, Due = today.AddMonths(-4), Day = today.Day };
            for (var m = -4; m < 0; m++) rent.Pay(today.AddMonths(m));
            var power = new Core.Tools.Bill { Name = "Electricity", Amount = 1840.50m, Due = today.AddDays(-2), Day = today.AddDays(-2).Day };
            var loan = new Core.Tools.Bill { Name = "Bike EMI", Amount = 4200, Due = today.AddDays(6), Day = today.AddDays(6).Day, Left = 9 };
            AppState.Bills.Bills.AddRange([rent, power, loan]);
            AppState.Bills.Debts.Add(new() { Person = "Asha", Amount = 500, Note = "Lunch", Since = today.AddDays(-10) });
            string[] themes = ["Light", "Dark", "Light", "Dark", "Midnight", "Ocean", "Forest", "Light", "Rose", "Dark", "Light", "Light", "Light"];
            string[] pages = [.. ((System.Windows.Controls.StackPanel)window.FindName("NavList")).Children.OfType<System.Windows.Controls.RadioButton>().Select(b => (string)b.Content)];
            var content = (System.Windows.Controls.ContentControl)window.FindName("Page");
            var nav = ((System.Windows.Controls.StackPanel)window.FindName("NavList")).Children.OfType<System.Windows.Controls.RadioButton>().ToList();
            for (var i = 0; i < pages.Length; i++)
            {
                if (quick && pages[i] is not ("Speed up" or "Settings" or "Duplicates" or "PC health" or "Clean up" or "Startup apps" or "Services")) continue;
                ThemeManager.Apply(themes[i % themes.Length], "Default");
                nav[i].IsChecked = true;
                if (content.Content is BigFilesPage big) await big.Scan(demo, 1);
                if (content.Content is DuplicatesPage same) { MakePhotos(Path.Combine(demo, "Photos")); await same.Scan(demo, 1); await Task.Delay(1000); }
                if (content.Content is PhotosPage photos)
                {
                    MakePhotos(Path.Combine(folder, "photos"));
                    await photos.Scan(Path.Combine(folder, "photos"), false);
                    await Task.Delay(1000);
                }
                if (content.Content is DiskMapPage map) await map.Scan(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..")));
                await Task.Delay(content.Content is HomePage or SpeedPage or CleanPage or HealthPage or ServicesPage or UninstallPage or InternetPage ? 9000 : 500);
                if (content.Content is ServicesPage services) services.Find.Text = "update";
                if (content.Content is CleanPage clean) { clean.Deep.IsChecked = true; clean.Deep.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(5000); }
                if (content.Content is StartupPage) { File.WriteAllText(Path.Combine(AppPaths.Data, "startup.json"), """[{"SignIn":"2026-12-24T09:05:00","Seconds":74,"Apps":[{"Name":"Example chat","Path":"","CpuSeconds":21.4},{"Name":"Example updater","Path":"","CpuSeconds":9.2}]},{"SignIn":"2026-12-23T09:01:00","Seconds":92,"Apps":[]}]"""); nav[i].IsChecked = false; content.Content = null; nav[i].IsChecked = true; await Task.Delay(500); }
                await Save(window, folder, $"{i + 2}-{pages[i]}");
                if (content.Content is HealthPage health) { ((System.Windows.Controls.ScrollViewer)health.Content).ScrollToEnd(); await Save(window, folder, "4b-PC health, lower half"); }
                if (content.Content is SpeedPage speed)
                {
                    ((System.Windows.Controls.ScrollViewer)speed.Content).ScrollToVerticalOffset(300);
                    await Save(window, folder, "3a-Speed up, middle");
                    ((System.Windows.Controls.ScrollViewer)speed.Content).ScrollToEnd();
                    await Save(window, folder, "3b-Speed up, lower half");
                }
            }
            await ShowWallpapers(window, folder, nav, content);
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            foreach (var name in quick ? ["Settings"] : new[] { "Bills", "Uninstall apps", "Disk map", "Internet", "Photos", "Clear history", "Duplicates" })
            {
                nav[Array.IndexOf(pages, name)].IsChecked = true;
                await Task.Delay(name == "Uninstall apps" ? 5000 : 500);
                await Save(window, folder, $"small-{name}");
                if (content.Content is BillsPage { Content: System.Windows.Controls.ScrollViewer all }) { all.ScrollToEnd(); await Save(window, folder, "small-Bills, lower half"); }
            }
            var voice = new VoiceEnrollWindow { Owner = window };
            voice.Show();
            await Save(voice, folder, "a-voice setup");
            voice.Close();
            var bill = new BillWindow(loan, false) { Owner = window };
            bill.Show();
            await Save(bill, folder, "a2-bill");
            bill.Close();
            _ = new DebtWindow(new(), true);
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
            var tray = window.Notify("This is a test message from the SPrimePC build.") ? "ok" : "the tray icon is missing";
            File.WriteAllText(Path.Combine(folder, "result.txt"), tray + "\n" + await CheckTitleBar(window, folder));
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(folder, "result.txt"), e.ToString()); }
        Application.Current.Shutdown();
    }

    static async Task ShowWallpapers(MainWindow window, string folder, List<System.Windows.Controls.RadioButton> nav, System.Windows.Controls.ContentControl content)
    {
        MakePhotos(Path.Combine(folder, "wall"));
        var bad = Path.Combine(folder, "not a picture.jpg");
        File.WriteAllText(bad, "text");
        nav[^1].IsChecked = true;
        var settings = (SettingsPage)content.Content;
        if (Wallpaper.Set(bad) || Wallpaper.On) throw new Exception("a text file was taken as wallpaper");
        settings.UseWallpaper(Path.Combine(folder, "wall", "IMG_20260412_101500.jpg"));
        if (!Wallpaper.On || Wallpaper.Set(bad) || !Wallpaper.On) throw new Exception("the wallpaper was not kept");
        foreach (var theme in new[] { "Light", "Dark" })
            for (var level = 1; level < 3; level++)
            {
                AppState.Settings.WallpaperLevel = level;
                ThemeManager.Apply(theme, "Default");
                nav[^1].IsChecked = true;
                await Save(window, folder, $"w-{theme} {level} settings");
                nav.Single(n => (string)n.Content == "Duplicates").IsChecked = true;
                await Save(window, folder, $"w-{theme} {level} duplicates");
            }
        settings.WallpaperOff.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        if (Wallpaper.On || ((System.Windows.Controls.Image)window.FindName("Wall")).Source is not null) throw new Exception("the wallpaper was not removed");
    }

    [System.Runtime.InteropServices.DllImport("user32")] static extern nint SendMessage(nint window, int message, nint w, nint l);

    /// <summary>Asks Windows what is under each button, then uses all three.</summary>
    static async Task<string> CheckTitleBar(MainWindow window, string folder)
    {
        var bar = (TitleBar)window.FindName("Bar");
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        nint Place(FrameworkElement e, double x) { var p = e.PointToScreen(new Point(x, e.ActualHeight / 2)); return (int)p.Y << 16 | (int)p.X & 0xFFFF; }
        nint Hit(FrameworkElement e, double x) => SendMessage(handle, 0x84, 0, Place(e, x));
        async Task Press(System.Windows.Controls.Button b)
        {
            if (b == bar.MaxButton) { SendMessage(handle, 0xA1, 9, Place(b, 26)); SendMessage(handle, 0xA2, 9, Place(b, 26)); }
            else b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Task.Delay(700);
        }
        var log = $"under the mouse: minimise {Hit(bar.MinButton, 26)} (1), maximise {Hit(bar.MaxButton, 26)} (9), close {Hit(bar.CloseButton, 26)} (1), empty bar {Hit(bar, 300)} (2)\n";
        await Press(bar.MaxButton);
        var close = bar.CloseButton.PointToScreen(new Point(52, 0));
        log += $"maximised: {window.WindowState}, top right corner at {close}, screen {SystemParameters.WorkArea}\n";
        await Save(window, folder, "e-maximised");
        await Press(bar.MaxButton);
        log += $"restored: {window.WindowState} {window.ActualWidth}x{window.ActualHeight}\n";
        await Press(bar.MinButton);
        log += $"minimised: {window.WindowState}\n";
        window.Open();
        await Task.Delay(500);
        await Press(bar.CloseButton);
        return log + $"closed: visible {window.IsVisible}, unlocked {AppState.Unlocked}";
    }

    /// <summary>Made-up landscapes: one twice in different sizes, and one out of focus.</summary>
    static void MakePhotos(string folder)
    {
        Directory.CreateDirectory(folder);
        void Make(string name, int seed, int width, double blur)
        {
            var random = new Random(seed);
            var visual = new DrawingVisual();
            using (var d = visual.RenderOpen())
            {
                d.DrawRectangle(new LinearGradientBrush(Color.FromRgb(120, 180, 230), Color.FromRgb(250, 220, 180), 90), null, new Rect(0, 0, 1200, 800));
                for (var i = 0; i < 60; i++)
                    d.DrawEllipse(new SolidColorBrush(Color.FromRgb((byte)random.Next(40, 140), (byte)random.Next(90, 190), (byte)random.Next(60, 120))), null, new Point(random.Next(1200), random.Next(450, 900)), random.Next(30, 160), random.Next(30, 220));
            }
            if (blur > 0) visual.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = blur };
            var root = new ContainerVisual { Transform = new ScaleTransform(width / 1200.0, width / 1200.0) };
            root.Children.Add(visual);
            var bitmap = new RenderTargetBitmap(width, width * 2 / 3, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            using var file = File.Create(Path.Combine(folder, name));
            new JpegBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } }.Save(file);
        }
        Make("IMG_20260412_101500.jpg", 1, 1200, 0);
        Make("IMG-20260412-WA0003.jpg", 1, 800, 0);
        Make("IMG_20260503_180211.jpg", 2, 1200, 60);
        Make("IMG_20251224_090000.jpg", 3, 1200, 0);
    }

    static async Task Save(Window window, string folder, string name)
    {
        await Task.Delay(400);
        var root = (FrameworkElement)window.Content;
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            var area = new Rect(0, 0, root.ActualWidth + root.Margin.Left + root.Margin.Right, root.ActualHeight + root.Margin.Top + root.Margin.Bottom);
            d.DrawRectangle(window.Background, null, area);
            d.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area }, null, area);
        }
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth + root.Margin.Left + root.Margin.Right), (int)(root.ActualHeight + root.Margin.Top + root.Margin.Bottom), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(file);
    }
}
#endif
