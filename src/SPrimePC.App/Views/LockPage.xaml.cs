using System.IO;
using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Security;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class LockPage : UserControl
{
    CancellationTokenSource? _cancel;

    public static bool Working { get; private set; }

    public LockPage()
    {
        InitializeComponent();
        AllowDrop = true;
        Background = System.Windows.Media.Brushes.Transparent; // so drops land anywhere on the page
        Drop += async (_, e) => { if (!Working && e.Data.GetData(DataFormats.FileDrop) is string[] paths) await LockPaths(paths); };
        Refresh();
    }

    static Locker Locker => AppState.Locker;

    void Refresh()
    {
        List.ItemsSource = Locker.Items.OrderByDescending(i => i.LockedUtc).ToList();
        Empty.Visibility = Locker.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task Work(Func<IProgress<Progress>, CancellationToken, Task> work)
    {
        if (Working) return;
        Working = true;
        using var cancel = _cancel = new CancellationTokenSource();
        Actions.IsEnabled = List.IsEnabled = false;
        Cancel.IsEnabled = true;
        WorkText.Text = "Preparing";
        WorkBar.Value = 0;
        WorkCard.Visibility = Visibility.Visible;
        var last = 0L;
        var progress = new Progress<Progress>(p =>
        {
            if (Environment.TickCount64 - last < 60 && p.Fraction < 1) return;
            last = Environment.TickCount64;
            WorkText.Text = p.Text;
            WorkBar.Value = p.Fraction;
        });
        try { await work(progress, cancel.Token); }
        catch (OperationCanceledException e) when (e.InnerException is null) { Dialog.Info("Cancelled", "Nothing was changed."); }
        catch (Exception e) { Dialog.Error(e); }
        finally
        {
            Working = false;
            _cancel = null;
            WorkCard.Visibility = Visibility.Collapsed;
            Actions.IsEnabled = List.IsEnabled = true;
            Refresh();
        }
    }

    async void FolderClick(object sender, RoutedEventArgs e)
    {
        if (Place.PickFolder("Which folder do you want to lock?") is { } folder) await LockPaths([folder]);
    }

    async void FileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Which files do you want to lock?", Multiselect = true };
        if (dialog.ShowDialog() == true) await LockPaths(dialog.FileNames);
    }

    async Task LockPaths(string[] paths)
    {
        foreach (var path in paths)
            if (SafePaths.WhyNotLockable(path) is { } reason) { Dialog.Info("This can't be locked", path + "\n\n" + reason); return; }
        var name = paths.Length == 1 ? Path.GetFileName(paths[0]) : $"{paths.Length} items";
        var choice = Dialog.Choose($"Lock {name}", "How should it be locked?", "Lock",
            ("Encrypt (strongest)", "Turns it into one scrambled .splock file that can't be read without your key, even on another PC. Takes time for big folders."),
            ("Quick lock", "Instant, any size. Windows refuses to open it. It keeps people out in everyday use, but someone skilled or an administrator could undo it."));
        if (choice is null) return;
        await Work(async (progress, ct) =>
        {
            var leftovers = new List<string>();
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                if (choice == 1) { await Task.Run(() => Locker.QuickLock(path)); continue; }
                var key = AppState.MasterKey;
                var recovery = AppState.Vault!.State.Recovery!;
                string? leftover = null;
                await Task.Run(() => Locker.Encrypt(path, key, recovery, out leftover, progress, ct));
                if (leftover is not null) leftovers.Add(leftover);
            }
            if (leftovers.Count > 0)
                Dialog.Info("Locked, but some originals remain", "Windows would not delete these unencrypted originals. Delete them yourself:\n\n" + string.Join("\n", leftovers));
        });
    }

    async void DriveClick(object sender, RoutedEventArgs e)
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).ToList();
        var usable = drives.Where(d => SafePaths.WhyNotLockableDrive(d) is null).ToList();
        if (usable.Count == 0)
        {
            Dialog.Info("No drive can be locked", string.Join("\n", drives.Select(d => $"{d.Name[..2]}  {SafePaths.WhyNotLockableDrive(d)}")));
            return;
        }
        var choice = Dialog.Choose("Lock a drive", "Windows will ask for administrator permission. Programs or files you run from this drive may stop working until you unlock it. This is a quick lock, not encryption.", "Lock drive",
            [.. usable.Select(d => ($"Drive {d.Name[..2]}", $"{Sizes.Format(d.TotalSize)}, {Sizes.Format(d.TotalFreeSpace)} free"))]);
        if (choice is { } i) await Work((_, _) => Task.Run(() => Locker.LockDrive(usable[i].Name)));
    }

    async void UnlockClick(object sender, RoutedEventArgs e)
    {
        var item = (LockItem)((Button)sender).DataContext;
        if (item.Kind == LockKind.Encrypted && !File.Exists(item.ContainerPath))
        {
            if (Dialog.Confirm("The locked file is not there", item.ContainerPath + "\n\nIt was moved, renamed or deleted. If you find it, use \"Open a .splock file\". Remove this entry from the list?", "Remove from list"))
            { Locker.Forget(item); Refresh(); }
            return;
        }
        await Work(async (progress, ct) =>
        {
            var key = AppState.MasterKey;
            var path = await Task.Run(() => Locker.Unlock(item, key, progress, ct));
            if (path != item.Path) Dialog.Info("Unlocked with a new name", "Something with the old name already exists, so it was restored as:\n\n" + path);
        });
    }

    async void OpenClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Which locked file do you want to open?", Filter = "SPrimePC locked files|*" + Container.Extension };
        if (dialog.ShowDialog() != true) return;
        var file = dialog.FileName;
        await Work(async (progress, ct) =>
        {
            byte[]? key = AppState.MasterKey;
            if (!Container.BelongsTo(file, key))
            {
                if (Dialog.AskText("Locked with another key", "This file was locked by a different SPrimePC setup. Type the recovery key from that setup.", "Continue") is not { } typed) return;
                key = await Task.Run(() => Container.KeyFromRecovery(file, typed)) ?? throw new UnauthorizedAccessException("That recovery key does not open this file.");
            }
            var target = file[..^Container.Extension.Length];
            var path = await Task.Run(() => Container.Unlock(file, target, key, progress, ct));
            Locker.ForgetContainer(file);
            Ui.ShowInExplorer(path);
        });
    }

    void CancelClick(object sender, RoutedEventArgs e) { _cancel?.Cancel(); Cancel.IsEnabled = false; WorkText.Text = "Stopping"; }
}
