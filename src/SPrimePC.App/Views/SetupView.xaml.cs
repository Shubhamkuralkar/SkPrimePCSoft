using System.IO;
using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Security;

namespace SPrimePC.App.Views;

public partial class SetupView : UserControl
{
    readonly Action<byte[]> _done;
    byte[]? _key;

    public SetupView(Action<byte[]> done)
    {
        _done = done;
        InitializeComponent();
        Loaded += (_, _) => First.Focus();
    }

    async void CreateClick(object sender, RoutedEventArgs e)
    {
        Problem.Text = Dialog.PinProblem(First.Password, Second.Password) ?? "";
        if (Problem.Text.Length > 0) return;
        await Ui.Busy(Next, async () =>
        {
            var pin = First.Password;
            var made = await Task.Run(() => KeyVault.Create(KeyVault.DefaultPath, pin));
            AppState.Vault = made.Vault;
            _key = made.MasterKey;
            KeyText.Text = made.RecoveryKey;
            PinStep.Visibility = Visibility.Collapsed;
            KeyStep.Visibility = Visibility.Visible;
        });
    }

    void CopyClick(object sender, RoutedEventArgs e) => Clipboard.SetText(KeyText.Text);

    void SaveClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "SPrimePC recovery key.txt", Filter = "Text file|*.txt" };
        if (dialog.ShowDialog() == true) File.WriteAllText(dialog.FileName, "SPrimePC recovery key\r\n\r\n" + KeyText.Text + "\r\n\r\nKeep this private and away from this PC.\r\n");
    }

    void SavedChanged(object sender, RoutedEventArgs e) => Finish.IsEnabled = Saved.IsChecked == true;
    void FinishClick(object sender, RoutedEventArgs e) => _done(_key!);
}
