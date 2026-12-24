using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class ServicesPage : UserControl
{
    public sealed record Row(ServiceItem Item)
    {
        public string Now => Item.Running ? "Running" : "Stopped";
        public string Starts => Item.Mode switch { ServiceMode.Automatic => "With Windows", ServiceMode.Manual => "When needed", ServiceMode.Disabled => "Off", _ => "" };
        public Visibility CanChange => Item.Fixed is null ? Visibility.Visible : Visibility.Collapsed;
    }

    List<ServiceItem> _all = [];

    public ServicesPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await Load();
    }

    public async Task Load()
    {
        if (_all.Count == 0) Status.Text = "Reading services";
        try { _all = await Task.Run(Services.List); Refresh(); }
        catch (Exception e) { Status.Text = "The services could not be read: " + e.Message; }
    }

    void FindChanged(object sender, TextChangedEventArgs e) => Refresh();
    void WhichChanged(object sender, SelectionChangedEventArgs e) => Refresh();

    void Refresh()
    {
        if (Grid is null || _all.Count == 0) return;
        var found = _all.Where(s => s.Matches(Find.Text)).ToList();
        var shown = found.Where(s => Which.SelectedIndex switch { 0 => s.Fixed is null, 1 => s.Running, _ => true }).ToList();
        Grid.ItemsSource = shown.Select(s => new Row(s)).ToList();
        var hidden = found.Count - shown.Count;
        Status.Text = Ui.Count(shown.Count, "service") + (hidden > 0 && Find.Text.Trim().Length > 0 ? $". {hidden} more under \"All services\"." : "");
    }

    async void ChangeClick(object sender, RoutedEventArgs e)
    {
        var item = ((Row)((Button)sender).DataContext).Item;
        var before = AppState.Settings.ServicesBefore.TryGetValue(item.Name, out var first) ? first : item.Mode;
        string Name(string text, ServiceMode mode) => text + (mode == item.Mode ? " (now)" : mode == before ? " (how it was)" : "");
        var choice = Dialog.Choose(item.Title, (item.Description.Length > 0 ? item.Description + "\n\n" : "") + "When should it run? Windows asks for administrator permission.", "Change",
            (Name("With Windows", ServiceMode.Automatic), "Starts now and every time the PC starts."),
            (Name("When needed", ServiceMode.Manual), "Stops now. Windows or an app can start it again."),
            (Name("Off", ServiceMode.Disabled), "Stops now and never starts. Things that need it stop working."));
        if (choice is not { } index || (ServiceMode)index == item.Mode) return;
        await Ui.Busy(this, async () =>
        {
            var mode = (ServiceMode)index;
            var code = await AdminTask.Run("service", item.Name, mode.ToString());
            if (code is 0 or 1001 or 1002)
            {
                if (item.Mode is { } old) AppState.Settings.ServicesBefore.TryAdd(item.Name, old);
                AppState.Settings.Save();
            }
            if (code != 0) Dialog.Info(item.Title, Services.Explain(code));
            await Load();
        });
    }
}
