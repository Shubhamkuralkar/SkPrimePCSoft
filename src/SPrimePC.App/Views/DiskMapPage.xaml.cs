using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class DiskMapPage : UserControl
{
    public sealed record Row(DiskNode Node)
    {
        public string SizeText => Sizes.Format(Node.Size);
        public string Path => Node.Kind == NodeKind.Rest ? $"{Node.Files:N0} items too small to show" : Node.Path;
    }

    CancellationTokenSource? _scan;
    DiskNode? _current;

    public DiskMapPage()
    {
        InitializeComponent();
        // Whole drives first here, because that is what a map is for.
        Where.ItemsSource = Place.List().OrderBy(p => p.Path is null ? 2 : p.Path.Length == 3 ? 0 : 1).ToList();
        Where.SelectedIndex = 0;
    }

    void WhereChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Where.SelectedItem is not Place { Path: null }) return;
        var places = (List<Place>)Where.ItemsSource;
        if (Place.PickFolder("Which folder do you want to map?") is { } folder)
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
        if (Where.SelectedItem is Place { Path: { } root }) await Scan(root);
    }

    public async Task Scan(string root)
    {
        using var scan = _scan = new CancellationTokenSource();
        ScanButton.Content = "Stop";
        var current = root;
        var show = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(200), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => Status.Text = "Adding up " + current, Dispatcher);
        string result;
        try
        {
            var (node, unreadable) = await Task.Run(() => FolderSizes.Scan(root, s => current = s, scan.Token));
            Open(node);
            result = $"{Sizes.Format(node.Size)} in {node.Files:N0} files" + (unreadable > 0 ? $". Windows kept {Ui.Count((int)unreadable, "folder")} private, so the real total is higher." : "");
        }
        catch (OperationCanceledException) { result = "Stopped."; }
        catch (Exception x) { result = (x as AggregateException)?.InnerException?.Message ?? x.Message; }
        show.Stop();
        Status.Text = result;
        ScanButton.Content = "Draw map";
        _scan = null;
    }

    void Open(DiskNode node)
    {
        _current = node;
        PathBar.Visibility = ListCard.Visibility = Visibility.Visible;
        UpButton.IsEnabled = node.Parent is not null;
        List.ItemsSource = node.Children.Select(c => new Row(c)).ToList();
        Crumbs.Children.Clear();
        var trail = new List<DiskNode>();
        for (var n = node; n is not null; n = n.Parent) trail.Insert(0, n);
        foreach (var step in trail)
        {
            if (step != trail[0]) Crumbs.Children.Add(new TextBlock { Text = "›", VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = step.Name, IsEnabled = step != node };
            button.SetResourceReference(StyleProperty, "Link");
            button.Click += (_, _) => Open(step);
            Crumbs.Children.Add(button);
        }
        Draw();
    }

    void MapSizeChanged(object sender, SizeChangedEventArgs e) => Draw();

    void Draw()
    {
        Map.Children.Clear();
        if (_current is null) return;
        var items = _current.Children;
        var tiles = Treemap.Layout([.. items.Select(i => (double)i.Size)], Map.ActualWidth, Map.ActualHeight);
        for (var i = 0; i < items.Count; i++)
        {
            var (node, tile) = (items[i], tiles[i]);
            if (tile.Width < 3 || tile.Height < 3) continue; // still in the list beside the map
            var box = new Border
            {
                Width = tile.Width - 2, Height = tile.Height - 2, CornerRadius = new(4), BorderThickness = new(1), Padding = new(8, 6, 8, 6),
                Cursor = node.Kind == NodeKind.Rest ? null : System.Windows.Input.Cursors.Hand,
                ToolTip = $"{node.Name}\n{Sizes.Format(node.Size)}, {node.ShareOfParent:P0} of this folder" + (node.Kind == NodeKind.File ? "\nSelect to show it in its folder" : $"\n{node.Files:N0} files")
            };
            // Size already shows the amount, so colour only separates folders from single files.
            box.SetResourceReference(Border.BackgroundProperty, node.Kind == NodeKind.Folder ? "AccentSoft" : "Raised");
            box.SetResourceReference(Border.BorderBrushProperty, "Line");
            if (tile.Width > 70 && tile.Height > 32)
            {
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = node.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                if (tile.Height > 54)
                {
                    var size = new TextBlock { Text = Sizes.Format(node.Size), TextTrimming = TextTrimming.CharacterEllipsis };
                    size.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                    text.Children.Add(size);
                }
                box.Child = text;
            }
            box.MouseEnter += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "Accent");
            box.MouseLeave += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "Line");
            box.MouseLeftButtonUp += (_, _) => Choose(node);
            Canvas.SetLeft(box, tile.X + 1);
            Canvas.SetTop(box, tile.Y + 1);
            Map.Children.Add(box);
        }
    }

    void Choose(DiskNode node)
    {
        if (node.CanOpen) Open(node);
        else if (node.Kind != NodeKind.Rest) Ui.ShowInExplorer(node.Path);
    }

    void RowClick(object sender, RoutedEventArgs e) => Choose(((Row)((Button)sender).DataContext).Node);
    void UpClick(object sender, RoutedEventArgs e) { if (_current?.Parent is { } parent) Open(parent); }
    void ShowClick(object sender, RoutedEventArgs e) { if (_current is not null) Ui.ShowInExplorer(_current.Path); }
}
