using System.Security.Cryptography;
using System.Text.Json;

namespace SPrimePC.Core.Tools;

public enum Repeat { Once, Weekly, Monthly, Quarterly, Yearly }

public sealed record Payment(DateOnly Paid, decimal Amount, DateOnly ForDue);

public sealed class Bill
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public decimal Amount { get; set; }
    public DateOnly Due { get; set; }
    /// <summary>The wanted day of the month, so a bill on the 31st returns to the 31st after February.</summary>
    public int Day { get; set; }
    public Repeat Repeat { get; set; } = Repeat.Monthly;
    /// <summary>Payments left for an EMI or loan. Null means it goes on.</summary>
    public int? Left { get; set; }
    public int RemindDays { get; set; } = 3;
    public bool Finished { get; set; }
    public DateOnly? Reminded { get; set; }
    public List<Payment> Payments { get; set; } = [];

    public DateOnly After(DateOnly due)
    {
        if (Repeat == Repeat.Weekly) return due.AddDays(7);
        var month = new DateOnly(due.Year, due.Month, 1).AddMonths(Repeat switch { Repeat.Quarterly => 3, Repeat.Yearly => 12, _ => 1 });
        return month.AddDays(Math.Min(Math.Max(1, Day), DateTime.DaysInMonth(month.Year, month.Month)) - 1);
    }

    public void Pay(DateOnly today)
    {
        if (Finished) throw new InvalidOperationException("This bill is already finished.");
        Payments.Add(new(today, Amount, Due));
        Reminded = null;
        if (Left is not null) Left--;
        if (Repeat == Repeat.Once || Left == 0) Finished = true; else Due = After(Due);
    }

    public void UndoPay()
    {
        if (Payments.Count == 0) return;
        Due = Payments[^1].ForDue;
        Payments.RemoveAt(Payments.Count - 1);
        if (Left is not null) Left++;
        Finished = false;
    }

    /// <summary>What still has to be paid up to a date, counting every repeat.</summary>
    public decimal OwedUntil(DateOnly end)
    {
        if (Finished) return 0;
        decimal sum = 0;
        var left = Repeat == Repeat.Once ? 1 : Left ?? int.MaxValue;
        for (var due = Due; due <= end && left-- > 0; due = After(due)) sum += Amount;
        return sum;
    }
}

public sealed class Debt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Person { get; set; } = "";
    public decimal Amount { get; set; }
    public bool TheyOweMe { get; set; } = true;
    public string Note { get; set; } = "";
    public DateOnly Since { get; set; }
}

/// <summary>
/// Bills and money owed. Stored encrypted for this Windows user, not with the app's PIN,
/// because reminders must also work while SPrimePC is locked.
/// </summary>
public sealed class BillBook
{
    sealed class Data { public List<Bill> Bills { get; set; } = []; public List<Debt> Debts { get; set; } = []; }

    readonly string _path;
    readonly Data _data;

    /// <summary>Set when the file exists but can't be read. Nothing is saved then, so it is never overwritten.</summary>
    public string? Problem { get; }
    public List<Bill> Bills => _data.Bills;
    public List<Debt> Debts => _data.Debts;
    public static string DefaultPath => Path.Combine(AppPaths.Data, "bills.dat");

    public BillBook(string path)
    {
        _path = path;
        _data = new();
        if (!File.Exists(path)) return;
        try { _data = JsonSerializer.Deserialize<Data>(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser)) ?? new(); }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
        {
            Problem = "Your bills could not be opened. They can only be read by the Windows account that saved them. The file was not changed: " + path;
        }
    }

    public void Save()
    {
        if (Problem is not null) throw new InvalidOperationException(Problem);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllBytes(_path + ".tmp", ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(_data), null, DataProtectionScope.CurrentUser));
        File.Move(_path + ".tmp", _path, true);
    }

    /// <summary>Bills that need a reminder today. Each is returned once a day until it is paid.</summary>
    public List<Bill> TakeReminders(DateOnly today)
    {
        var due = Bills.Where(b => !b.Finished && b.Reminded != today && b.Due.AddDays(-b.RemindDays) <= today).OrderBy(b => b.Due).ToList();
        if (due.Count == 0) return due;
        foreach (var bill in due) bill.Reminded = today;
        Save();
        return due;
    }

    public List<(DateOnly Month, decimal Total)> PaidByMonth(DateOnly today, int months)
    {
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(1 - months);
        return [.. Enumerable.Range(0, months).Select(i => first.AddMonths(i))
            .Select(m => (m, Bills.SelectMany(b => b.Payments).Where(p => p.Paid.Year == m.Year && p.Paid.Month == m.Month).Sum(p => p.Amount)))];
    }

    public static string DueText(DateOnly due, DateOnly today) => (due.DayNumber - today.DayNumber) switch
    {
        < -1 and var d => $"{-d} days overdue", -1 => "1 day overdue", 0 => "Due today", 1 => "Due tomorrow", <= 14 and var d => $"Due in {d} days", _ => $"Due {due:dd MMM yyyy}"
    };
}
