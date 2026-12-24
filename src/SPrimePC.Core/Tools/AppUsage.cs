using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SPrimePC.Core.Tools;

/// <summary>One running copy. The start time guards against Windows reusing an id for another program.</summary>
public readonly record struct ProcessRef(int Id, long Started);

/// <param name="Cpu">Share of the whole processor, 0 to 1.</param>
/// <param name="Protection">Why this app is left alone, or null when it may be slowed or closed.</param>
public sealed record AppUse(string Name, string Path, double Cpu, long Memory, double DataPerSecond,
    IReadOnlyList<ProcessRef> Processes, bool HasWindow, bool InFront, string? Protection)
{
    public bool CanChange => Protection is null;
}

/// <summary>Measures what each program uses. Processes of the same program are added together.</summary>
public static class AppUsage
{
    static readonly ConcurrentDictionary<string, (string Name, string Company, string Product)> Details = new(StringComparer.OrdinalIgnoreCase);

    static readonly string[] SecurityVendors =
    [
        "Bromium", "CrowdStrike", "SentinelOne", "Sophos", "Symantec", "Broadcom", "Trend Micro", "McAfee", "Trellix", "Musarubra", "Kaspersky",
        "ESET", "Palo Alto", "Cisco", "Zscaler", "Fortinet", "Quick Heal", "Seqrite", "Cylance", "Forcepoint", "Carbon Black", "Netskope",
        "Bitdefender", "Avast", "AVG", "Malwarebytes", "Check Point", "Tanium", "Qualys", "Ivanti", "ManageEngine", "Zoho"
    ];

    // Looked for in the folder, description and product name too, because some security programs leave the company blank.
    static readonly string[] SecurityWords = ["security", "antivirus", "anti-virus", "endpoint", "defender", "sure click", "sure sense", "wolf security", "firewall"];

    readonly record struct Reading(long CpuTicks, ulong Data);

