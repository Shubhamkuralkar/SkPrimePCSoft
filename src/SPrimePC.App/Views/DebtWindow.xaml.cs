using System.Windows;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class DebtWindow : Window
{
    readonly Debt _debt;

    public DebtWindow(Debt debt, bool isNew)
    {
        _debt = debt;
        InitializeComponent();
        Title = isNew ? "Add money owed" : "Edit money owed";
        SourceInitialized += (_, _) => ThemeManager.StyleTitleBar(this);
        Loaded += (_, _) => PersonBox.Focus();
        PersonBox.Text = debt.Person;
        AmountBox.Text = debt.Amount > 0 ? debt.Amount.ToString("0.##") : "";
        NoteBox.Text = debt.Note;
        (debt.TheyOweMe ? TheyOwe : YouOwe).IsChecked = true;
    }

    void SaveClick(object sender, RoutedEventArgs e)
    {
        if (PersonBox.Text.Trim().Length == 0) { Problem.Text = "Type the person's name."; return; }
        if (BillWindow.ReadAmount(AmountBox.Text) is not { } amount) { Problem.Text = "Type an amount above zero, using numbers only."; return; }
        _debt.Person = PersonBox.Text.Trim();
        _debt.Amount = amount;
        _debt.Note = NoteBox.Text.Trim();
        _debt.TheyOweMe = TheyOwe.IsChecked == true;
        DialogResult = true;
    }
}
