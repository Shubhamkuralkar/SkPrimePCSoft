using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class HealthPage : UserControl
{
    /// <summary>Always an icon and a word together, so nothing depends on telling colours apart.</summary>
    public sealed record ItemView(HealthItem Item)
    {
        public string Word => Item.Level switch { HealthLevel.Good => "Good", HealthLevel.Watch => "Keep an eye on it", HealthLevel.Problem => "Needs attention", _ => "Not known" };
        public string Icon => Item.Level switch { HealthLevel.Good => "\uE73E", HealthLevel.Watch => "\uE7BA", HealthLevel.Problem => "\uEA39", _ => "\uE9CE" };
        public Brush Color => (Brush)Application.Current.Resources[Item.Level switch { HealthLevel.Good => "Good", HealthLevel.Problem => "Danger", HealthLevel.Watch => "Text", _ => "Muted" }];
        public double Meter => Item.Meter ?? 0;
        public Visibility MeterVisible => Item.Meter is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public HealthPage()
    {
        InitializeComponent();
        _heat.Tick += async (_, _) => await ShowHeat();
        Loaded += async (_, _) => { _heat.Start(); ShowDrives(); await Task.WhenAll(ShowHeat(), Check()); };
        Unloaded += (_, _) => _heat.Stop();
    }

    public sealed record DriveView(DriveState Drive)
    {
        public string Title => Drive.Label.Length > 0 ? $"{Drive.Letter}: {Drive.Label}" : $"{Drive.Letter}:";
        public string Last => Drive.LastOptimised is { } t ? (DateTime.Now - t).TotalDays switch { < 1 => "Optimised in the last day", < 2 => "Optimised yesterday", var d => $"Optimised {(int)d} days ago" } : "Last optimised: not known";
    }

    readonly System.Windows.Threading.DispatcherTimer _heat = new() { Interval = TimeSpan.FromSeconds(10) };
    bool _readingHeat;

    async Task ShowHeat()
    {
        if (_readingHeat) return;
        _readingHeat = true;
        try
        {
            var sensors = await Task.Run(Heat.Read);
            var view = new ItemView(Heat.Item(sensors));
            (HeatIcon.Text, HeatIcon.Foreground, HeatWord.Text, HeatValue.Text, HeatAdvice.Text) = (view.Icon, view.Color, view.Word, view.Item.Value, view.Item.Advice);
            HeatAll.Text = string.Join("  ·  ", sensors.Select(s => $"{s.Name} {s.Celsius:0} °C"));
        }
        catch (Exception e) { HeatValue.Text = "Could not be read: " + e.Message; }
        _readingHeat = false;
    }

    async void ShowDrives() => Drives.ItemsSource = (await Task.Run(DriveCare.List)).Select(d => new DriveView(d)).ToList();

    async void OptimiseClick(object sender, RoutedEventArgs e) => await Care(sender, "Optimising drive {0}:. An SSD takes a minute, a hard disk can take hours. You can keep using the PC.", DriveCare.Optimise);
    async void CheckDriveClick(object sender, RoutedEventArgs e) => await Care(sender, "Checking drive {0}: for errors. You can keep using the PC.", DriveCare.Check);

    async Task Care(object sender, string busy, Func<string, Task<string>> job)
    {
        var letter = ((DriveView)((Button)sender).DataContext).Drive.Letter;
        Drives.IsEnabled = false;
        CareStatus.Text = string.Format(busy, letter);
        try { CareStatus.Text = await job(letter); }
        catch (OperationCanceledException x) { CareStatus.Text = x.Message; }
        catch (Exception x) { CareStatus.Text = "That didn't work. " + x.Message; }
        Drives.IsEnabled = true;
        ShowDrives();
    }

    public async Task Check()
    {
        if (!CheckButton.IsEnabled) return;
        CheckButton.IsEnabled = false;
        Status.Text = "Checking";
        try
        {
            var report = await Task.Run(PcHealth.Read);
            Items.ItemsSource = report.Items.Select(i => new ItemView(i)).ToList();
            Crashes.ItemsSource = report.Crashes.Take(10).ToList();
            CrashCard.Visibility = report.Crashes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var problems = report.Items.Count(i => i.Level == HealthLevel.Problem);
            var watch = report.Items.Count(i => i.Level == HealthLevel.Watch);
            Status.Text = problems > 0 ? $"{Ui.Count(problems, "thing needs", "things need")} attention" : watch > 0 ? $"No problems, {Ui.Count(watch, "thing")} to keep an eye on" : "Your PC is in good health";
        }
        catch (Exception e) { Status.Text = "The check didn't finish: " + e.Message; }
        CheckButton.IsEnabled = true;
    }

    async void CheckClick(object sender, RoutedEventArgs e) => await Check();
}
