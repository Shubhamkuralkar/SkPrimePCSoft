using System.Diagnostics;
using SPrimePC.Core.Tools;
namespace SPrimePC.Tests;

/// <summary>Only ever changes a busy helper program that the test starts itself.</summary>
public sealed class SpeedTests : IDisposable
{
    static readonly string Helper = Path.Combine(AppContext.BaseDirectory, "BusyApp.exe");
    readonly List<Process> _started = [];

    Process Burn()
    {
        var p = Process.Start(new ProcessStartInfo(Helper) { CreateNoWindow = true, UseShellExecute = false })!;
        _started.Add(p);
        p.PriorityClass = ProcessPriorityClass.Normal; // otherwise it takes over a low one from whatever runs the tests
        return p;
    }
    public void Dispose()
    {
        foreach (var p in _started) { if (!p.HasExited) p.Kill(); p.WaitForExit(); p.Dispose(); }
    }

    [Fact] public async Task Finds_slows_restores_and_closes_a_busy_app()
    {
        var process = Burn();
        var before = process.PriorityClass;
        var apps = await AppUsage.MeasureAsync(TimeSpan.FromSeconds(1));
        var busy = Assert.Single(apps, a => a.Path == Helper);
        Assert.True(busy.Cpu > 0.3 / Environment.ProcessorCount, $"cpu {busy.Cpu}");
        Assert.True(busy.CanChange);

        var guard = new SpeedGuard();
        Assert.True(guard.SlowDown(busy));
        process.Refresh();
        Assert.Equal(ProcessPriorityClass.BelowNormal, process.PriorityClass);
        guard.RestoreAll();
        process.Refresh();
        Assert.Equal(before, process.PriorityClass);
        Assert.False(guard.IsSlowed(busy));

        Assert.True(await guard.ForceClose(busy));
        Assert.True(process.WaitForExit(2000));
    }

    [Fact] public async Task Windows_and_this_app_are_protected()
    {
        var apps = await AppUsage.MeasureAsync(TimeSpan.FromMilliseconds(200));
        Assert.All(apps.Where(a => a.Path.StartsWith(@"C:\Windows\", StringComparison.OrdinalIgnoreCase)), a => Assert.False(a.CanChange, a.Path));
        var me = apps.Single(a => a.Processes.Any(p => p.Id == Environment.ProcessId));
        Assert.False(me.CanChange);
        Assert.NotNull(AppUsage.WhyProtected(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\1.0\msedgewebview2.exe", true));
        Assert.Equal("Security software", AppUsage.WhyProtected(@"C:\Program Files\HP\Sure Click\bin\Br-uxendm.exe", true)); // has no company name
        Assert.Null(AppUsage.WhyProtected(@"C:\Program Files\Google\Chrome\Application\chrome.exe", true));
        // Even a caller that lies about protection is refused.
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SpeedGuard().ForceClose(me with { Protection = null }));
    }

    static AppUse App(string name, double cpu = 0, long memory = 0, double data = 0, bool front = false, string? protection = null) =>
        new(name, @"X:\apps\" + name + ".exe", cpu, memory, data, [new ProcessRef(-1, 1)], false, front, protection);

    [Fact] public void Diagnosis_names_causes_and_never_offers_to_touch_protected_apps()
    {
        var slow = new PcState(0.95, 0.92, 16L << 30, 0.05, TimeSpan.FromDays(9), 12, true);
        var found = SpeedDoctor.Diagnose(slow, [App("Hog", 0.5), App("Defender", 0.3, protection: "Part of Windows"), App("Browser", 0.01, 3L << 30), App("Copier", 0, 0, 50_000_000)]);
        Assert.Equal([SpeedFix.SlowDown, SpeedFix.None, SpeedFix.Close, SpeedFix.SlowDown, SpeedFix.PowerMode, SpeedFix.CleanUp, SpeedFix.StartupApps, SpeedFix.Restart], found.Select(f => f.Fix));
        Assert.All(found.Where(f => f.Fix == SpeedFix.Close), f => Assert.False(f.Safe)); // closing always needs a yes
        Assert.Empty(SpeedDoctor.Diagnose(new PcState(0.1, 0.4, 16L << 30, 0.5, TimeSpan.FromHours(3), 4, false), [App("Quiet", 0.02, 3L << 30)]));
    }

    [Fact] public async Task Automatic_mode_waits_then_slows_only_background_apps_and_restores()
    {
        var process = Burn();
        var busy = (await AppUsage.MeasureAsync(TimeSpan.FromMilliseconds(300))).Single(a => a.Path == Helper) with { Cpu = 0.6 };
        var guard = new SpeedGuard();
        var measured = 0;
        Task Check(double cpu, AppUse app, int front = 0) => guard.AutoCheck(true, cpu, 0.5, front, [], () => { measured++; return Task.FromResult(new List<AppUse> { app }); });

        await Check(0.95, busy); await Check(0.95, busy); await Check(0.4, busy); // a short spike is ignored
        Assert.Equal(0, measured);
        for (var i = 0; i < 3; i++) await Check(0.95, busy with { InFront = true });
        Assert.False(guard.IsSlowed(busy)); // the app in use is never slowed
        for (var i = 0; i < 3; i++) await Check(0.95, busy);
        Assert.True(guard.IsSlowed(busy));
        await Check(0.95, busy, front: process.Id); // the user switches to it
        Assert.False(guard.IsSlowed(busy));
        for (var i = 0; i < 3; i++) await Check(0.95, busy);
        Assert.True(guard.IsSlowed(busy));
        for (var i = 0; i < 6; i++) await Check(0.2, busy);
        Assert.False(guard.IsSlowed(busy));
        for (var i = 0; i < 5; i++) await guard.AutoCheck(false, 0.95, 0.95, 0, [busy.Path], () => throw new Exception("must not even measure"));
        Assert.False(process.HasExited); // automatic mode never closed it
    }

    [Fact] public async Task Automatic_mode_closes_only_apps_the_user_listed()
    {
        var process = Burn();
        var busy = (await AppUsage.MeasureAsync(TimeSpan.FromMilliseconds(300))).Single(a => a.Path == Helper);
        var guard = new SpeedGuard();
        for (var i = 0; i < 3; i++) await guard.AutoCheck(true, 0.3, 0.95, 0, [@"X:\other.exe"], () => Task.FromResult(new List<AppUse> { busy }));
        Assert.False(process.HasExited);
        for (var i = 0; i < 3; i++) await guard.AutoCheck(true, 0.3, 0.95, 0, [busy.Path], () => Task.FromResult(new List<AppUse> { busy }));
        Assert.True(process.WaitForExit(2000));
        Assert.Contains(guard.Log, l => l.Important);
    }

    [Fact] public void Power_mode_can_be_read() => Assert.NotNull(PowerMode.Current);
}
