using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class SpeedPage : UserControl
{
    public sealed record FindingView(Finding Finding)
    {
        public string Button => Finding.Fix switch
        {
            SpeedFix.SlowDown => "Slow it down", SpeedFix.Close => "Close it", SpeedFix.PowerMode => "Use best performance",
            SpeedFix.CleanUp => "Open Clean up", SpeedFix.StartupApps => "Open Startup apps", _ => ""
        };
        public Visibility ButtonVisible => Button.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public sealed record AppRow(AppUse App)
    {
        public string Memory => Sizes.Format(App.Memory);
        public string SlowText => AppState.Guard.IsSlowed(App) ? "Normal speed" : "Slow down";
        public Visibility Editable => App.CanChange ? Visibility.Visible : Visibility.Collapsed;
        public bool CloseWhenSlow
        {
            get => AppState.Settings.CloseWhenSlow.Contains(App.Path);
            set
            {
                AppState.Settings.CloseWhenSlow.Remove(App.Path);
                if (value) AppState.Settings.CloseWhenSlow.Add(App.Path);
                AppState.Settings.Save();
            }
        }
    }

    readonly SystemMonitor _monitor = new();
    List<Finding> _findings = [];
    bool _checking;

    public SpeedPage()
    {
        InitializeComponent();
        AutoSwitch.IsChecked = AppState.Settings.AutoSpeed;
        SleepAfter.ItemsSource = SleepTimes.Select(m => $"After {m} minutes");
        SleepAfter.SelectedIndex = Math.Max(0, Array.IndexOf(SleepTimes, AppState.Settings.SleepAfterMinutes));
        SleepSwitch.IsChecked = AppState.Settings.SleepApps;
        LightSwitch.IsChecked = AppState.Settings.EffectsBefore is not null;
        ShowMode();
        AppState.Guard.Happened += _ => Dispatcher.BeginInvoke(ShowLog);
        Loaded += async (_, _) => { ShowLog(); await Check(); };
    }

    void ShowLog()
    {
        Log.ItemsSource = AppState.Guard.Log.Take(8).ToList();
        NoLog.Visibility = AppState.Guard.Log.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public async Task Check()
    {
        if (_checking) return;
        _checking = true;
        CheckButton.IsEnabled = FixButton.IsEnabled = false;
        Status.Text = "Checking your PC";
        Detail.Text = "Measuring for 3 seconds";
        try
        {
            var (pc, apps) = await Task.Run(async () =>
            {
                _monitor.Read(); // starts the measurement
                var use = await AppUsage.MeasureAsync(TimeSpan.FromSeconds(3));
                return (SpeedDoctor.Read(_monitor.Read()), use);
            });
            // Something already slowed down needs no second warning.
            _findings = [.. SpeedDoctor.Diagnose(pc, apps).Where(f => f.Fix != SpeedFix.SlowDown || !AppState.Guard.IsSlowed(f.App!))];
            Findings.ItemsSource = _findings.Select(f => new FindingView(f)).ToList();
            Apps.ItemsSource = apps.OrderByDescending(a => a.Cpu + (double)a.Memory / pc.RamTotal).Take(12).Select(a => new AppRow(a)).ToList();
            Status.Text = _findings.Count == 0 ? "Nothing is slowing your PC down" : $"{Ui.Count(_findings.Count, "thing")} may be slowing your PC down";
            Detail.Text = $"Processor {pc.Cpu:P0} busy, memory {pc.Ram:P0} full";
            FixButton.IsEnabled = _findings.Any(f => f.Safe || f.Fix == SpeedFix.Close);
        }
        catch (Exception e) { Status.Text = "The check didn't finish"; Detail.Text = e.Message; }
        CheckButton.IsEnabled = true;
        _checking = false;
    }

    async void CheckClick(object sender, RoutedEventArgs e) => await Check();

    async void FixClick(object sender, RoutedEventArgs e) => await Ui.Busy(this, async () =>
    {
        var problems = new List<string>();
        foreach (var finding in _findings.Where(f => f.Safe))
            try { Apply(finding); } catch (InvalidOperationException x) { problems.Add(x.Message); }

        // Closing can lose work, so each app is asked about by name.
        foreach (var finding in _findings.Where(f => f.Fix == SpeedFix.Close)) await Close(finding.App!);
        if (problems.Count > 0) Dialog.Info("Some things could not be changed", string.Join("\n\n", problems));
        await Check();
    });

    static void Apply(Finding finding)
    {
        if (finding.Fix == SpeedFix.SlowDown) AppState.Guard.SlowDown(finding.App!, auto: true); // comes back by itself
        else if (finding.Fix == SpeedFix.PowerMode) PowerMode.SetBest();
    }

    async void FindingClick(object sender, RoutedEventArgs e)
    {
        var finding = ((FindingView)((Button)sender).DataContext).Finding;
        var window = (MainWindow)Window.GetWindow(this);
        if (finding.Fix == SpeedFix.CleanUp) { window.ShowPage("Clean up"); return; }
        if (finding.Fix == SpeedFix.StartupApps) { window.ShowPage("Startup apps"); return; }
        await Ui.Busy(this, async () =>
        {
            if (finding.Fix == SpeedFix.Close) await Close(finding.App!); else Apply(finding);
            await Check();
        });
    }

    static async Task Close(AppUse app)
    {
        if (!Dialog.Confirm($"Close {app.Name}?", $"This frees about {Sizes.Format(app.Memory)} of memory. Save your work in it first.", "Close it", true)) return;
        if (app.HasWindow && await AppState.Guard.AskToClose(app, TimeSpan.FromSeconds(8))) return;
        if (app.HasWindow && !Dialog.Confirm($"{app.Name} is still running", "It may be asking you to save, or it keeps running in the background. Ending it now loses anything unsaved.", "End it now", true)) return;
        if (!await AppState.Guard.ForceClose(app))
            Dialog.Info($"{app.Name} could not be closed", "Windows did not allow it. It may be running as administrator.");
    }

    void SlowClick(object sender, RoutedEventArgs e)
    {
        var app = ((AppRow)((Button)sender).DataContext).App;
        try
        {
            if (AppState.Guard.IsSlowed(app)) AppState.Guard.Restore(app);
            else if (!AppState.Guard.SlowDown(app)) Dialog.Info("Nothing to change", $"{app.Name} already runs at low priority, or Windows did not allow the change.");
        }
        catch (Exception x) { Dialog.Error(x); }
        Apps.Items.Refresh();
    }

    async void CloseClick(object sender, RoutedEventArgs e)
    {
        var app = ((AppRow)((Button)sender).DataContext).App;
        await Ui.Busy(this, async () => { await Close(app); await Check(); });
    }

    void AutoClick(object sender, RoutedEventArgs e)
    {
        AppState.Settings.AutoSpeed = AutoSwitch.IsChecked == true;
        AppState.Settings.Save();
        if (!AppState.Settings.AutoSpeed && !AppState.Guard.Hold) AppState.Guard.RestoreAuto();
    }

    static readonly int[] SleepTimes = [10, 30, 60, 120];

    void ShowMode()
    {
        foreach (var button in new[] { ModeOff, ModeWork, ModeGame })
            button.Style = (Style)FindResource((string)button.Tag == AppState.Modes.Mode.ToString() ? "Primary" : typeof(Button));
        ModeText.Text = AppState.Modes.Mode switch
        {
            PcMode.Work => "Work mode is on. Busy background apps are slowed down and the screen stays on.",
            PcMode.Game => "Game mode is on. Windows uses its fastest power mode, all background apps are slowed down and the screen stays on.",
            _ => "Work slows down busy background apps and keeps the screen on. Game also uses the fastest power mode, slows down every background app, and closes the ones you ticked as \"Close when slow\"."
        };
    }

    async void ModeClick(object sender, RoutedEventArgs e)
    {
        var mode = Enum.Parse<PcMode>((string)((Button)sender).Tag);
        if (mode == AppState.Modes.Mode) return;
        await Ui.Busy(this, async () =>
        {
            if (mode == PcMode.Off) AppState.Modes.Stop();
            else
            {
                var (apps, playing) = await Task.Run(async () => (await AppUsage.MeasureAsync(TimeSpan.FromSeconds(1)), Sound.Playing()));
                var problem = await AppState.Modes.Start(mode, apps, playing);
                ShowMode();
                if (problem is not null) Dialog.Info("One thing could not be changed", problem);
            }
            ShowMode();
            Apps.Items.Refresh();
        });
    }

    void SleepClick(object sender, RoutedEventArgs e)
    {
        AppState.Settings.SleepApps = SleepSwitch.IsChecked == true;
        AppState.Settings.Save();
        if (!AppState.Settings.SleepApps) AppState.Guard.WakeAll();
    }

    void SleepAfterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        AppState.Settings.SleepAfterMinutes = SleepTimes[SleepAfter.SelectedIndex];
        AppState.Settings.Save();
    }

    async void LightClick(object sender, RoutedEventArgs e)
    {
        LightSwitch.IsEnabled = false;
        var settings = AppState.Settings;
        try
        {
            if (LightSwitch.IsChecked == true)
            {
                settings.EffectsBefore ??= LightEffects.Read();
                settings.Save(); // before anything changes, so the way back is never lost
                await Task.Run(() => LightEffects.Write(LightEffects.Light()));
            }
            else if (settings.EffectsBefore is { } before)
            {
                await Task.Run(() => LightEffects.Write(before));
                settings.EffectsBefore = null;
                settings.Save();
            }
        }
        catch (Exception x) { Dialog.Error(x); }
        LightSwitch.IsChecked = settings.EffectsBefore is not null;
        LightSwitch.IsEnabled = true;
    }

    /// <summary>The table does not scroll itself, so the wheel should move the page.</summary>
    void PassWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        ((UIElement)((FrameworkElement)sender).Parent).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }
}
