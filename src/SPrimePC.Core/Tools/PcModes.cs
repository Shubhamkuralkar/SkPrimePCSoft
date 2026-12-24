using System.Runtime.InteropServices;

namespace SPrimePC.Core.Tools;

public enum PcMode { Off, Work, Game }

/// <summary>Work and game mode: the app in front gets the PC to itself. Everything is put back when the mode ends.</summary>
public sealed class ModeKeeper(SpeedGuard guard, AppSettings settings)
{
    /// <summary>Someone who walked away should not leave the screen on all night.</summary>
    static readonly TimeSpan Away = TimeSpan.FromMinutes(30);

    public PcMode Mode { get; private set; }

    /// <summary>What a mode slows down. Apps playing sound are left alone, so calls and music go on.</summary>
    public static IEnumerable<AppUse> Choose(PcMode mode, IEnumerable<AppUse> apps, IReadOnlySet<int> playing) =>
        apps.Where(a => a.CanChange && !a.InFront && a.Cpu >= (mode == PcMode.Game ? 0.005 : 0.05) && !a.Processes.Any(p => playing.Contains(p.Id)));

    /// <returns>Something the user should know, or null.</returns>
    public async Task<string?> Start(PcMode mode, IReadOnlyList<AppUse> apps, IReadOnlySet<int> playing)
    {
        Stop();
        Mode = mode;
        guard.Hold = true;
        KeepAwake(true);
        string? problem = null;
        if (mode == PcMode.Game)
        {
            // Saved to disk first: if the PC loses power, the next start of the app still puts it back.
            (settings.PowerBefore, var before) = (PowerMode.Current, settings.PowerBefore);
            settings.Save();
            try { PowerMode.SetBest(); }
            catch (Exception e) when (e is InvalidOperationException or EntryPointNotFoundException) { settings.PowerBefore = before; settings.Save(); problem = "Game mode is on, but the power mode stayed the same. " + e.Message; }
            foreach (var app in apps.Where(a => a.CanChange && !a.InFront && settings.CloseWhenSlow.Contains(a.Path)))
                if (app.HasWindow) await guard.AskToClose(app, TimeSpan.FromSeconds(5)); else await guard.ForceClose(app);
        }
        Check(apps, playing);
        return problem;
    }

    /// <summary>Call now and then while a mode is on, because other apps get busy later.</summary>
    public void Check(IReadOnlyList<AppUse> apps, IReadOnlySet<int> playing)
    {
        if (Mode == PcMode.Off) return;
        foreach (var app in Choose(Mode, apps, playing)) guard.SlowDown(app, auto: true);
        KeepAwake(SystemMonitor.IdleTime() < Away);
    }

    public void Stop()
    {
        if (Mode != PcMode.Off)
        {
            Mode = PcMode.Off;
            guard.Hold = false;
            KeepAwake(false);
            guard.RestoreAuto();
        }
        PutPowerBack();
    }

    /// <summary>Also called when the app starts, in case it was cut off during game mode.</summary>
    public void PutPowerBack()
    {
        if (settings.PowerBefore is not { } before) return;
        try { PowerMode.Set(before); } catch (Exception e) when (e is InvalidOperationException or EntryPointNotFoundException) { /* the PC maker's own tool took over */ }
        settings.PowerBefore = null;
        settings.Save();
    }

    static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000003 : 0x80000000);
    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint flags);
}

/// <summary>Remembers when each app was last in front, and picks the ones that may sleep.</summary>
public sealed class AppSleeper(DateTime start)
{
    readonly Dictionary<string, DateTime> _used = new(StringComparer.OrdinalIgnoreCase);

    public void Seen(string path, DateTime now) { if (path.Length > 0) _used[path] = now; }

    /// <summary>Only apps with a window that are doing next to nothing. A copy or export in the background goes on at full speed.</summary>
    public List<AppUse> Unused(IEnumerable<AppUse> apps, IReadOnlySet<int> playing, TimeSpan after, DateTime now) =>
        [.. apps.Where(a => a is { CanChange: true, HasWindow: true, InFront: false, Cpu: < 0.03, DataPerSecond: < 1_000_000 }
            && !a.Processes.Any(p => playing.Contains(p.Id)) && now - _used.GetValueOrDefault(a.Path, start) >= after)];
}
