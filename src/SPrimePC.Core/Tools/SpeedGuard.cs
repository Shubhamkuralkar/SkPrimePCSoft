using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SPrimePC.Core.Tools;

public sealed record SpeedEvent(DateTime Time, string Text, bool Important = false);

/// <summary>Slows down, restores and closes apps, and does so by itself when automatic mode is on.</summary>
public sealed class SpeedGuard
{
    const double Busy = 0.80, Calm = 0.50, Full = 0.90;
    const int BusyChecks = 3, CalmChecks = 6;

    sealed record Slowed(string App, ProcessPriorityClass Before, bool Auto, bool Asleep = false);

    readonly Dictionary<ProcessRef, Slowed> _slowed = [];
    readonly Dictionary<string, DateTime> _closeTried = new(StringComparer.OrdinalIgnoreCase);
    readonly List<SpeedEvent> _log = [];
    int _busy, _calm, _full;

    public IReadOnlyList<SpeedEvent> Log => _log;
    public event Action<SpeedEvent>? Happened;

    /// <summary>True while a work or game mode is on: apps then stay slow until you use them or the mode ends.</summary>
    public bool Hold { get; set; }

    public bool IsAsleep(AppUse app) => app.Processes.Any(p => _slowed.TryGetValue(p, out var s) && s.Asleep);
    public bool IsSlowed(AppUse app) => app.Processes.Any(_slowed.ContainsKey);

    /// <summary>Gives an app less processor time than others. Reversible; the app keeps running.</summary>
    public bool SlowDown(AppUse app, bool auto = false) => Slow(app, auto, false);

    /// <summary>Lowest priority, and its memory is handed back to Windows. The app keeps running and wakes when it is used.</summary>
    public bool PutToSleep(AppUse app)
    {
        if (!Slow(app, true, true)) return false;
        foreach (var target in app.Processes) Use(target, process => EmptyWorkingSet(process.Handle));
        return true;
    }

    bool Slow(AppUse app, bool auto, bool sleep)
    {
        Require(app);
        var any = false;
        foreach (var target in app.Processes.Where(p => !_slowed.ContainsKey(p)))
            Use(target, process =>
            {
                var before = process.PriorityClass;
                // Apps that already chose a low priority are left as they are.
                if (before is ProcessPriorityClass.Idle or ProcessPriorityClass.BelowNormal) return;
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
                Efficiency(process, true);
                _slowed[target] = new(app.Name, before, auto, sleep);
                any = true;
            });
        if (any) Note(sleep ? $"Put {app.Name} to sleep" : $"Slowed down {app.Name}");
        return any;
    }

    public void Restore(AppUse app) => Restore(p => app.Processes.Contains(p.Key));
    public void RestoreAll() => Restore(_ => true);
    /// <summary>Undoes what was done by itself, but leaves sleeping apps and the ones the user slowed down.</summary>
    public void RestoreAuto() => Restore(s => s.Value is { Auto: true, Asleep: false });
    public void WakeAll() => Restore(s => s.Value.Asleep);

    /// <summary>Someone switched to an app: give it full speed straight away.</summary>
    public void Wake(int frontProcess)
    {
        foreach (var name in _slowed.Where(s => s.Value.Auto && s.Key.Id == frontProcess).Select(s => s.Value.App).Distinct().ToList())
            Restore(s => s.Value.Auto && s.Value.App == name);
    }

    void Restore(Func<KeyValuePair<ProcessRef, Slowed>, bool> which)
    {
        var chosen = _slowed.Where(which).ToList();
        foreach (var (target, slowed) in chosen)
        {
            Use(target, process => { process.PriorityClass = slowed.Before; Efficiency(process, false); });
            _slowed.Remove(target);
        }
        foreach (var name in chosen.Select(c => c.Value.App).Distinct()) Note($"{name} is back to normal speed");
    }

