using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class HistoryPage : UserControl
{
    public sealed class ItemView(HistoryItem item, bool selected, int? count, Action changed)
    {
        bool _selected = selected;
        public HistoryItem Item { get; } = item;
        public bool Selected { get => _selected; set { _selected = value; changed(); } }
        public string CountText => count is null ? "" : count == 0 ? "Empty" : $"{count:N0}";
    }

    List<ItemView> _items = [];

    public HistoryPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    void Refresh()
    {
        _items = [.. History.Items.Select(i => new ItemView(i, _items.FirstOrDefault(o => o.Item == i)?.Selected ?? i.SelectedByDefault, History.Count(i.Kind), Update))];
        List.ItemsSource = _items;
        KeepSwitch.IsChecked = History.KeepsRecent;
        OnlineSwitch.IsChecked = History.ShowsOnlineFiles;
        Update();
    }

    void Update() => ClearButton.IsEnabled = _items.Any(i => i.Selected);

    async void ClearClick(object sender, RoutedEventArgs e)
    {
        var chosen = _items.Where(i => i.Selected).Select(i => i.Item).ToList();
        if (!Dialog.Confirm("Clear this history?", string.Join(", ", chosen.Select(c => c.Name)) + ".\n\nNo files are deleted, but the lists can't be brought back.", "Clear history")) return;
        await Ui.Busy(this, async () =>
        {
            Status.Text = "Clearing";
            var failed = new List<string>();
            foreach (var item in chosen)
            {
                bool ok;
                // The clipboard only answers the window's own thread.
                try { ok = item.Kind == HistoryKind.Clipboard ? History.Clear(item.Kind) : await Task.Run(() => History.Clear(item.Kind)); }
                catch (Exception x) when (x is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException or System.Runtime.InteropServices.COMException) { ok = false; }
                if (!ok) failed.Add(item.Name);
            }
            Refresh();
            Status.Text = failed.Count == 0 ? "Cleared. If a File Explorer window is open, press F5 in it." : $"Not fully cleared: {string.Join(", ", failed)}. Close other programs and try again.";
        });
    }

    void KeepClick(object sender, RoutedEventArgs e) => Set(() => History.KeepsRecent = KeepSwitch.IsChecked == true);
    void OnlineClick(object sender, RoutedEventArgs e) => Set(() => History.ShowsOnlineFiles = OnlineSwitch.IsChecked == true);

    void Set(Action change)
    {
        try { change(); }
        catch (Exception x) when (x is UnauthorizedAccessException or System.Security.SecurityException) { Dialog.Info("Windows didn't allow this", "Your company may manage this setting."); }
        Refresh();
    }
}
