using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class BackupPage : UserControl
{
    static readonly SemaphoreSlim One = new(1, 1);

    public BackupPage() { InitializeComponent(); Refresh(); }

    static List<BackupJob> Jobs => AppState.Settings.Backups;

    public void Refresh()
    {
        List.ItemsSource = Jobs.ToList();
        Empty.Visibility = Jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void AddClick(object sender, RoutedEventArgs e)
    {
        if (Place.PickFolder("Which folder should be backed up?") is not { } source) return;
        if (Place.PickFolder("Where should the backup be saved?") is not { } destination) return;
        if (Backup.WhyInvalid(source, destination) is { } reason) { Dialog.Info("That won't work", reason); return; }
        var job = new BackupJob { Source = source, Destination = destination };
        if (Jobs.Any(j => string.Equals(j.Target, job.Target, StringComparison.OrdinalIgnoreCase)))
        {
            Dialog.Info("That name is taken", "Another backup already saves to " + job.Target + ". Choose a different location.");
            return;
        }
        Jobs.Add(job);
        AppState.Settings.Save();
        Refresh();
    }

    void DailyClick(object sender, RoutedEventArgs e) => AppState.Settings.Save();

    async void RunClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        await Ui.Busy(button, async () =>
        {
            button.Content = "Copying";
            await RunJob((BackupJob)button.DataContext, null, default);
            Refresh();
        });
    }

    void RemoveClick(object sender, RoutedEventArgs e)
    {
        var job = (BackupJob)((Button)sender).DataContext;
        if (!Dialog.Confirm("Stop backing up this folder?", "Files that were already copied stay in " + job.Target + ".", "Stop backing up")) return;
        Jobs.Remove(job);
        AppState.Settings.Save();
        Refresh();
    }

    public static async Task RunJob(BackupJob job, Action<string>? status, CancellationToken ct)
    {
        await One.WaitAsync(ct);
        try
        {
            var result = await Task.Run(() => Backup.Run(job, status, ct), ct);
            job.LastResult = $"Last backup {DateTime.Now:dd MMM, HH:mm}: {Ui.Count(result.Copied, "file")} copied, {Sizes.Format(result.Bytes)}" +
                             (result.Failed.Count > 0 ? $". {result.Failed.Count} could not be copied" : "");
        }
        catch (Exception e) when (e is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            job.LastResult = $"Failed {DateTime.Now:dd MMM, HH:mm}: {e.Message}";
        }
        finally
        {
            job.LastRun = DateTime.Now;
            AppState.Settings.Save();
            One.Release();
        }
    }
}