    public static async Task<List<AppUse>> MeasureAsync(TimeSpan duration, CancellationToken ct = default)
    {
        var first = Read(out _);
        var clock = Stopwatch.StartNew();
        await Task.Delay(duration, ct).ConfigureAwait(false);
        var second = Read(out var programs);
        var seconds = clock.Elapsed.TotalSeconds;
        var front = FrontProcess();
        var windows = ProcessesWithWindows();

        return [.. programs.GroupBy(p => p.Path.Length > 0 ? p.Path : p.Name, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            double cpu = 0, data = 0;
            foreach (var p in group)
            {
                if (!first.TryGetValue(p.Ref, out var a) || !second.TryGetValue(p.Ref, out var b)) continue;
                cpu += TimeSpan.FromTicks(b.CpuTicks - a.CpuTicks).TotalSeconds / seconds / Environment.ProcessorCount;
                if (b.Data > a.Data) data += (b.Data - a.Data) / seconds;
            }
            var any = group.First();
            return new AppUse(NameOf(any.Path, any.Name), any.Path, Math.Clamp(cpu, 0, 1), group.Sum(p => p.Memory), data,
                [.. group.Select(p => p.Ref)], group.Any(p => windows.Contains(p.Ref.Id)), group.Any(p => p.Ref.Id == front),
                WhyProtected(any.Path, group.All(p => p.SameSession)));
        }).OrderByDescending(a => a.Cpu)];
    }

    sealed record Program(ProcessRef Ref, string Name, string Path, long Memory, bool SameSession);

    static Dictionary<ProcessRef, Reading> Read(out List<Program> programs)
    {
        var readings = new Dictionary<ProcessRef, Reading>();
        programs = [];
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                if (process.Id is 0 or 4) continue;
                var handle = OpenProcess(0x1000, false, process.Id); // limited information only
                if (handle == IntPtr.Zero) continue;
                try
                {
                    if (!GetProcessTimes(handle, out var started, out _, out var kernel, out var user)) continue;
                    GetProcessIoCounters(handle, out var io);
                    var size = 1024;
                    var path = new StringBuilder(size);
                    if (!QueryFullProcessImageName(handle, 0, path, ref size)) path.Clear();
                    var id = new ProcessRef(process.Id, started);
                    readings[id] = new(kernel + user, io.ReadBytes + io.WriteBytes);
                    programs.Add(new(id, process.ProcessName, path.ToString(), process.WorkingSet64, process.SessionId == session));
                }
                catch (InvalidOperationException) { /* it ended while we were looking */ }
                finally { CloseHandle(handle); }
            }
        return readings;
    }

    static (string Name, string Company, string Product) DetailsOf(string path) => Details.GetOrAdd(path, p =>
    {
        try { var i = FileVersionInfo.GetVersionInfo(p); return (i.FileDescription?.Trim() ?? "", i.CompanyName ?? "", i.ProductName ?? ""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ("", "", ""); }
    });

    static string NameOf(string path, string fallback) => path.Length > 0 && DetailsOf(path).Name is { Length: > 0 } name ? name : fallback;

    public static string? WhyProtected(string path, bool sameSession)
    {
        if (path.Length == 0 || !sameSession) return "Runs as part of Windows";
        if (SafePaths.IsUnder(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) return "Part of Windows";
        if (string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return "This app";
        if (Path.GetFileName(path).Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) return "Shared part of other apps";
        var (name, company, product) = DetailsOf(path);
        return IsSecurity(company, $"{path}|{name}|{product}") ? "Security software" : null;
    }

    public static bool IsSecurity(string company, string otherText) =>
        SecurityVendors.Any(v => company.Contains(v, StringComparison.OrdinalIgnoreCase)) ||
        SecurityWords.Any(w => otherText.Contains(w, StringComparison.OrdinalIgnoreCase));

    public static int FrontProcess()
    {
        var window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out var id);
        // Store apps are shown inside a window of Windows itself. The real app owns a window within it.
        if (Path.GetFileName(PathOf(id)).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            var (host, inner) = (id, 0);
            EnumChildWindows(window, (child, _) =>
            {
                GetWindowThreadProcessId(child, out var owner);
                if (owner != host) inner = owner;
                return inner == 0;
            }, IntPtr.Zero);
            if (inner != 0) return inner;
        }
        return id;
    }

    /// <summary>The program file of a running process, or an empty text when Windows doesn't say.</summary>
    public static string PathOf(int id)
    {
        var handle = OpenProcess(0x1000, false, id);
        if (handle == IntPtr.Zero) return "";
        try
        {
            var size = 1024;
            var path = new StringBuilder(size);
            return QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString() : "";
        }
        finally { CloseHandle(handle); }
    }

    /// <summary>Processor time used so far by each program of this user that started after the given moment.</summary>
    public static List<StartupLoad> UsedSince(DateTime moment)
    {
        var readings = Read(out var programs);
        return [.. programs.Where(p => p.SameSession && p.Path.Length > 0 && DateTime.FromFileTime(p.Ref.Started) >= moment)
            .GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => new StartupLoad(NameOf(g.Key, g.First().Name), g.Key, TimeSpan.FromTicks(g.Sum(p => readings[p.Ref].CpuTicks)).TotalSeconds))
            .OrderByDescending(a => a.CpuSeconds)];
    }

    static HashSet<int> ProcessesWithWindows() => [.. Windows().Select(w => w.ProcessId)];

    internal static List<(IntPtr Handle, int ProcessId)> Windows()
    {
        var list = new List<(IntPtr, int)>();
        EnumWindows((window, _) =>
        {
            if (IsWindowVisible(window) && GetWindow(window, 4) == IntPtr.Zero && GetWindowTextLength(window) > 0)
            {
                GetWindowThreadProcessId(window, out var id);
                list.Add((window, id));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO { public ulong ReadCount, WriteCount, OtherCount, ReadBytes, WriteBytes, OtherBytes; }
    delegate bool WindowCallback(IntPtr window, IntPtr extra);

    [DllImport("kernel32", SetLastError = true)] internal static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32")] internal static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32")] internal static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32")] static extern bool GetProcessIoCounters(IntPtr process, out IO io);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int size);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out int id);
    [DllImport("user32")] static extern bool EnumWindows(WindowCallback callback, IntPtr extra);
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr extra);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr window, uint relation);
    [DllImport("user32")] static extern int GetWindowTextLength(IntPtr window);
}
