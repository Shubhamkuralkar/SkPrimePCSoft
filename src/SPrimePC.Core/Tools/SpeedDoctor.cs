using System.Runtime.InteropServices;

namespace SPrimePC.Core.Tools;

public enum SpeedFix { None, SlowDown, Close, PowerMode, CleanUp, StartupApps, Restart }

/// <param name="Safe">Can be applied without asking: reversible and loses no work.</param>
public sealed record Finding(string Title, string Detail, SpeedFix Fix, bool Safe = false, AppUse? App = null);

public sealed record PcState(double Cpu, double Ram, long RamTotal, double SystemDriveFree, TimeSpan Uptime, int StartupApps, bool PowerModeIsSlow);

/// <summary>Turns measurements into plain-language causes and the fix for each.</summary>
public static class SpeedDoctor
{
    public const double HeavyCpu = 0.12, HeavyData = 25_000_000;

    public static List<Finding> Diagnose(PcState pc, IReadOnlyList<AppUse> apps)
    {
        var list = new List<Finding>();
        foreach (var app in apps.Where(a => a.Cpu >= HeavyCpu).OrderByDescending(a => a.Cpu))
            list.Add(app.CanChange
                ? new($"{app.Name} is using {app.Cpu:P0} of the processor", "Slowing it down lets your other apps go first. It keeps running.", SpeedFix.SlowDown, true, app)
                : new($"{app.Name} is using {app.Cpu:P0} of the processor", $"{app.Protection}, so it is left alone. This is often an update or a scan that finishes by itself.", SpeedFix.None));

        if (pc.Ram >= 0.8)
        {
            // Only apps big enough that closing them would really help.
            var big = apps.Where(a => a.CanChange && a.Memory >= Math.Max(500L << 20, pc.RamTotal / 20)).OrderByDescending(a => a.Memory).Take(4).ToList();
            if (big.Count == 0) list.Add(new($"Memory is {pc.Ram:P0} full", "No single app is to blame. Closing apps and browser tabs you don't need will help.", SpeedFix.None));
            foreach (var app in big)
                list.Add(new($"{app.Name} is using {Sizes.Format(app.Memory)} of memory", $"Memory is {pc.Ram:P0} full, which makes everything slower. Close it if you don't need it now.", SpeedFix.Close, App: app));
        }
        foreach (var app in apps.Where(a => a.CanChange && a.DataPerSecond >= HeavyData && a.Cpu < HeavyCpu).OrderByDescending(a => a.DataPerSecond).Take(2))
            list.Add(new($"{app.Name} is moving {Sizes.Format(app.DataPerSecond)} of data every second", "Heavy reading and writing can make the PC feel stuck.", SpeedFix.SlowDown, true, app));

        if (pc.PowerModeIsSlow) list.Add(new("Windows is not set to its fastest power mode", "Best performance is faster but uses more battery. You can change it back in Windows Settings, Power.", SpeedFix.PowerMode, true));
        if (pc.SystemDriveFree < 0.12) list.Add(new($"Only {pc.SystemDriveFree:P0} of the Windows drive is free", "Windows slows down when its drive is nearly full.", SpeedFix.CleanUp));
        if (pc.StartupApps > 8) list.Add(new($"{pc.StartupApps} apps open when you sign in", "Turning off the ones you don't need makes the PC start faster.", SpeedFix.StartupApps));
        if (pc.Uptime.TotalDays >= 7) list.Add(new($"The PC has not restarted for {pc.Uptime.Days} days", "A restart clears up memory and finishes updates. Save your work, then restart from the Start menu.", SpeedFix.Restart));
        return list;
    }

    public static PcState Read(SystemSnapshot now)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        return new(now.Cpu, now.Ram, now.RamTotal, (double)drive.AvailableFreeSpace / drive.TotalSize, now.Uptime,
            StartupManager.List().Count(i => i.Enabled), PowerMode.CanSpeedUp);
    }
}

/// <summary>The power mode slider in Windows Settings.</summary>
public static class PowerMode
{
    static readonly Guid Best = new("ded574b5-45a0-4f42-8737-46345c09c238");

    public static Guid? Current
    {
        get
        {
            try { return PowerGetEffectiveOverlayScheme(out var mode) == 0 ? mode : null; }
            catch (EntryPointNotFoundException) { return null; } // older Windows
        }
    }

    /// <summary>Only suggested when plugged in, because on battery the slower mode is usually wanted.</summary>
    public static bool CanSpeedUp => SystemMonitor.PluggedIn && Current is { } mode && mode != Best;

    public static void SetBest() => Set(Best);

    public static void Set(Guid mode)
    {
        if (PowerSetActiveOverlayScheme(mode) != 0 || Current != mode)
            throw new InvalidOperationException("Windows did not allow the power mode to change. Your company or PC maker may control it.");
    }

    [DllImport("powrprof")] static extern uint PowerGetEffectiveOverlayScheme(out Guid mode);
    [DllImport("powrprof")] static extern uint PowerSetActiveOverlayScheme(Guid mode);
}
