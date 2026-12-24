using System.Diagnostics;
using SPrimePC.Core;
using SPrimePC.Core.Tools;
namespace SPrimePC.Tests;

/// <summary>Reads this PC, but only ever changes a helper program that the test starts itself.</summary>
public class SpeedPackTests(Xunit.Abstractions.ITestOutputHelper log)
{
    static readonly HashSet<int> Silent = [];

    static AppUse App(string name, double cpu = 0.01, bool front = false, bool window = true, string? fixedBecause = null, int id = 1) =>
        new(name, $@"X:\{name}.exe", cpu, 1 << 20, 0, [new(id, 1)], window, front, fixedBecause);

    [Fact] public void Modes_only_pick_background_apps_that_make_no_sound()
    {
        AppUse[] apps = [App("Front", 0.5, front: true), App("Idle", 0.001), App("Light", 0.02), App("Heavy", 0.3), App("Music", 0.3, id: 7), App("Guard", 0.3, fixedBecause: "Security software")];
        Assert.Equal(["Light", "Heavy"], ModeKeeper.Choose(PcMode.Game, apps, new HashSet<int> { 7 }).Select(a => a.Name));
        Assert.Equal(["Heavy"], ModeKeeper.Choose(PcMode.Work, apps, new HashSet<int> { 7 }).Select(a => a.Name));
    }

    [Fact] public void Only_apps_that_were_not_used_for_a_while_may_sleep()
    {
        var start = new DateTime(2026, 1, 1, 9, 0, 0);
        var sleeper = new AppSleeper(start);
        AppUse[] apps = [App("Old"), App("Used"), App("Busy", 0.2), App("Music", id: 7), App("Hidden", window: false), App("Front", front: true), App("Guard", fixedBecause: "Security software")];
        sleeper.Seen(@"x:\used.exe", start.AddMinutes(20));
        List<string> At(int minutes) => [.. sleeper.Unused(apps, new HashSet<int> { 7 }, TimeSpan.FromMinutes(30), start.AddMinutes(minutes)).Select(a => a.Name)];
        Assert.Empty(At(29));
        Assert.Equal(["Old"], At(31));
        Assert.Equal(["Old", "Used"], At(51));
    }

