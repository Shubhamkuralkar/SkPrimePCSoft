using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class HomePage : UserControl
{
    const int Points = 60;
    readonly SystemMonitor _monitor = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Queue<double> _cpu = new(), _ram = new();
    int _ticks;
    bool _reading;

    public HomePage()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Update();
        // Only measures while the page is on screen.
        IsVisibleChanged += (_, _) => { if (IsVisible) { Update(); _timer.Start(); } else _timer.Stop(); };
    }

    async void Update()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var slow = _ticks++ % 5 == 0;
            var (now, top, drives) = await Task.Run(() => (_monitor.Read(),
                slow ? SystemMonitor.TopProcesses(7) : null,
                slow ? DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => new
                {
                    Name = $"{(TryLabel(d) is { Length: > 0 } l ? l : "Drive")} ({d.Name[..2]})", Used = 1 - (double)d.TotalFreeSpace / d.TotalSize,
                    Detail = $"{Sizes.Format(d.TotalFreeSpace)} free of {Sizes.Format(d.TotalSize)}"
                }).ToList() : null));
            Uptime.Text = $"PC running for {(now.Uptime.Days > 0 ? now.Uptime.Days + " days " : "")}{now.Uptime.Hours} h {now.Uptime.Minutes} min{(now.Battery is { } b ? $"  ·  Battery {b}%" : "")}";
            CpuText.Text = now.Cpu.ToString("P0");
            RamText.Text = now.Ram.ToString("P0");
            RamDetail.Text = $"{Sizes.Format(now.RamUsed)} of {Sizes.Format(now.RamTotal)} in use";
            Network.Text = $"Download {Sizes.Format(now.DownloadPerSecond)}/s   ·   Upload {Sizes.Format(now.UploadPerSecond)}/s";
            Draw(CpuLine, _cpu, now.Cpu);
            Draw(RamLine, _ram, now.Ram);
            if (top is not null) Processes.ItemsSource = top;
            if (drives is not null) Drives.ItemsSource = drives;
        }
        finally { _reading = false; }
    }

    static string? TryLabel(DriveInfo d) { try { return d.VolumeLabel; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }

    static void Draw(Polyline line, Queue<double> values, double next)
    {
        values.Enqueue(next);
        if (values.Count > Points) values.Dequeue();
        var box = (Border)line.Parent;
        var start = Points - values.Count;
        line.Points = new PointCollection(values.Select((v, i) =>
            new System.Windows.Point((start + i) * box.ActualWidth / (Points - 1), (1 - v) * (box.Height - 4) + 2)));
    }
}
