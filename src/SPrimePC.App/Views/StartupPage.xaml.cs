using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class StartupPage : UserControl
{
    public StartupPage()
    {
        InitializeComponent();
        Loaded += (_, _) => List.ItemsSource = StartupManager.List();
    }

    void Toggle(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        try { StartupManager.SetEnabled((StartupItem)box.DataContext, box.IsChecked == true); }
        catch (Exception x) { Dialog.Error(x); }
        List.ItemsSource = StartupManager.List();
    }
}
