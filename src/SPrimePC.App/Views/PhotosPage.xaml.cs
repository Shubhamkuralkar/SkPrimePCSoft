using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class PhotosPage : UserControl
{
    public sealed class PhotoView(Photo photo) : INotifyPropertyChanged
    {
        bool _selected;
        public Photo Photo { get; } = photo;
        public bool Selected { get => _selected; set { if (_selected == value) return; _selected = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); } }
        public string Details => $"{Photo.Width} × {Photo.Height}\n{Sizes.Format(Photo.Size)}";
        /// <summary>Read in the background and at a small size, so long lists stay quick.</summary>
        public ImageSource? Thumb => Thumbs.Load(Photo.Path, 220, Photo.Turn);
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed record GroupView(string Title, bool Similar, List<PhotoView> Photos);

    CancellationTokenSource? _scan;
    List<Photo> _photos = [];
    List<GroupView> _groups = [];
    string _root = "";

    public PhotosPage()
    {
        InitializeComponent();
        Where.ItemsSource = new List<Place>
        {
            new("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            new("Downloads", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")),
            new("Choose a folder...", null)
        };
        Where.SelectedIndex = 0;
        ShowUndo();
    }

    void ShowUndo() => UndoButton.Visibility = System.IO.File.Exists(Photos.UndoPath) ? Visibility.Visible : Visibility.Collapsed;

    void WhereChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Where.SelectedItem is not Place { Path: null }) return;
        var places = (List<Place>)Where.ItemsSource;
        if (Place.PickFolder("Which folder has your photos?") is { } folder)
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
        if (Where.SelectedItem is Place { Path: { } root }) await Scan(root, Subfolders.IsChecked == true);
    }

    public async Task Scan(string root, bool subfolders)
    {
        using var scan = _scan = new CancellationTokenSource();
        ScanButton.Content = "Stop";
        SortButton.IsEnabled = UndoButton.IsEnabled = false;
        var current = "Looking for photos";
        var show = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(200), System.Windows.Threading.DispatcherPriority.Background, (_, _) => Status.Text = current, Dispatcher);
        string result;
        try
        {
            var found = await Task.Run(() => Photos.Scan(root, subfolders, s => current = s, scan.Token));
            _root = root;
            _photos = found.Photos;
            await Fill();
            result = (_photos.Count == 0 ? "No photos or videos were found here." : $"{Ui.Count(_photos.Count, "photo or video", "photos and videos")}, {Sizes.Format(_photos.Sum(p => p.Size))}. {Ui.Count(_groups.Count(g => g.Similar), "similar group")} and {Ui.Count(_groups.Where(g => !g.Similar).Sum(g => g.Photos.Count), "photo")} that may be blurry.") +
                (found.OnlineOnly > 0 ? $" {Ui.Count(found.OnlineOnly, "online-only file")} left out, because checking would download them." : "");
        }
        catch (OperationCanceledException) { result = "Stopped."; }
        catch (Exception x) { result = x.Message; }
        show.Stop();
        Status.Text = result;
        ScanButton.Content = "Check photos";
        SortButton.IsEnabled = UndoButton.IsEnabled = true;
        _scan = null;
    }

    async Task Fill()
    {
        var photos = _photos;
        var root = _root;
        var (similar, blurry, moves) = await Task.Run(() => (Photos.Similar(photos), Photos.Blurry(photos), Photos.Plan(photos, root)));
        _groups = [.. similar.Select(g => new GroupView($"{g.Count} similar photos, best first", true, [.. g.Select(p => new PhotoView(p))])),
            // In small groups, so only the pictures on screen are loaded.
            .. blurry.Chunk(12).Select((g, i) => new GroupView(i == 0 ? "These may be blurry. Look before you delete." : "More that may be blurry", false, [.. g.Select(p => new PhotoView(p))]))];
        foreach (var view in _groups.SelectMany(g => g.Photos)) view.PropertyChanged += (_, _) => Count();
        Groups.ItemsSource = _groups;
        PickButton.IsEnabled = similar.Count > 0;
        SortCard.Visibility = photos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SortButton.Visibility = moves.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SortText.Text = moves.Count == 0 ? "All of these are already sorted by year and month." : $"{Ui.Count(moves.Count, "file")} can be sorted into folders such as {System.IO.Path.GetRelativePath(root, System.IO.Path.GetDirectoryName(moves[^1].To)!)}.";
        Count();
    }

    // A photo can be both similar and blurry, so it is counted by its path.
    List<Photo> Ticked() => [.. _groups.SelectMany(g => g.Photos).Where(p => p.Selected).Select(p => p.Photo).DistinctBy(p => p.Path)];

    void Count()
    {
        var chosen = Ticked();
        Chosen.Text = chosen.Count == 0 ? "" : $"{chosen.Count} selected, {Sizes.Format(chosen.Sum(p => p.Size))}";
        BinButton.IsEnabled = chosen.Count > 0;
    }

    void PickClick(object sender, RoutedEventArgs e)
    {
        foreach (var group in _groups.Where(g => g.Similar))
            for (var i = 0; i < group.Photos.Count; i++) group.Photos[i].Selected = i > 0;
    }

    void OpenClick(object sender, RoutedEventArgs e) => Ui.ShowInExplorer(((PhotoView)((Button)sender).DataContext).Photo.Path);

    async void BinClick(object sender, RoutedEventArgs e) => await Ui.Busy(this, async () =>
    {
        var chosen = Ticked().Select(p => p.Path).ToHashSet();
        var whole = _groups.Count(g => g.Similar && g.Photos.All(p => chosen.Contains(p.Photo.Path)));
        if (!Dialog.Confirm($"Move {Ui.Count(chosen.Count, "photo")} to the Recycle Bin?", "You can bring them back from the Recycle Bin." +
                (whole > 0 ? $"\n\nIn {Ui.Count(whole, "similar group")} every photo is ticked, so none of them would be left." : ""), "Move to Recycle Bin", whole > 0)) return;
        var owner = Ui.Handle;
        var result = await Task.Run(() => Deleter.Delete(chosen, true, owner));
        var gone = result.Deleted.ToHashSet();
        _photos = [.. _photos.Where(p => !gone.Contains(p.Path))];
        await Fill();
        Status.Text = $"{Ui.Count(gone.Count, "photo")} moved to the Recycle Bin.{(result.Failed.Count > 0 ? $" {result.Failed.Count} could not be removed." : "")}";
    });

    async void SortClick(object sender, RoutedEventArgs e)
    {
        var moves = Photos.Plan(_photos, _root);
        var unsure = _photos.Count(p => p.DateFrom == DateSource.File);
        if (!Dialog.Confirm($"Sort {Ui.Count(moves.Count, "file")} into folders?", $"They move into year and month folders inside {_root}. Nothing is replaced, and you can undo it." +
                (unsure > 0 ? $"\n\n{Ui.Count(unsure, "file has", "files have")} no date inside or in the name. The file's own date is used, which may be the day it was copied." : ""), "Sort into folders")) return;
        var (root, subfolders) = (_root, Subfolders.IsChecked == true);
        await Ui.Busy(this, async () =>
        {
            Status.Text = "Moving photos";
            var moved = await Task.Run(() => Photos.Sort(moves, Photos.UndoPath));
            // The photos are in subfolders now, so the old results no longer fit.
            Clear();
            Status.Text = $"{Ui.Count(moved, "file")} sorted into folders." + (moved < moves.Count ? $" {moves.Count - moved} could not be moved, perhaps because they are open." : "");
        });
    }

    async void UndoClick(object sender, RoutedEventArgs e) => await Ui.Busy(this, async () =>
    {
        var left = await Task.Run(() => Photos.Undo(Photos.UndoPath));
        Clear();
        Status.Text = left == 0 ? "The photos are back where they were." : $"{Ui.Count(left, "file")} could not go back, because another file has that name or it is open.";
    });

    void Clear()
    {
        _photos = [];
        _groups = [];
        Groups.ItemsSource = _groups;
        SortCard.Visibility = Visibility.Collapsed;
        PickButton.IsEnabled = false;
        Count();
        ShowUndo();
    }
}
