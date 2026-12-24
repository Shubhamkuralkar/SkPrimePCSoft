using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class StartupPage : UserControl
{
    public StartupPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { List.ItemsSource = StartupManager.List(); ShowTime(); };
    }

    void ShowTime()
    {
        var history = StartupTimer.History();
        var on = StartupManager.StartsWithWindows;
        MeasureButton.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (history.Count == 0)
        {
            TimeText.Text = on ? "SPrimePC measures it the next time you sign in to Windows." : "SPrimePC can time how long your PC is busy after you sign in, and show which apps cause it. For that it has to start with Windows.";
            return;
        }
        var last = history[0];
        TimeTitle.Text = $"Ready {StartupTimer.Text(last.Seconds)} after you signed in";
        var change = history.Count > 1 ? last.Seconds - history[1].Seconds : 0;
        TimeText.Text = $"Measured {last.SignIn:d MMM, HH:mm}." + (Math.Abs(change) >= 3 ? $" That is {StartupTimer.Text(Math.Abs(change))} {(change < 0 ? "faster" : "slower")} than the time before." : "") + (last.Apps.Count > 0 ? " These apps did the most work:" : "");
        Heavy.ItemsSource = last.Apps.Take(5).ToList();
    }

    void MeasureClick(object sender, RoutedEventArgs e)
    {
        try { StartupManager.StartsWithWindows = true; }
        catch (Exception x) { Dialog.Error(x); }
        List.ItemsSource = StartupManager.List();
        ShowTime();
    }

    void Toggle(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        try { StartupManager.SetEnabled((StartupItem)box.DataContext, box.IsChecked == true); }
        catch (Exception x) { Dialog.Error(x); }
        List.ItemsSource = StartupManager.List();
    }
}
