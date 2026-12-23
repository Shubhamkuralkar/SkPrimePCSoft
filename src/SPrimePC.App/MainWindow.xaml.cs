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
    readonly System.Windows.Forms.NotifyIcon _tray;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    bool _exiting, _backingUp;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.StyleTitleBar(this);
        InputBindings.Add(new KeyBinding(new Command(Lock), Key.L, ModifierKeys.Control));

        using var icon = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))!.Stream;
        _tray = new System.Windows.Forms.NotifyIcon { Icon = new System.Drawing.Icon(icon), Text = "SPrimePC", Visible = true, ContextMenuStrip = new() };
        _tray.ContextMenuStrip.Items.Add("Open SPrimePC", null, (_, _) => Open());
        _tray.ContextMenuStrip.Items.Add("Lock now", null, (_, _) => Lock());
        _tray.ContextMenuStrip.Items.Add("Exit", null, (_, _) => Exit());
        _tray.DoubleClick += (_, _) => Open();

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
        ShowGate();
    }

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
                "Lock files" => new LockPage(), "Big files" => new BigFilesPage(), "Duplicates" => new DuplicatesPage(),
                "Clean up" => new CleanPage(), "Startup apps" => new StartupPage(), "Backup" => new BackupPage(),
                "Settings" => new SettingsPage(), _ => new HomePage()
            };
        Page.Content = page;
    }

    async void Tick()
    {
        var minutes = AppState.Settings.AutoLockMinutes;
        if (AppState.Unlocked && minutes > 0 && SystemMonitor.IdleTime() >= TimeSpan.FromMinutes(minutes)) Lock();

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

    public void Notify(string text) => _tray.ShowBalloonTip(4000, "SPrimePC", text, System.Windows.Forms.ToolTipIcon.Info);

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
        _tray.Visible = false;
        _tray.Dispose();
        Application.Current.Shutdown();
    }
}
