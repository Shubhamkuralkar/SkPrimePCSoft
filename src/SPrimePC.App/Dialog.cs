using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace SPrimePC.App;

/// <summary>Themed message boxes and small prompts.</summary>
public sealed class Dialog : Window
{
    readonly StackPanel _body = new() { Margin = new Thickness(24) };

    Dialog(string title, string text)
    {
        Title = "SPrimePC";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontSize = 14;
        FontFamily = new("Segoe UI Variable Text, Segoe UI");
        SetResourceReference(BackgroundProperty, "Back");
        SetResourceReference(ForegroundProperty, "Text");
        Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w is not Dialog)
                ?? (Application.Current.MainWindow is { IsVisible: true } main ? main : null);
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => ThemeManager.StyleTitleBar(this);
        _body.Children.Add(Text(title, "H2"));
        _body.Children.Add(Text(text, "Note", 8));
        Content = _body;
    }

    static TextBlock Text(string text, string style, double top = 0)
    {
        var block = new TextBlock { Text = text, Margin = new Thickness(0, top, 0, 0) };
        block.SetResourceReference(StyleProperty, style);
        return block;
    }

    bool Finish(string ok, string? cancel, string style = "Primary", Func<string?>? check = null)
    {
        var error = Text("", "Note", 10);
        error.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        error.Visibility = Visibility.Collapsed;
        _body.Children.Add(error);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        if (cancel is not null) row.Children.Add(new Button { Content = cancel, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var yes = new Button { Content = ok, IsDefault = style != "DangerButton", IsCancel = cancel is null };
        yes.SetResourceReference(StyleProperty, style);
        yes.Click += (_, _) =>
        {
            if (check?.Invoke() is { } problem) { error.Text = problem; error.Visibility = Visibility.Visible; return; }
            DialogResult = true;
        };
        row.Children.Add(yes);
        _body.Children.Add(row);
        return ShowDialog() == true;
    }

    public static void Info(string title, string text) => new Dialog(title, text).Finish("OK", null);

    public static void Error(Exception e)
    {
        if (e is OperationCanceledException && e.InnerException is null) return;
        new Dialog("That didn't work", e.Message).Finish("OK", null);
    }

    public static bool Confirm(string title, string text, string ok, bool danger = false) =>
        new Dialog(title, text).Finish(ok, "Cancel", danger ? "DangerButton" : "Primary");

    public static string? AskText(string title, string text, string ok)
    {
        var dialog = new Dialog(title, text);
        var box = new TextBox { Margin = new Thickness(0, 14, 0, 0) };
        dialog._body.Children.Add(box);
        dialog.Loaded += (_, _) => box.Focus();
        return dialog.Finish(ok, "Cancel", check: () => box.Text.Trim().Length == 0 ? "Type something first." : null) ? box.Text.Trim() : null;
    }

    /// <summary>Asks for a new PIN twice.</summary>
    public static string? AskNewPin(string title)
    {
        var dialog = new Dialog(title, "At least 4 characters. Longer is safer, and letters are allowed.");
        var first = new PasswordBox();
        var second = new PasswordBox();
        dialog._body.Children.Add(Text("New PIN or password", "Note", 14));
        dialog._body.Children.Add(first);
        dialog._body.Children.Add(Text("Type it again", "Note", 10));
        dialog._body.Children.Add(second);
        dialog.Loaded += (_, _) => first.Focus();
        return dialog.Finish("Save", "Cancel", check: () => PinProblem(first.Password, second.Password)) ? first.Password : null;
    }

    public static string? PinProblem(string first, string second) =>
        first.Length < Core.Security.KeyVault.MinPinLength ? "Use at least 4 characters."
        : first != second ? "The two entries don't match." : null;

    /// <summary>Lets the user pick one of several described options. Returns its index.</summary>
    public static int? Choose(string title, string text, string ok, params (string Name, string Details)[] options)
    {
        var dialog = new Dialog(title, text);
        var buttons = new List<RadioButton>();
        foreach (var (name, details) in options)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold });
            content.Children.Add(Text(details, "Note", 2));
            var radio = new RadioButton { Content = content, IsChecked = buttons.Count == 0, Margin = new Thickness(0, 14, 0, 0) };
            buttons.Add(radio);
            dialog._body.Children.Add(radio);
        }
        return dialog.Finish(ok, "Cancel") ? buttons.FindIndex(b => b.IsChecked == true) : null;
    }
}

public static class Ui
{
    public static string Count(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";

    /// <summary>Runs a button's work with the button disabled, showing any error in plain words.</summary>
    public static async Task Busy(UIElement element, Func<Task> work)
    {
        element.IsEnabled = false;
        try { await work(); }
        catch (Exception e) { Dialog.Error(e); }
        finally { element.IsEnabled = true; }
    }

    public static IntPtr Handle => Application.Current.MainWindow is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;

    public static void ShowInExplorer(string path) =>
        System.Diagnostics.Process.Start("explorer.exe", System.IO.File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"");
}
