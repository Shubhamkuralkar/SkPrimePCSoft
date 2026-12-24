using System.Xml.Linq;
using Microsoft.Win32;
using SPrimePC.Core.Tools;
namespace SPrimePC.Tests;

public sealed class NewToolTests : IDisposable
{
    readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();
    static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact] public void Disk_map_adds_up_and_folds_small_items()
    {
        _temp.Write(@"big\video.mp4", 5 << 20); _temp.Write(@"big\deep\a.bin", 2 << 20); _temp.Write(@"tiny\x.txt", 100); _temp.Write("root.zip", 3 << 20);
        var (root, unreadable) = FolderSizes.Scan(_temp.Path);
        Assert.Equal(0, unreadable);
        Assert.Equal((10L << 20) + 100, root.Size);
        Assert.Equal(4, root.Files);
        Assert.Equal(["big", "root.zip", "Smaller items"], root.Children.Select(c => c.Name));
        Assert.Equal(root.Size, root.Children.Sum(c => c.Size));
        Assert.True(root.Children[0].CanOpen);
        Assert.False(root.Children[2].CanOpen);
    }

    [Theory] [InlineData(600, 400)] [InlineData(100, 900)]
    public void Treemap_areas_match_sizes_and_stay_inside(double w, double h)
    {
        double[] sizes = [60, 25, 10, 3, 1, 1];
        var tiles = Treemap.Layout(sizes, w, h);
        for (var i = 0; i < sizes.Length; i++)
        {
            Assert.Equal(sizes[i] / 100 * w * h, tiles[i].Width * tiles[i].Height, 3);
            Assert.True(tiles[i].X >= -0.001 && tiles[i].Y >= -0.001 && tiles[i].X + tiles[i].Width <= w + 0.001 && tiles[i].Y + tiles[i].Height <= h + 0.001);
            for (var j = 0; j < i; j++) // no overlaps
                Assert.True(tiles[i].X >= tiles[j].X + tiles[j].Width - 0.001 || tiles[j].X >= tiles[i].X + tiles[i].Width - 0.001 ||
                            tiles[i].Y >= tiles[j].Y + tiles[j].Height - 0.001 || tiles[j].Y >= tiles[i].Y + tiles[i].Height - 0.001);
        }
        Assert.Empty(Treemap.Layout([], w, h));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\" /x", @"C:\Program Files\App\unins000.exe", "/x")]
    [InlineData(@"C:\Program Files\My App\remove.exe -u", @"C:\Program Files\My App\remove.exe", "-u")]
    [InlineData("MsiExec.exe /I{1234-AB}", "MsiExec.exe", "/X{1234-AB}")]
    [InlineData("MsiExec.exe /X{1234-AB}", "MsiExec.exe", "/X{1234-AB}")]
    public void Uninstall_commands_are_split_correctly(string command, string file, string arguments) => Assert.Equal((file, arguments), Uninstaller.Split(command));

    static InstalledApp App(string name, string publisher = "", string? folder = null, string? blocked = null) =>
        new(name, publisher, 0, folder, "x.exe", null, null, RegistryHive.CurrentUser, RegistryView.Registry64, "none", blocked, null);

    [Fact] public void Leftovers_need_an_exact_name_and_no_other_owner()
    {
        _temp.Write(@"Photo Tool\settings.ini", 10); _temp.Write(@"Photo Tool Pro\settings.ini", 10); _temp.Write(@"Acme\Photo Tool\cache.bin", 10); _temp.Write(@"Google\x.txt", 10);
        string[] roots = [_temp.Path];
        List<string> Find(InstalledApp a, params InstalledApp[] rest) => [.. Uninstaller.FindLeftovers(a, rest, roots).Select(l => Path.GetRelativePath(_temp.Path, l.Path)).Order()];
        Assert.Equal([@"Acme\Photo Tool", "Photo Tool"], Find(App("Photo Tool 4.2 (x64)", "Acme Ltd")));
        Assert.Empty(Find(App("Photo Tool 4.2"), App("Photo Tool 5"))); // another version still uses it
        Assert.Empty(Find(App("Google")));
        Assert.Empty(Find(App("Photo")));
        Assert.Equal([@"Acme\Photo Tool"], Find(App("Photo Tool", "Acme"), App("Other", folder: _temp.At("Photo Tool", "bin"))));
    }

    [Fact] public void Installed_apps_are_listed_and_security_software_is_blocked()
    {
        var apps = Uninstaller.List();
        Assert.True(apps.Count > 5);
        Assert.Contains(apps, a => a.LastUsed is not null);
        Assert.All(apps.Where(a => a.Name.Contains("Security") || a.Name.Contains("Sure Click")), a => Assert.NotNull(a.Blocked));
        Assert.Throws<InvalidOperationException>(() => Uninstaller.Start(App("Guard", blocked: "Security software")));
    }

    [Fact] public void Only_folders_deep_inside_AppData_can_be_recycled()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] never = [local, Path.GetDirectoryName(local)!, @"C:\Windows", @"C:\Program Files"];
        Assert.Equal(never, Deleter.RecycleLeftovers(never));
    }

    [Fact] public void Health_levels_and_real_report()
    {
        Assert.Equal(new PcHealth.Battery(42772, 29936, 517), PcHealth.ParseBattery(XDocument.Parse(
            "<BatteryReport xmlns='http://x'><Batteries><Battery><DesignCapacity>42772</DesignCapacity><FullChargeCapacity>29936</FullChargeCapacity><CycleCount>517</CycleCount></Battery></Batteries></BatteryReport>")));
        Assert.Null(PcHealth.ParseBattery(XDocument.Parse("<BatteryReport><Batteries/></BatteryReport>")));
        Assert.Equal(HealthLevel.Watch, PcHealth.BatteryItem(new(100, 70, 5))!.Level);
        Assert.Equal(HealthLevel.Problem, PcHealth.BatteryItem(new(100, 40, 5))!.Level);
        Assert.Equal(HealthLevel.Problem, PcHealth.DriveItem("x", 1).Level);
        Assert.Equal(HealthLevel.Good, PcHealth.CrashItem([new("a.exe", 3)]).Level);
        var report = PcHealth.Read();
        Assert.Contains(report.Items, i => i.Title.StartsWith("Drive: "));
        Assert.Contains(report.Items, i => i.Title == "App crashes" && i.Level != HealthLevel.Unknown);
    }

    [Fact] public void Monthly_bill_on_the_31st_keeps_its_day()
    {
        var bill = new Bill { Name = "Rent", Amount = 100, Due = D(2027, 1, 31), Day = 31 };
        bill.Pay(D(2027, 1, 30)); Assert.Equal(D(2027, 2, 28), bill.Due);
        bill.Pay(D(2027, 2, 28)); Assert.Equal(D(2027, 3, 31), bill.Due);
        bill.UndoPay(); Assert.Equal(D(2027, 2, 28), bill.Due);
        Assert.Single(bill.Payments);
    }

    [Fact] public void Emi_ends_after_its_last_payment()
    {
        var emi = new Bill { Amount = 500, Due = D(2027, 1, 5), Day = 5, Left = 2 };
        Assert.Equal(1000, emi.OwedUntil(D(2027, 12, 31)));
        emi.Pay(D(2027, 1, 5)); Assert.False(emi.Finished);
        emi.Pay(D(2027, 2, 5)); Assert.True(emi.Finished);
        Assert.Equal(0, emi.OwedUntil(D(2027, 12, 31)));
        Assert.Throws<InvalidOperationException>(() => emi.Pay(D(2027, 3, 5)));
        emi.UndoPay(); Assert.False(emi.Finished); Assert.Equal(1, emi.Left); Assert.Equal(D(2027, 2, 5), emi.Due);
    }

    [Fact] public void Bills_survive_restart_are_encrypted_and_remind_once_a_day()
    {
        var file = _temp.At("bills.dat");
        var book = new BillBook(file);
        book.Bills.Add(new Bill { Name = "Electricity", Amount = 1234.5m, Due = D(2027, 1, 10), Day = 10 });
        book.Debts.Add(new Debt { Person = "Asha", Amount = 50 });
        book.Save();
        Assert.DoesNotContain("Electricity", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        book = new BillBook(file);
        Assert.Equal(1234.5m, book.Bills[0].Amount);
        Assert.Empty(book.TakeReminders(D(2027, 1, 6)));
        Assert.Single(book.TakeReminders(D(2027, 1, 7)));
        Assert.Empty(new BillBook(file).TakeReminders(D(2027, 1, 7))); // also not after a restart
        Assert.Single(book.TakeReminders(D(2027, 1, 8)));
        book.Bills[0].Pay(D(2027, 1, 8));
        Assert.Empty(book.TakeReminders(D(2027, 1, 9)));
        Assert.Equal([0, 1234.5m], book.PaidByMonth(D(2027, 1, 20), 2).Select(m => m.Total));
        Assert.Equal("Due tomorrow", BillBook.DueText(D(2027, 1, 2), D(2027, 1, 1)));
    }

    [Fact] public void Damaged_bill_file_is_never_overwritten()
    {
        var file = _temp.Write("bills.dat", 50);
        var before = File.ReadAllBytes(file);
        var book = new BillBook(file);
        Assert.NotNull(book.Problem);
        Assert.Throws<InvalidOperationException>(book.Save);
        Assert.Equal(before, File.ReadAllBytes(file));
    }
}
