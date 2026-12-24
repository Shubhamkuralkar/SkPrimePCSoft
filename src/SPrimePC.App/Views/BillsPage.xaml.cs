using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class BillsPage : UserControl
{
    static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    public static string Money(decimal amount) => amount.ToString(amount == Math.Truncate(amount) ? "C0" : "C2");

    public sealed record BillView(Bill Bill)
    {
        public string AmountText => Money(Bill.Amount);
        public string DueText => Bill.Finished ? "Finished, all paid" : BillBook.DueText(Bill.Due, Today) + "  ·  " + Bill.Repeat switch
        {
            Repeat.Once => "one time", Repeat.Weekly => "every week", Repeat.Quarterly => "every 3 months", Repeat.Yearly => "every year", _ => "every month"
        } + (Bill.Left is { } n ? $"  ·  {Ui.Count(n, "payment")} left" : "");
        public Brush DueColor => (Brush)Application.Current.Resources[!Bill.Finished && Bill.Due < Today ? "Danger" : "Muted"];
        public Visibility Open => Bill.Finished ? Visibility.Collapsed : Visibility.Visible;
    }

    public sealed record DebtView(Debt Debt)
    {
        public string AmountText => Money(Debt.Amount);
        public string Title => Debt.TheyOweMe ? $"{Debt.Person} owes you" : $"You owe {Debt.Person}";
        public string Under => $"Since {Debt.Since:dd MMM yyyy}" + (Debt.Note.Length > 0 ? "  ·  " + Debt.Note : "");
    }

    public sealed record MonthView(string Name, string Amount, double Height, string Tip);

    static BillBook Book => AppState.Bills;
    Bill? _lastPaid;

    public BillsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        if (Book.Problem is null) return;
        Problem.Text = Book.Problem;
        Problem.Visibility = Visibility.Visible;
        Body.Visibility = Visibility.Collapsed;
    }

    void Refresh()
    {
        var today = Today;
        var monthEnd = new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
        ToPay.Text = Money(Book.Bills.Sum(b => b.OwedUntil(monthEnd)));
        var late = Book.Bills.Count(b => !b.Finished && b.Due < today);
        Overdue.Text = late > 0 ? $"{Ui.Count(late, "bill")} overdue" : "Nothing overdue";
        var months = Book.PaidByMonth(today, 6);
        Paid.Text = Money(months[^1].Total);
        OwedToMe.Text = Money(Book.Debts.Where(d => d.TheyOweMe).Sum(d => d.Amount));
        IOwe.Text = $"You owe {Money(Book.Debts.Where(d => !d.TheyOweMe).Sum(d => d.Amount))}";
        Bills.ItemsSource = Book.Bills.OrderBy(b => b.Finished).ThenBy(b => b.Due).Select(b => new BillView(b)).ToList();
        Debts.ItemsSource = Book.Debts.OrderByDescending(d => d.Since).Select(d => new DebtView(d)).ToList();
        NoBills.Visibility = Book.Bills.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoDebts.Visibility = Book.Debts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var most = Math.Max(1, months.Max(m => m.Total));
        Months.ItemsSource = months.Select(m => new MonthView(m.Month.ToString("MMM"), m.Total > 0 ? Money(Math.Round(m.Total)) : "", (double)(m.Total / most) * 110, $"{m.Month:MMMM yyyy}: {Money(m.Total)}")).ToList();
    }

    void SaveAndShow()
    {
        try { Book.Save(); } catch (Exception e) { Dialog.Error(e); }
        Refresh();
    }

    static T Of<T>(object sender) => (T)((FrameworkElement)sender).DataContext;

    void AddBillClick(object sender, RoutedEventArgs e) => Edit(new Bill { Due = Today }, true);
    void EditBillClick(object sender, RoutedEventArgs e) => Edit(Of<BillView>(sender).Bill, false);

    void Edit(Bill bill, bool isNew)
    {
        if (new BillWindow(bill, isNew) { Owner = Window.GetWindow(this) }.ShowDialog() != true) return;
        if (isNew) Book.Bills.Add(bill);
        SaveAndShow();
    }

    void PayClick(object sender, RoutedEventArgs e)
    {
        _lastPaid = Of<BillView>(sender).Bill;
        _lastPaid.Pay(Today);
        UndoText.Text = $"{_lastPaid.Name}: {Money(_lastPaid.Amount)} marked as paid.";
        UndoBar.Visibility = Visibility.Visible;
        SaveAndShow();
    }

    void UndoClick(object sender, RoutedEventArgs e)
    {
        _lastPaid?.UndoPay();
        UndoBar.Visibility = Visibility.Collapsed;
        SaveAndShow();
    }

    void DeleteBillClick(object sender, RoutedEventArgs e)
    {
        var bill = Of<BillView>(sender).Bill;
        if (!Dialog.Confirm($"Delete {bill.Name}?", $"Its {Ui.Count(bill.Payments.Count, "recorded payment")} will also disappear from the monthly totals. This can't be undone.", "Delete", true)) return;
        Book.Bills.Remove(bill);
        if (_lastPaid == bill) UndoBar.Visibility = Visibility.Collapsed;
        SaveAndShow();
    }

    void AddDebtClick(object sender, RoutedEventArgs e) => Edit(new Debt { Since = Today }, true);
    void EditDebtClick(object sender, RoutedEventArgs e) => Edit(Of<DebtView>(sender).Debt, false);

    void Edit(Debt debt, bool isNew)
    {
        if (new DebtWindow(debt, isNew) { Owner = Window.GetWindow(this) }.ShowDialog() != true) return;
        if (isNew) Book.Debts.Add(debt);
        SaveAndShow();
    }

    void SettleClick(object sender, RoutedEventArgs e)
    {
        var view = Of<DebtView>(sender);
        if (!Dialog.Confirm("Settled?", $"{view.Title} {view.AmountText}. This removes it from the list.", "Yes, settled")) return;
        Book.Debts.Remove(view.Debt);
        SaveAndShow();
    }
}