    /// <summary>Asks an app to close the normal way, so it can offer to save. Returns true when it is gone.</summary>
    public async Task<bool> AskToClose(AppUse app, TimeSpan wait)
    {
        Require(app);
        var ids = app.Processes.Select(p => p.Id).ToHashSet();
        foreach (var (window, id) in AppUsage.Windows()) if (ids.Contains(id)) PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero);
        var until = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < until && app.Processes.Any(IsRunning)) await Task.Delay(200);
        return Finished(app);
    }

    /// <summary>Ends an app at once. Unsaved work in it is lost, so the caller must have asked first.</summary>
    public async Task<bool> ForceClose(AppUse app)
    {
        Require(app);
        await Task.Run(() => { foreach (var target in app.Processes) Use(target, process => { process.Kill(); process.WaitForExit(3000); }); });
        return Finished(app);
    }

    bool Finished(AppUse app)
    {
        if (app.Processes.Any(IsRunning)) return false;
        foreach (var p in app.Processes) _slowed.Remove(p);
        Note($"Closed {app.Name}");
        return true;
    }

    /// <summary>
    /// Call every 5 seconds. Measures single apps only after the PC has been struggling for a while,
    /// so watching costs almost nothing.
    /// </summary>
    /// <param name="act">False only undoes earlier changes, for when automatic mode is off.</param>
    public async Task AutoCheck(bool act, double cpu, double ram, int frontProcess, ICollection<string> alwaysClose, Func<Task<List<AppUse>>> measure)
    {
        Wake(frontProcess);

        _busy = cpu >= Busy ? _busy + 1 : 0;
        _full = ram >= Full ? _full + 1 : 0;
        _calm = cpu < Calm ? _calm + 1 : 0;
        if (_calm >= CalmChecks && !Hold) RestoreAuto();

        if (!act) return;
        var tooBusy = _busy >= BusyChecks;
        var tooFull = _full >= BusyChecks && alwaysClose.Count > 0;
        if (!tooBusy && !tooFull) return;
        _busy = _full = 0;

        foreach (var app in (await measure()).Where(a => a.CanChange && !a.InFront))
        {
            var close = alwaysClose.Contains(app.Path) && (tooFull || app.Cpu >= 0.05);
            if (close && DateTime.UtcNow - _closeTried.GetValueOrDefault(app.Path) > TimeSpan.FromMinutes(10))
            {
                _closeTried[app.Path] = DateTime.UtcNow;
                // An app with a window is only asked, so it can still show "Do you want to save?".
                var closed = app.HasWindow ? await AskToClose(app, TimeSpan.FromSeconds(5)) : await ForceClose(app);
                if (closed) { Note($"Closed {app.Name} because the PC was slow", true); continue; }
            }
            if (tooBusy && app.Cpu >= SpeedDoctor.HeavyCpu) SlowDown(app, auto: true);
        }
    }

    static void Require(AppUse app)
    {
        // Checked again here, so no screen or setting can ever get around it.
        if ((app.Protection ?? AppUsage.WhyProtected(app.Path, true)) is { } reason) throw new InvalidOperationException($"{app.Name} can't be changed: {reason}.");
    }

    void Note(string text, bool important = false)
    {
        var item = new SpeedEvent(DateTime.Now, text, important);
        _log.Insert(0, item);
        if (_log.Count > 50) _log.RemoveAt(50);
        Happened?.Invoke(item);
    }

    static bool IsRunning(ProcessRef target)
    {
        var handle = AppUsage.OpenProcess(0x1000, false, target.Id);
        if (handle == IntPtr.Zero) return false;
        try { return AppUsage.GetProcessTimes(handle, out var started, out var ended, out _, out _) && started == target.Started && ended == 0; }
        finally { AppUsage.CloseHandle(handle); }
    }

    static void Use(ProcessRef target, Action<Process> action)
    {
        if (!IsRunning(target)) return;
        try { using var process = Process.GetProcessById(target.Id); action(process); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { /* ended, or not ours to change */ }
    }

    /// <summary>The same "Efficiency mode" that Task Manager offers.</summary>
    static void Efficiency(Process process, bool on)
    {
        var state = new THROTTLING { Version = 1, ControlMask = on ? 1u : 0u, StateMask = on ? 1u : 0u };
        SetProcessInformation(process.Handle, 4, ref state, Marshal.SizeOf<THROTTLING>());
    }

    [StructLayout(LayoutKind.Sequential)] struct THROTTLING { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32")] static extern bool SetProcessInformation(IntPtr process, int kind, ref THROTTLING state, int size);
    [DllImport("psapi")] static extern bool EmptyWorkingSet(IntPtr process);
    [DllImport("user32")] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
}
