using System.Diagnostics;

namespace SPrimePC.Core.Tools;

public sealed record StartupLoad(string Name, string Path, double CpuSeconds);

/// <param name="Seconds">From signing in until the processor calmed down.</param>
public sealed record StartupRecord(DateTime SignIn, double Seconds, List<StartupLoad> Apps);

/// <summary>
/// Measures how long the PC stays busy after signing in, and which apps cause it. Windows keeps its own figures for administrators only,
/// so SPrimePC measures it itself when it starts with Windows.
/// </summary>
public static class StartupTimer
{
    const double Calm = 0.35, Longest = 360;
    const int CalmReadings = 5;

    static string DefaultPath => Path.Combine(AppPaths.Data, "startup.json");

    public static List<StartupRecord> History()
    {
        try { return JsonStore.Load<List<StartupRecord>>(DefaultPath) ?? []; }
        catch (System.Text.Json.JsonException) { return []; }
    }

    /// <summary>When the desktop of this user started. Null when Explorer isn't running.</summary>
    public static DateTime? SignIn
    {
        get
        {
            var session = Process.GetCurrentProcess().SessionId;
            var times = new List<DateTime>();
            foreach (var process in Process.GetProcessesByName("explorer"))
                using (process)
                    try { if (process.SessionId == session) times.Add(process.StartTime); }
                    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* ended */ }
            return times.Count > 0 ? times.Min() : null;
        }
    }

    /// <summary>Measures once per sign-in, and only when the app itself started soon after it.</summary>
    public static async Task Watch()
    {
        // Explorer can also restart in the middle of the day. Then the PC has been on for longer than a start takes.
        if (SignIn is not { } signIn || DateTime.Now - signIn > TimeSpan.FromMinutes(2)) return;
        var history = History();
        if (history.Any(r => (r.SignIn - signIn).Duration() < TimeSpan.FromSeconds(5))) return;

        var monitor = new SystemMonitor();
        monitor.Read();
        var seconds = await UntilCalm(async () => { await Task.Delay(2000); return ((DateTime.Now - signIn).TotalSeconds, monitor.Read().Cpu); });
        var apps = await Task.Run(() => AppUsage.UsedSince(signIn.AddSeconds(-5)));
        history.Insert(0, new(signIn, seconds, [.. apps.Where(a => a.CpuSeconds >= 0.5 && !a.Path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)).Take(8)]));
        JsonStore.Save(DefaultPath, history.Take(20).ToList());
    }

    /// <summary>The time of the first reading of a calm period, so the waiting to be sure isn't counted.</summary>
    public static async Task<double> UntilCalm(Func<Task<(double Seconds, double Cpu)>> read)
    {
        var (calm, since) = (0, 0.0);
        while (true)
        {
            var (seconds, cpu) = await read();
            if (cpu > Calm) calm = 0;
            else if (calm++ == 0) since = seconds;
            if (calm >= CalmReadings) return since;
            if (seconds >= Longest) return Longest;
        }
    }

    public static string Text(double seconds) => seconds >= Longest ? "more than 6 minutes" : seconds < 60 ? $"{seconds:0} seconds" : $"{(int)seconds / 60} min {(int)seconds % 60} s";
}
