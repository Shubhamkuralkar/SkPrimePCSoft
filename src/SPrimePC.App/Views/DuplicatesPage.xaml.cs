using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class DuplicatesPage : UserControl
{
    public sealed record GroupView(DuplicateGroup Group, List<Row> Rows)
    {
        public string Title => $"{Rows.Count} copies of {Rows[0].File.Name}, {Rows[0].File.SizeText} each";
    }

    List<GroupView> _groups = [];
    CancellationTokenSource? _scan;

    public DuplicatesPage()
    {
        InitializeComponent();
        Where.ItemsSource = Place.List();
        Where.SelectedIndex = 0;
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
        await Scan(root, long.Parse((string)((ComboBoxItem)Size.SelectedItem).Tag) << 10);
    }

    public async Task Scan(string root, long minimum)
    {
        using var scan = _scan = new CancellationTokenSource();
        ScanButton.Content = "Stop";
        var current = root;
        var show = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(200), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => Status.Text = "Checking " + current, Dispatcher);
        string result;
        try
        {
            var found = await Task.Run(() => DuplicateFinder.Find(root, minimum, s => current = s, scan.Token));
            Fill(found);
            result = found.Count == 0 ? "No duplicates were found here." : $"{Ui.Count(found.Count, "group")} found. Removing the extra copies would free {Sizes.Format(found.Sum(g => g.Wasted))}.";
        }
        catch (OperationCanceledException) { result = "Stopped."; }
        catch (Exception x) { result = x.Message; }
        show.Stop();
        Status.Text = result;
        ScanButton.Content = "Find duplicates";
        _scan = null;
    }

    void Fill(IEnumerable<DuplicateGroup> groups)
    {
        _groups = [.. groups.Select(g => new GroupView(g, [.. g.Files.Select(f => new Row(f))]))];
        foreach (var row in _groups.SelectMany(g => g.Rows)) row.PropertyChanged += (_, _) => Count();
        Groups.ItemsSource = _groups;
        PickButton.IsEnabled = _groups.Count > 0;
        Count();
    }

    void Count()
    {
        var chosen = _groups.SelectMany(g => g.Rows).Where(r => r.Selected).ToList();
        Chosen.Text = chosen.Count == 0 ? "" : $"{chosen.Count} selected, {Sizes.Format(chosen.Sum(r => r.File.Size))}";
        BinButton.IsEnabled = chosen.Count > 0;
    }

    void PickClick(object sender, RoutedEventArgs e)
    {
        // Files are sorted oldest first. Files that programs use are left for the user to decide.
        foreach (var group in _groups)
            for (var i = 0; i < group.Rows.Count; i++) group.Rows[i].Selected = i > 0 && !group.Rows[i].File.UsedByProgram;
    }

    async void BinClick(object sender, RoutedEventArgs e) => await Ui.Busy(this, async () =>
    {
        var chosen = _groups.SelectMany(g => g.Rows).Where(r => r.Selected).Select(r => r.File.Path).ToHashSet();
        var groups = _groups.Select(g => g.Group).ToList();
        var safe = await Task.Run(() => DuplicateFinder.SafeToDelete(groups, chosen));
        var skipped = chosen.Count - safe.Count;
        if (safe.Count == 0) { Dialog.Info("Nothing to remove", "At least one copy in each group has to stay. Untick one of them."); return; }
        if (!Dialog.Confirm($"Move {Ui.Count(safe.Count, "file")} to the Recycle Bin?", "One copy of each stays where it is." +
                (skipped > 0 ? $"\n\n{Ui.Count(skipped, "ticked file")} will be skipped, because no unticked copy would be left or the file has changed." : ""), "Move to Recycle Bin")) return;
        var owner = Ui.Handle;
        var result = await Task.Run(() => Deleter.Delete(safe, true, owner));
        var gone = result.Deleted.ToHashSet();
        Fill(groups.Select(g => new DuplicateGroup([.. g.Files.Where(f => !gone.Contains(f.Path))])).Where(g => g.Files.Count > 1));
        Status.Text = $"{Ui.Count(gone.Count, "file")} moved to the Recycle Bin.{(result.Failed.Count > 0 ? $" {result.Failed.Count} could not be removed." : "")}";
    });
}
