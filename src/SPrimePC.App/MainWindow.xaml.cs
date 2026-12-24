using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using SPrimePC.App.Views;
using SPrimePC.Core.Tools;

namespace SPrimePC.App;

public partial class MainWindow : Window
{
    readonly Dictionary<string, UserControl> _pages = [];
    readonly Tray _tray;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly SystemMonitor _monitor = new();
    readonly ForegroundWatcher _front;
    bool _exiting, _backingUp, _guarding, _checkingHealth, _watchingApps, _watchingHeat;
    DateTime _appsChecked, _heatChecked, _heatTold;
    int _tooHot;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => { ThemeManager.StyleTitleBar(this); Bar.Attach(this); };
        InputBindings.Add(new KeyBinding(new Command(Lock), Key.L, ModifierKeys.Control));

        _tray = new Tray(Open, ("Open SPrimePC", Open), ("Lock now", Lock), ("Exit", Exit));

        SystemEvents.SessionSwitch += (_, e) => Dispatcher.BeginInvoke(() =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock && AppState.Settings.LockWithWindows) Lock();
        });
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (AppState.Settings.Theme == "System") ThemeManager.Apply("System", AppState.Settings.Accent);
        });
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        AppState.Guard.Happened += e => { if (e.Important) Dispatcher.BeginInvoke(() => Notify(e.Text)); };
        AppState.Modes.PutPowerBack();
        _front = new(process => AppState.Guard.Wake(process));
        _ = MeasureStart();
        ShowGate();
        ShowWallpaper();
    }

    /// <summary>The theme colour lies behind the picture, so the picture takes on its tone and text stays readable.</summary>
    public void ShowWallpaper() => (Wall.Source, Wall.Opacity) = (Wallpaper.Load(), Wallpaper.Strength);

    sealed class Command(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }

    public void Open()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        (Gate.Content as LockView)?.Opened();
    }

    public void StartHidden() { /* the tray icon is already there; the window is created on demand */ }

    /// <summary>Opens a page the same way the menu does.</summary>
    public void ShowPage(string page) => NavList.Children.OfType<RadioButton>().Single(b => (string)b.Content == page).IsChecked = true;

    void ShowGate()
    {
        Shell.Visibility = Visibility.Collapsed;
        if (AppState.Vault is null) Gate.Content = new SetupView(Unlock);
        else Gate.Content = new LockView(Unlock);
    }

    void Unlock(byte[] key)
    {
        AppState.SetKey(key);
        (Gate.Content as LockView)?.Stop();
        Gate.Content = null;
        Shell.Visibility = Visibility.Visible;
        if (Page.Content is null) NavHome.IsChecked = true;
    }

    public void Lock()
    {
        if (!AppState.Unlocked) return;
        foreach (Window window in OwnedWindows.OfType<Window>().ToList()) window.Close();
        AppState.SetKey(null);
        ShowGate();
    }

    void LockClick(object sender, RoutedEventArgs e) => Lock();

    void Navigate(object sender, RoutedEventArgs e) => Go((string)((RadioButton)sender).Content);

    public void Go(string name)
    {
        // Pages are kept, so a scan or an encryption carries on while you look at something else.
        if (!_pages.TryGetValue(name, out var page))
            _pages[name] = page = name switch
            {
                "Internet" => new InternetPage(), "Photos" => new PhotosPage(), "Clear history" => new HistoryPage(),
                "PC health" => new HealthPage(), "Disk map" => new DiskMapPage(), "Uninstall apps" => new UninstallPage(), "Bills" => new BillsPage(),
                "Speed up" => new SpeedPage(), "Lock files" => new LockPage(), "Big files" => new BigFilesPage(), "Duplicates" => new DuplicatesPage(),
                "Clean up" => new CleanPage(), "Startup apps" => new StartupPage(), "Backup" => new BackupPage(),
                "Services" => new ServicesPage(), "Settings" => new SettingsPage(), _ => new HomePage()
            };
        Page.Content = page;
    }

    async void Tick()
    {
        var minutes = AppState.Settings.AutoLockMinutes;
        if (AppState.Unlocked && minutes > 0 && SystemMonitor.IdleTime() >= TimeSpan.FromMinutes(minutes)) Lock();

        _ = WatchSpeed();
        RemindBills();
        _ = WatchHealth();
        _ = WatchApps();
        _ = WatchHeat();

        if (_backingUp) return;
        _backingUp = true;
        try
        {
            foreach (var job in AppState.Settings.Backups.Where(j => j.IsDue(DateTime.Now)).ToList())
                await BackupPage.RunJob(job, null, default);
            (_pages.GetValueOrDefault("Backup") as BackupPage)?.Refresh();
        }
        finally { _backingUp = false; }
    }

    void RemindBills()
    {
        if (AppState.Vault is null || AppState.Bills.Problem is not null) return;
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var due = AppState.Bills.TakeReminders(today);
            // Names only: anyone looking at the screen could read an amount.
            if (due.Count > 0) Notify(string.Join("\n", due.Take(4).Select(b => $"{b.Name}: {BillBook.DueText(b.Due, today).ToLower()}")) + (due.Count > 4 ? $"\nand {due.Count - 4} more" : ""));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { /* the disk was busy; the next check tries again */ }
    }

    /// <summary>Once a day. Each problem is announced once, and again only if it went away and came back.</summary>
    async Task WatchHealth()
    {
        var settings = AppState.Settings;
        if (_checkingHealth || AppState.Vault is null || DateTime.Now - settings.HealthChecked < TimeSpan.FromDays(1)) return;
        _checkingHealth = true;
        try
        {
            var report = await Task.Run(PcHealth.Read);
            var problems = report.Items.Where(i => i.Level == HealthLevel.Problem).ToList();
            var fresh = problems.Where(i => !settings.HealthAnnounced.Contains(i.Title)).ToList();
            settings.HealthAnnounced = [.. problems.Select(p => p.Title)];
            settings.HealthChecked = DateTime.Now;
            settings.Save();
            if (fresh.Count > 0) Notify(string.Join("\n", fresh.Select(i => $"{i.Title}: {i.Value}")));
        }
        finally { _checkingHealth = false; }
    }

    async Task WatchSpeed()
    {
        if (_guarding) return;
        _guarding = true;
        try
        {
            var now = await Task.Run(_monitor.Read);
            await AppState.Guard.AutoCheck(AppState.Settings.AutoSpeed, now.Cpu, now.Ram, AppUsage.FrontProcess(), AppState.Settings.CloseWhenSlow,
                () => Task.Run(() => AppUsage.MeasureAsync(TimeSpan.FromSeconds(2))));
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or System.IO.IOException) { /* an app ended meanwhile; try again next time */ }
        finally { _guarding = false; }
    }

    static async Task MeasureStart()
    {
        try { await StartupTimer.Watch(); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException) { /* measured again at the next start */ }
    }

    /// <summary>Every 30 seconds, and only when a mode or sleeping apps is on.</summary>
    async Task WatchApps()
    {
        AppState.Sleeper.Seen(AppUsage.PathOf(AppUsage.FrontProcess()), DateTime.Now);
        var settings = AppState.Settings;
        if (_watchingApps || DateTime.Now - _appsChecked < TimeSpan.FromSeconds(30) || AppState.Modes.Mode == PcMode.Off && !settings.SleepApps) return;
        _watchingApps = true;
        try
        {
            var (apps, playing) = await Task.Run(async () => (await AppUsage.MeasureAsync(TimeSpan.FromSeconds(2)), Sound.Playing()));
            AppState.Modes.Check(apps, playing);
            if (settings.SleepApps)
                foreach (var app in AppState.Sleeper.Unused(apps, playing, TimeSpan.FromMinutes(settings.SleepAfterMinutes), DateTime.Now).Where(a => !AppState.Guard.IsSlowed(a)))
                    AppState.Guard.PutToSleep(app);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or System.IO.IOException) { /* an app ended meanwhile; try again next time */ }
        finally { _watchingApps = false; _appsChecked = DateTime.Now; }
    }

    /// <summary>Warns only when the PC stays too hot for several minutes, and at most every two hours.</summary>
    async Task WatchHeat()
    {
        if (_watchingHeat || DateTime.Now - _heatChecked < TimeSpan.FromMinutes(2)) return;
        _watchingHeat = true;
        try
        {
            var sensors = await Task.Run(Heat.Read);
            _tooHot = sensors.Any(s => s.Celsius >= Heat.TooHot) ? _tooHot + 1 : 0;
            if (_tooHot < 2 || DateTime.Now - _heatTold < TimeSpan.FromHours(2)) return;
            _heatTold = DateTime.Now;
            Notify($"Your PC is very hot ({sensors[0].Celsius:0} °C). Free the air vents and close heavy apps.");
        }
        finally { _watchingHeat = false; _heatChecked = DateTime.Now; }
    }

    public bool Notify(string text) => _tray.Notify(text);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            if (AppState.Settings.CloseToTray && AppState.Vault is not null)
            {
                Lock();
                (Gate.Content as LockView)?.Stop();
                Hide();
            }
            else Exit();
        }
        base.OnClosing(e);
    }

    public void Exit()
    {
        if (LockPage.Working && !Dialog.Confirm("Still working", "Files are being locked or unlocked. If you exit now, that job stops. Nothing is lost, but an unfinished copy may be left next to your files.", "Exit anyway", true)) return;
        _exiting = true;
        _front.Dispose();
        AppState.Modes.Stop();
        AppState.Guard.RestoreAll(); // never leave other apps slowed down behind us
        _tray.Dispose();
        Application.Current.Shutdown();
    }
}
