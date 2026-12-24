using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class BillWindow : Window
{
    static readonly (int Days, string Text)[] Reminders = [(0, "On the day"), (1, "1 day before"), (3, "3 days before"), (7, "1 week before"), (14, "2 weeks before")];
    readonly Bill _bill;

    public BillWindow(Bill bill, bool isNew)
    {
        _bill = bill;
        InitializeComponent();
        Title = isNew ? "Add a bill" : "Edit bill";
        SourceInitialized += (_, _) => ThemeManager.StyleTitleBar(this);
        Loaded += (_, _) => NameBox.Focus();
        DayBox.ItemsSource = Enumerable.Range(1, 31);
        MonthBox.ItemsSource = CultureInfo.CurrentCulture.DateTimeFormat.MonthNames.Take(12);
        var first = Math.Min(DateTime.Now.Year, bill.Due.Year) - 1;
        YearBox.ItemsSource = Enumerable.Range(first, 12);
        RemindBox.ItemsSource = Reminders.Select(r => r.Text);
        NameBox.Text = bill.Name;
        AmountBox.Text = bill.Amount > 0 ? bill.Amount.ToString("0.##") : "";
        DayBox.SelectedItem = bill.Day > 0 && !isNew ? bill.Day : bill.Due.Day;
        MonthBox.SelectedIndex = bill.Due.Month - 1;
        YearBox.SelectedItem = bill.Due.Year;
        RepeatBox.SelectedIndex = (int)bill.Repeat;
        LeftBox.Text = bill.Left?.ToString() ?? "";
        RemindBox.SelectedIndex = Math.Max(0, Array.FindIndex(Reminders, r => r.Days == bill.RemindDays));
    }

    void RepeatChanged(object sender, SelectionChangedEventArgs e) => LeftPanel.Visibility = RepeatBox.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;

    public static decimal? ReadAmount(string text) =>
        decimal.TryParse(text, NumberStyles.Currency, CultureInfo.CurrentCulture, out var v) && v is > 0 and < 1_000_000_000_000 ? decimal.Round(v, 2) : null;

    void SaveClick(object sender, RoutedEventArgs e)
    {
        int? left = null;
        if (NameBox.Text.Trim().Length == 0) { Problem.Text = "Give the bill a name."; return; }
        if (ReadAmount(AmountBox.Text) is not { } amount) { Problem.Text = "Type an amount above zero, using numbers only."; return; }
        if (RepeatBox.SelectedIndex != 0 && LeftBox.Text.Trim().Length > 0)
        {
            if (!int.TryParse(LeftBox.Text, out var n) || n is < 1 or > 1000) { Problem.Text = "Payments left must be a whole number, or empty."; return; }
            left = n;
        }
        var (year, month, day) = ((int)YearBox.SelectedItem, MonthBox.SelectedIndex + 1, (int)DayBox.SelectedItem);
        _bill.Name = NameBox.Text.Trim();
        _bill.Amount = amount;
        // Day 31 in a shorter month means its last day, and goes back to 31 when it can.
        _bill.Day = day;
        var due = new DateOnly(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));
        // Fixing a typo in a finished bill keeps it finished; a new date or schedule opens it again.
        if (due != _bill.Due || (Repeat)RepeatBox.SelectedIndex != _bill.Repeat || left != _bill.Left) _bill.Finished = false;
        _bill.Due = due;
        _bill.Repeat = (Repeat)RepeatBox.SelectedIndex;
        _bill.Left = left;
        _bill.RemindDays = Reminders[RemindBox.SelectedIndex].Days;
        _bill.Reminded = null;
        DialogResult = true;
    }
}
