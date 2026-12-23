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

    readonly List<Item> _items;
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