    [Fact] public async Task A_sleeping_app_stays_asleep_until_it_is_used()
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "BusyApp.exe")) { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            process.PriorityClass = ProcessPriorityClass.Normal; // otherwise it takes over a low one from whatever runs the tests
            var app = (await AppUsage.MeasureAsync(TimeSpan.FromMilliseconds(500))).Single(a => a.Processes.Any(p => p.Id == process.Id));
            var guard = new SpeedGuard();
            Assert.True(guard.PutToSleep(app));
            Assert.True(guard.IsAsleep(app));
            for (var i = 0; i < 8; i++) await guard.AutoCheck(true, 0.1, 0.3, 0, [], () => Task.FromResult(new List<AppUse>())); // a calm PC wakes nothing
            process.Refresh();
            Assert.Equal(ProcessPriorityClass.BelowNormal, process.PriorityClass);
            guard.Wake(process.Id);
            process.Refresh();
            Assert.Equal(ProcessPriorityClass.Normal, process.PriorityClass);

            guard.Hold = true;
            guard.SlowDown(app, auto: true);
            for (var i = 0; i < 8; i++) await guard.AutoCheck(true, 0.1, 0.3, 0, [], () => Task.FromResult(new List<AppUse>())); // nor does it during a mode
            Assert.True(guard.IsSlowed(app));
            guard.Hold = false;
            guard.RestoreAuto();
            Assert.False(guard.IsSlowed(app));
        }
        finally { process.Kill(); process.WaitForExit(); }
    }

    [Fact] public async Task Work_mode_slows_a_busy_app_and_puts_it_back()
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "BusyApp.exe")) { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            process.PriorityClass = ProcessPriorityClass.Normal; // otherwise it takes over a low one from whatever runs the tests
            var app = (await AppUsage.MeasureAsync(TimeSpan.FromMilliseconds(500))).Single(a => a.Processes.Any(p => p.Id == process.Id));
            var guard = new SpeedGuard();
            var modes = new ModeKeeper(guard, new AppSettings());
            Assert.Null(await modes.Start(PcMode.Work, [app with { Cpu = 0.2 }], Silent)); // only the helper is in the list
            process.Refresh();
            Assert.Equal((ProcessPriorityClass.BelowNormal, true), (process.PriorityClass, guard.Hold));
            modes.Stop();
            process.Refresh();
            Assert.Equal((ProcessPriorityClass.Normal, false, PcMode.Off), (process.PriorityClass, guard.Hold, modes.Mode));
        }
        finally { process.Kill(); process.WaitForExit(); }
    }

    [Fact] public async Task Startup_time_ends_where_the_calm_begins()
    {
        double[] cpu = [0.9, 0.8, 0.2, 0.9, 0.3, 0.2, 0.1, 0.1, 0.1, 0.1];
        var i = 0;
        Assert.Equal(10, await StartupTimer.UntilCalm(() => Task.FromResult(((i + 1) * 2.0, cpu[i++]))));
        var t = 0.0;
        Assert.Equal(360, await StartupTimer.UntilCalm(() => Task.FromResult((t += 30, 1.0))));
        Assert.Equal("1 min 14 s", StartupTimer.Text(74));
        log.WriteLine($"signed in {StartupTimer.SignIn}; {string.Join(", ", AppUsage.UsedSince(DateTime.Today.AddDays(-30)).Take(3).Select(a => $"{a.Name} {a.CpuSeconds:0} s"))}");
    }

    [Fact] public void Services_that_Windows_or_security_need_are_fixed()
    {
        Assert.Equal(@"C:\Program Files\A b\c.exe", Services.FileOf(@"""C:\Program Files\A b\c.exe"" -k x.exe"));
        Assert.Equal(@"C:\Program Files\A b\c.exe", Services.FileOf(@"C:\Program Files\A b\c.exe --run"));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.NotNull(Services.WhyFixed("RpcSs", "Remote Procedure Call", windows + @"\system32\svchost.exe", "Microsoft Corporation"));
        Assert.NotNull(Services.WhyFixed("Any", "No program known", "", ""));
        Assert.NotNull(Services.WhyFixed("Falcon", "Sensor", @"C:\Program Files\x\y.exe", "CrowdStrike, Inc."));
        Assert.Null(Services.WhyFixed("Fax", "Fax", windows + @"\system32\fxssvc.exe", "Microsoft Corporation"));
        Assert.Null(Services.WhyFixed("Updater", "Example Updater", @"C:\Program Files\Example\u.exe", "Example"));

        var all = Services.List();
        log.WriteLine($"{all.Count} services, can change: {string.Join("; ", all.Where(s => s.Fixed is null).Select(s => s.Title))}");
        Assert.True(all.Count > 100);
        Assert.All(all.Where(s => s.Name is "RpcSs" or "WinDefend" or "Dhcp" or "EventLog" or "Winmgmt"), s => Assert.NotNull(s.Fixed));
        Assert.Contains(all, s => s.Matches("event log"));
        Assert.DoesNotContain(all, s => s.Matches("no such words anywhere"));
    }

    [Fact] public void The_helper_refuses_anything_not_on_its_list()
    {
        string[][] bad = [["--admin"], ["--admin", "format", "C"], ["--admin", "optimise", "C: /X"], ["--admin", "check", "c"], ["--admin", "service", "x' OR Name='Fax", "Disabled"], ["--admin", "service", "Fax", "Delete"]];
        Assert.All(bad, b => Assert.Equal(87, AdminTask.Perform(b)));
        Assert.Equal(5, AdminTask.Perform(["--admin", "service", "RpcSs", "Disabled"])); // refused by our own rule, before Windows is asked
        Assert.Equal(1060, AdminTask.Perform(["--admin", "service", "NoSuchService1", "Disabled"]));
    }

    [Fact] public void Heat_and_drives_are_read_in_plain_words()
    {
        Assert.Equal("Processor", Heat.NameOf(@"\_TZ.CPUZ"));
        Assert.Equal(HealthLevel.Unknown, Heat.Item([]).Level);
        Assert.Equal(HealthLevel.Good, Heat.Item([new("Processor", 60, false)]).Level);
        Assert.Equal(HealthLevel.Watch, Heat.Item([new("Processor", 60, true)]).Level);
        Assert.Equal(HealthLevel.Problem, Heat.Item([new("Processor", 97, false)]).Level);
        Assert.Equal("C", DriveCare.LetterOf("Windows  (C:)"));
        Assert.Null(DriveCare.LetterOf("Recovery"));
        var clock = Stopwatch.StartNew();
        log.WriteLine($"{string.Join(", ", Heat.Read().Select(h => $"{h.Name} {h.Celsius:0}"))} in {clock.ElapsedMilliseconds} ms; {string.Join(", ", DriveCare.List())}; playing {Sound.Playing().Count}");
        Assert.NotEmpty(DriveCare.List());
    }

    [Fact] public void Effects_are_read_and_writing_the_same_values_changes_nothing()
    {
        var before = LightEffects.Read();
        log.WriteLine(string.Join(", ", before));
        Assert.True(before.Count >= 8);
        LightEffects.Write(before);
        Assert.Equal(before, LightEffects.Read());
    }

    [Fact] public void Deep_clean_stays_inside_cache_folders()
    {
        string[] known = ["cache2", "Cache", "Code Cache", "GPUCache", "CachedData", "D3DSCache", "DXCache", "DxCache", "ShaderCache", "npm-cache", "v3-cache"];
        Assert.All(Cleaner.DeepCategories().SelectMany(c => c.Folders), f => Assert.Contains(Path.GetFileName(f), known));
        foreach (var c in Cleaner.DeepCategories()) log.WriteLine($"{c.Name}: {Sizes.Format(Cleaner.Scan(c).Size)}");
    }
}
