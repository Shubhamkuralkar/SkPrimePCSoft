using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class InternetPage : UserControl
{
    public sealed record Row(AppTraffic App, double Share, bool Connected)
    {
        public string NowText => Connected ? "Connected" : "";
        public string ReceivedText => Sizes.Format(App.Received);
        public string SentText => Sizes.Format(App.Sent);
        public string TotalText => Sizes.Format(App.Total);
    }

    const int Seconds = 60;
    readonly DispatcherTimer _timer;
    readonly List<(double Down, double Up)> _speeds = [];
    readonly Stopwatch _since = new();
    (string Name, bool Metered, long Received, long Sent)? _last;
    CancellationTokenSource? _test;
    int _load;
    bool _reading;

    public InternetPage()
    {
        InitializeComponent();
        _timer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, async (_, _) => await Measure(), Dispatcher);
        _timer.Stop();
        Loaded += async (_, _) => { _last = null; _timer.Start(); await Load(); };
        Unloaded += (_, _) => { _timer.Stop(); _test?.Cancel(); }; // costs nothing while another page is open
    }

    async Task Measure()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var now = await Task.Run(Internet.Now);
            var time = _since.Elapsed.TotalSeconds;
            _since.Restart();
            if (now is { } n && _last is { } l && l.Name == n.Name && time > 0.2)
            {
                _speeds.Add((Math.Max(0, n.Received - l.Received) * 8 / 1e6 / time, Math.Max(0, n.Sent - l.Sent) * 8 / 1e6 / time));
                if (_speeds.Count > Seconds) _speeds.RemoveAt(0);
                (Down.Text, Up.Text) = (Mbps(_speeds[^1].Down), Mbps(_speeds[^1].Up));
            }
            else if (now is null) { _speeds.Clear(); (Down.Text, Up.Text) = ("Offline", "Offline"); }
            Network.Text = now?.Name ?? "";
            _last = now;
            Draw();
        }
        finally { _reading = false; }
    }

    static string Mbps(double v) => v >= 10 ? $"{v:0} Mbps" : v >= 0.1 ? $"{v:0.0} Mbps" : $"{v * 1000:0} kbps";

    /// <summary>The newest second is at the right edge. Both lines share one scale.</summary>
    double X(int i) => Chart.ActualWidth * (Seconds - _speeds.Count + i) / (Seconds - 1);

    void Draw()
    {
        var most = Math.Max(1, _speeds.Count == 0 ? 0 : _speeds.Max(s => Math.Max(s.Down, s.Up)));
        double Y(double v) => Chart.ActualHeight - 3 - v / most * (Chart.ActualHeight - 8);
        DownLine.Points = new PointCollection(_speeds.Select((s, i) => new Point(X(i), Y(s.Down))));
        UpLine.Points = new PointCollection(_speeds.Select((s, i) => new Point(X(i), Y(s.Up))));
        Scale.Text = $"Top of chart: {Mbps(most)}";
    }

    void ChartSize(object sender, SizeChangedEventArgs e) => Draw();

    void ChartMove(object sender, MouseEventArgs e)
    {
        if (_speeds.Count == 0) return;
        var i = Math.Clamp((int)Math.Round(e.GetPosition(Chart).X / Chart.ActualWidth * (Seconds - 1)) - (Seconds - _speeds.Count), 0, _speeds.Count - 1);
        (Cross.X1, Cross.X2, Cross.Y2) = (X(i), X(i), Chart.ActualHeight);
        Cross.Visibility = Visibility.Visible;
        Hover.Text = $"{(i == _speeds.Count - 1 ? "Now" : $"{_speeds.Count - 1 - i} s ago")}: download {Mbps(_speeds[i].Down)}, upload {Mbps(_speeds[i].Up)}";
    }

    void ChartLeave(object sender, MouseEventArgs e) { Cross.Visibility = Visibility.Collapsed; Hover.Text = "Last 60 seconds"; }

    async void PeriodChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) await Load(); }

    async Task Load()
    {
        var load = ++_load; // a slower, older answer must not replace a newer one
        Status.Text = "Reading what Windows recorded";
        DateTimeOffset since = Period.SelectedIndex switch { 0 => DateTime.Today, 1 => DateTime.Now.AddDays(-7), _ => DateTime.Now.AddDays(-30) };
        try
        {
            var connected = await Task.Run(Internet.Connected);
            var apps = await Task.Run(() => Internet.Usage(since, early => Dispatcher.BeginInvoke(() =>
            {
                if (load != _load || early.Count == 0) return;
                Show(early, connected);
                Status.Text = $"{Sizes.Format(early.Sum(a => a.Total))} on this network. Adding your other networks";
            })));
            if (load != _load) return;
            Show(apps, connected);
            Status.Text = apps.Count == 0 ? "Windows has no records for this period." : $"{Sizes.Format(apps.Sum(a => a.Total))} in total, for everyone who uses this PC";
        }
        catch (Exception e) { if (load == _load) Status.Text = "Windows didn't share this: " + e.Message; }
    }

    void Show(List<AppTraffic> apps, HashSet<string> connected)
    {
        var most = Math.Max(1, apps.Count == 0 ? 0 : apps[0].Total);
        Grid.ItemsSource = apps.Select(a => new Row(a, (double)a.Total / most, a.Program.Length > 0 && connected.Contains(a.Program))).ToList();
    }

    async void TestClick(object sender, RoutedEventArgs e)
    {
        if (_test is not null) { _test.Cancel(); return; }
        if (_last is { Metered: true } && !Dialog.Confirm("Use up to 300 MB?", "Windows says this connection has a data limit. The test may use a lot of it.", "Test anyway")) return;
        using var test = _test = new CancellationTokenSource();
        TestButton.Content = "Stop";
        Result.Visibility = Visibility.Collapsed;
        try
        {
            var status = new Progress<string>(s => { if (_test is not null) TestNote.Text = s; });
            var speed = await Task.Run(() => Internet.TestSpeed(((IProgress<string>)status).Report, test.Token));
            _test = null;
            Result.Text = $"{Mbps(speed.DownMbps)} down, {Mbps(speed.UpMbps)} up";
            Result.Visibility = Visibility.Visible;
            TestNote.Text = $"Delay {speed.DelayMs:0} ms. " + (speed.DownMbps >= 25 ? "Good for video calls and HD video." : speed.DownMbps >= 5 ? "Fine for calls and browsing. Large downloads take a while." : "Slow. Try moving closer to the router.");
        }
        catch (OperationCanceledException) when (test.IsCancellationRequested) { TestNote.Text = "Stopped."; }
        catch (Exception x) when (x is System.Net.Http.HttpRequestException or OperationCanceledException or System.IO.IOException) { TestNote.Text = "The test server could not be reached. You may be offline, or your company network may block it."; }
        finally { _test = null; TestButton.Content = "Test my speed"; }
    }
}
