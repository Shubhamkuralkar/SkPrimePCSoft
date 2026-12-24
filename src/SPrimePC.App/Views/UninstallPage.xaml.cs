using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class UninstallPage : UserControl
{
    public sealed record Row(InstalledApp App)
    {
        public string Under => App.Caution is null ? App.Publisher : $"{App.Publisher}  ·  {App.Caution}";
        public string SizeText => App.Size > 0 ? Sizes.Format(App.Size) : "Not known";
        public string UsedText => App.LastUsed?.ToString("dd MMM yyyy") ?? "Not known";
        public string InstalledText => App.Installed?.ToString("dd MMM yyyy") ?? "";
        public Visibility CanRemove => App.Blocked is null ? Visibility.Visible : Visibility.Collapsed;
    }

    List<InstalledApp> _apps = [];
    CancellationTokenSource? _wait;

    public UninstallPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => { if (_wait is null) await Load(); };
    }

    public async Task Load()
    {
        Status.Text = "Reading installed apps";
        _apps = await Task.Run(Uninstaller.List);
        Refresh();
        Status.Text = $"{Ui.Count(_apps.Count, "app")}, {Sizes.Format(_apps.Sum(a => a.Size))} in total";
    }

    void ViewChanged(object sender, TextChangedEventArgs e) => Refresh();
    void SortChanged(object sender, SelectionChangedEventArgs e) => Refresh();

    void Refresh()
    {
        if (Grid is null) return;
        var text = Search.Text.Trim();
        var apps = _apps.Where(a => text.Length == 0 || a.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || a.Publisher.Contains(text, StringComparison.CurrentCultureIgnoreCase));
        apps = SortBy.SelectedIndex switch
        {
            // Apps with no known date go last, because "not known" does not mean unused.
            1 => apps.OrderBy(a => a.LastUsed ?? DateTime.MaxValue).ThenByDescending(a => a.Size),
            2 => apps.OrderByDescending(a => a.Installed ?? DateTime.MinValue),
            3 => apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase), _ => apps.OrderByDescending(a => a.Size)
        };
        Grid.ItemsSource = apps.Select(a => new Row(a)).ToList();
    }

    void StoreClick(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
    void StopClick(object sender, RoutedEventArgs e) => _wait?.Cancel();

    async void RemoveClick(object sender, RoutedEventArgs e)
    {
        var app = ((Row)((Button)sender).DataContext).App;
        var caution = app.Caution is null ? "" : $"\n\nBe careful: {char.ToLower(app.Caution[0])}{app.Caution[1..]}.";
        if (!Dialog.Confirm($"Uninstall {app.Name}?", $"Its own uninstaller will open and may ask for administrator permission. Save any work in the app first.{caution}", "Uninstall", true)) return;
        Grid.IsEnabled = false;
        using var wait = _wait = new CancellationTokenSource();
        try
        {
            using var process = Uninstaller.Start(app);
            Status.Text = $"Waiting for the {app.Name} uninstaller to finish";
            StopButton.Visibility = Visibility.Visible;
            if (!await Gone(app, process, wait.Token)) { await Load(); Status.Text = $"{app.Name} is still installed."; return; }
            await Load();
            await CleanUp(app);
        }
        catch (System.ComponentModel.Win32Exception x) when (x.NativeErrorCode == 1223) { Status.Text = "Cancelled. Nothing was removed."; }
        catch (OperationCanceledException) { await Load(); }
        catch (Exception x) { Dialog.Error(x); await Load(); }
        finally { _wait = null; StopButton.Visibility = Visibility.Collapsed; Grid.IsEnabled = true; }
    }

    /// <summary>Many uninstallers hand over to a second program, so the app's own entry is what tells us it is done.</summary>
    static async Task<bool> Gone(InstalledApp app, Process? process, CancellationToken ct)
    {
        DateTime? ended = null;
        while (app.StillInstalled)
        {
            await Task.Delay(1000, ct);
            if (process is null || process.HasExited) ended ??= DateTime.UtcNow;
            if (ended is not null && DateTime.UtcNow - ended > TimeSpan.FromSeconds(60)) return false;
        }
        return true;
    }

    async Task CleanUp(InstalledApp app)
    {
        Status.Text = $"{app.Name} was removed. Looking for leftovers";
        var leftovers = await Task.Run(() => Uninstaller.FindLeftovers(app, _apps));
        var text = $"{app.Name} was removed.";
        if (leftovers.Count > 0 && Dialog.Confirm("Remove leftover settings too?",
                $"{app.Name} left {Sizes.Format(leftovers.Sum(l => l.Size))} of settings and data:\n\n{string.Join("\n", leftovers.Select(l => l.Path))}\n\nKeep them if you may install it again. They go to the Recycle Bin.", "Move to Recycle Bin"))
        {
            var owner = Ui.Handle;
            var left = await Task.Run(() => Deleter.RecycleLeftovers(leftovers.Select(l => l.Path), owner));
            text += left.Count == 0 ? " Its leftovers are in the Recycle Bin." : $" {Ui.Count(left.Count, "folder")} could not be moved.";
        }
        if (app.Folder is not null && System.IO.Directory.Exists(app.Folder)) text += $" Some files remain in {app.Folder}.";
        Status.Text = text;
    }
}
