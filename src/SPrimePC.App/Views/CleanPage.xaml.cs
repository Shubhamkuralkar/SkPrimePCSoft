using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class CleanPage : UserControl
{
    public sealed class Item(CleanCategory category, Action changed) : INotifyPropertyChanged
    {
        bool _selected = category.SelectedByDefault;
        CleanScan? _scan;
        public CleanCategory Category { get; } = category;
        public bool Selected { get => _selected; set { _selected = value; changed(); } }
        public CleanScan? Scan { get => _scan; set { _scan = value; PropertyChanged?.Invoke(this, new(nameof(SizeText))); changed(); } }
        public string SizeText => _scan is null ? "Checking" : _scan.Count == 0 ? "Empty" : Sizes.Format(_scan.Size);
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    List<Item> _items;
    bool _busy;

    public CleanPage()
    {
        InitializeComponent();
        _items = [.. Cleaner.Categories().Select(c => new Item(c, Total))];
        List.ItemsSource = _items;
        Loaded += async (_, _) => { if (_items[0].Scan is null) await Check(); };
    }

    void Total()
    {
        var size = _items.Where(i => i.Selected).Sum(i => i.Scan?.Size ?? 0);
        CleanButton.Content = size > 0 ? $"Clean {Sizes.Format(size)}" : "Clean";
        CleanButton.IsEnabled = size > 0 && !_busy;
    }

    public async Task Check()
    {
        if (_busy) return;
        _busy = true;
        CheckButton.IsEnabled = false;
        foreach (var item in _items) item.Scan = null;
        await Task.WhenAll(_items.Select(async item =>
        {
            try { item.Scan = await Task.Run(() => Cleaner.Scan(item.Category)); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { item.Scan = new(item.Category, 0, 0); }
        }));
        _busy = false;
        CheckButton.IsEnabled = true;
        Total();
    }

    async void DeepClick(object sender, RoutedEventArgs e)
    {
        var deep = Deep.IsChecked == true;
        WindowsButton.Visibility = deep ? Visibility.Visible : Visibility.Collapsed;
        List<CleanCategory> wanted = deep ? [.. Cleaner.Categories(), .. Cleaner.DeepCategories()] : Cleaner.Categories();
        // What is already counted or unticked stays as it is.
        _items = [.. wanted.Select(c => _items.Find(i => i.Category.Name == c.Name) ?? new Item(c, Total))];
        List.ItemsSource = _items;
        Status.Text = "";
        await Check();
    }

    async void WindowsClick(object sender, RoutedEventArgs e)
    {
        if (!Dialog.Confirm("Clean Windows files?", "Removes old update files, logs and crash files. Windows asks for administrator permission and it can take 10 minutes or more. Afterwards, updates that are already installed can't be uninstalled.", "Clean", true)) return;
        await Ui.Busy(this, async () =>
        {
            Status.Text = "Cleaning Windows files. This can take a while.";
            var drive = new System.IO.DriveInfo(Environment.SystemDirectory[..1]);
            var before = drive.AvailableFreeSpace;
            try
            {
                var code = await AdminTask.Run("clean");
                var freed = Math.Max(0, drive.AvailableFreeSpace - before);
                Status.Text = $"About {Sizes.Format(freed)} freed." + (code is 0 or 3010 ? "" : " Windows could not remove its old updates now. Restart the PC and try again.");
            }
            catch (OperationCanceledException x) { Status.Text = x.Message; }
        });
    }

    async void CheckClick(object sender, RoutedEventArgs e) { Status.Text = ""; await Check(); }

    async void CleanClick(object sender, RoutedEventArgs e)
    {
        var chosen = _items.Where(i => i.Selected && i.Scan?.Count > 0).Select(i => i.Category).ToList();
        if (!Dialog.Confirm("Clean these files?", string.Join(", ", chosen.Select(c => c.Name)) + ".\n\nThey are deleted permanently. Files in use are skipped.", "Clean", chosen.Any(c => c.IsRecycleBin))) return;
        await Ui.Busy(this, async () =>
        {
            Status.Text = "Cleaning";
            var freed = await Task.Run(() => chosen.Sum(c => Cleaner.Clean(c)));
            Status.Text = $"{Sizes.Format(freed)} freed. Anything still listed is in use right now.";
            await Check();
        });
    }
}
