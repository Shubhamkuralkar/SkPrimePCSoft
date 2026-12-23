using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class BigFilesPage : UserControl
{
    List<Row> _rows = [];
    CancellationTokenSource? _scan;

    public BigFilesPage()
    {
        InitializeComponent();
        Where.ItemsSource = Place.List();
        Where.SelectedIndex = 0;
        TypeFilter.ItemsSource = Enum.GetValues<FileType>().Select(t => t == FileType.All ? "All types" : t.ToString());
        TypeFilter.SelectedIndex = 0;
        Count();
    }

    void WhereChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Where.SelectedItem is not Place { Path: null }) return;
        var places = (List<Place>)Where.ItemsSource;
        if (Place.PickFolder("Where should SPrimePC look?") is { } folder)
        {
            places = [.. places];
            places.Insert(places.Count - 1, new(folder, folder));
            Where.ItemsSource = places;
            Where.SelectedIndex = places.Count - 2;
        }
        else Where.SelectedIndex = 0;
    }

    async void ScanClick(object sender, RoutedEventArgs e)
    {
        if (_scan is not null) { _scan.Cancel(); return; }
        if (Where.SelectedItem is not Place { Path: { } root }) return;
        await Scan(root, long.Parse((string)((ComboBoxItem)Size.SelectedItem).Tag) << 20);
    }

    public async Task Scan(string root, long minimum)
    {
        using var scan = _scan = new CancellationTokenSource();
        ScanButton.Content = "Stop";
        string current = root;
        var show = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(200), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => Status.Text = "Looking in " + current, Dispatcher);
        string result;
        try
        {
            var found = await Task.Run(() => DiskScanner.BigFiles(root, minimum, folder: f => current = f, ct: scan.Token));
            _rows = [.. found.Select(f => new Row(f))];
            foreach (var row in _rows) row.PropertyChanged += (_, _) => Count();
            Refresh();
            result = _rows.Count == 0 ? "No files this big were found here. Try a smaller size."
                : $"{Ui.Count(_rows.Count, "file")}, {Sizes.Format(_rows.Sum(r => r.File.Size))} in total";
        }
        catch (OperationCanceledException) { result = "Stopped."; }
        catch (Exception x) { result = x.Message; }
        show.Stop();
        Status.Text = result;
        ScanButton.Content = "Find files";
        _scan = null;
    }

    void ViewChanged(object sender, SelectionChangedEventArgs e) { if (IsInitialized && Grid is not null) Refresh(); }

    void Refresh()
    {
        var type = (FileType)Math.Max(0, TypeFilter.SelectedIndex);
        var rows = _rows.Where(r => type == FileType.All || r.File.Type == type);
        rows = SortBy.SelectedIndex switch
        {
            1 => rows.OrderBy(r => r.File.Size), 2 => rows.OrderBy(r => r.File.Modified), 3 => rows.OrderByDescending(r => r.File.Modified),
            4 => rows.OrderBy(r => r.File.Name, StringComparer.CurrentCultureIgnoreCase), _ => rows.OrderByDescending(r => r.File.Size)
        };
        var visible = rows.ToList();
        // A hidden row must never stay ticked, or it could be deleted without being seen.
        foreach (var hidden in _rows.Except(visible)) hidden.Selected = false;
        Grid.ItemsSource = visible;
        Count();
    }

    void Count()
    {
        var chosen = _rows.Where(r => r.Selected).ToList();
        Chosen.Text = chosen.Count == 0 ? "Tick the files you want to remove." : $"{chosen.Count} selected, {Sizes.Format(chosen.Sum(r => r.File.Size))}";
        BinButton.IsEnabled = ForeverButton.IsEnabled = chosen.Count > 0;
        ShowButton.IsEnabled = Grid.SelectedItem is not null;
    }

    void GridSelection(object sender, SelectionChangedEventArgs e) => ShowButton.IsEnabled = Grid.SelectedItem is not null;
    void ShowClick(object sender, RoutedEventArgs e) { if (Grid.SelectedItem is Row row) Ui.ShowInExplorer(row.File.Path); }
    async void BinClick(object sender, RoutedEventArgs e) => await Delete(true);
    async void ForeverClick(object sender, RoutedEventArgs e) => await Delete(false);

    async Task Delete(bool bin)
    {
        var chosen = _rows.Where(r => r.Selected).ToList();
        var programs = chosen.Count(r => r.File.UsedByProgram);
        var warning = programs > 0 ? $"\n\n{programs} of these belong to an installed program, which may stop working properly." : "";
        var size = Sizes.Format(chosen.Sum(r => r.File.Size));
        var yes = bin
            ? Dialog.Confirm($"Move {Ui.Count(chosen.Count, "file")} to the Recycle Bin?", $"{size}. You can restore them until you empty the Recycle Bin.{warning}", "Move to Recycle Bin")
            : Dialog.Confirm($"Delete {Ui.Count(chosen.Count, "file")} forever?", $"{size}. This can't be undone.{warning}", "Delete forever", true);
        if (!yes) return;
        await Ui.Busy(this, async () =>
        {
            var owner = Ui.Handle;
            var paths = chosen.Select(r => r.File.Path).ToList();
            var result = await Task.Run(() => Deleter.Delete(paths, bin, owner));
            var gone = result.Deleted.ToHashSet();
            var freed = _rows.Where(r => gone.Contains(r.File.Path)).Sum(r => r.File.Size);
            _rows.RemoveAll(r => gone.Contains(r.File.Path));
            Refresh();
            Status.Text = $"{Ui.Count(gone.Count, "file")} removed, {Sizes.Format(freed)}.{(bin && freed > 0 ? " Empty the Recycle Bin to get the space back." : "")}";
            if (result.Failed.Count > 0) Dialog.Info($"{Ui.Count(result.Failed.Count, "file")} could not be removed", "They may be open in a program or need administrator rights:\n\n" + string.Join("\n", result.Failed.Take(8)));
        });
    }
}
