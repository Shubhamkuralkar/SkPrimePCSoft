using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Xml.Linq;

namespace SPrimePC.Core.Tools;

public enum HealthLevel { Good, Watch, Problem, Unknown }

/// <param name="Meter">0 to 1 when a bar makes sense, otherwise null.</param>
public sealed record HealthItem(string Title, string Value, string Advice, HealthLevel Level, double? Meter = null);
public sealed record CrashCount(string App, int Times);
public sealed record HealthReport(List<HealthItem> Items, List<CrashCount> Crashes);

public static class PcHealth
{
    const int Days = 30;

    public static HealthReport Read()
    {
        var items = new List<HealthItem>();
        Try(items, "Battery", () => BatteryItem(ReadBattery()));
        foreach (var drive in ReadDrives(items)) items.Add(drive);
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            items.Add(SpaceItem(drive.Name[..2], (double)drive.AvailableFreeSpace / drive.TotalSize, drive.AvailableFreeSpace));
        Try(items, "Sudden shutdowns", () => ShutdownItem(Events("System", "Microsoft-Windows-Kernel-Power", 41).Count));
        Try(items, "Blue screens", () => BlueScreenItem(Events("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001).Count));
        var crashes = new List<CrashCount>();
        Try(items, "App crashes", () =>
        {
            crashes = [.. Events("Application", "Application Error", 1000).Concat(Events("Application", "Application Hang", 1002))
                .Where(n => n.Length > 0).GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Select(g => new CrashCount(g.Key, g.Count())).OrderByDescending(c => c.Times)];
            return CrashItem(crashes);
        });
        return new(items, crashes);
    }

    static void Try(List<HealthItem> items, string title, Func<HealthItem?> read)
    {
        try { if (read() is { } item) items.Add(item); }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or IOException or ManagementException or System.Xml.XmlException or System.ComponentModel.Win32Exception)
        {
            items.Add(new(title, "Not available", "Windows did not share this information.", HealthLevel.Unknown));
        }
    }

    public sealed record Battery(long Designed, long Full, int Cycles);

    /// <summary>Windows' own battery report, which needs no administrator rights. Null when there is no battery.</summary>
    static Battery? ReadBattery()
    {
        var file = Path.Combine(Path.GetTempPath(), $"sprimepc-battery-{Guid.NewGuid():N}.xml");
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), $"/batteryreport /xml /output \"{file}\"") { CreateNoWindow = true, UseShellExecute = false })!;
            if (!process.WaitForExit(20000) || !File.Exists(file)) return null;
            return ParseBattery(XDocument.Load(file));
        }
        finally { File.Delete(file); }
    }

    public static Battery? ParseBattery(XDocument report)
    {
        long Sum(string name) => report.Descendants().Where(e => e.Name.LocalName == "Battery" && e.Parent?.Name.LocalName == "Batteries")
            .Sum(b => long.TryParse(b.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value, out var v) ? v : 0);
        return Sum("DesignCapacity") is > 0 and var designed && Sum("FullChargeCapacity") is > 0 and var full ? new(designed, full, (int)Sum("CycleCount")) : null;
    }

    public static HealthItem? BatteryItem(Battery? battery)
    {
        if (battery is null) return null;
        var health = Math.Min(1, (double)battery.Full / battery.Designed);
        var cycles = battery.Cycles > 0 ? $" after {battery.Cycles} charge cycles" : "";
        return new("Battery", $"{health:P0} of its original capacity{cycles}", health switch
        {
            >= 0.8 => "Holding its charge well.",
            >= 0.6 => "It runs noticeably shorter than when new. Keeping it between 20% and 80% slows the wear.",
            _ => "Worn out. Plan to replace it, and stop using it if the laptop case bulges."
        }, health >= 0.8 ? HealthLevel.Good : health >= 0.6 ? HealthLevel.Watch : HealthLevel.Problem, health);
    }

    static List<HealthItem> ReadDrives(List<HealthItem> items)
    {
        var list = new List<HealthItem>();
        Try(items, "Drive health", () =>
        {
            using var search = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, HealthStatus FROM MSFT_PhysicalDisk");
            foreach (var disk in search.Get()) using (disk) list.Add(DriveItem(disk["FriendlyName"]?.ToString() ?? "Drive", Convert.ToInt32(disk["HealthStatus"] ?? 5)));
            return null;
        });
        return list;
    }

    public static HealthItem DriveItem(string name, int status) => status switch
    {
        0 => new("Drive: " + name, "Healthy", "The drive reports no problems.", HealthLevel.Good),
        1 => new("Drive: " + name, "Warning", "The drive reports early signs of failure. Back up your files now.", HealthLevel.Problem),
        2 => new("Drive: " + name, "Failing", "Back up your files today and replace this drive.", HealthLevel.Problem),
        _ => new("Drive: " + name, "Unknown", "This drive does not report its health.", HealthLevel.Unknown)
    };

    public static HealthItem SpaceItem(string drive, double free, long bytes) => new($"Space on {drive}", $"{Sizes.Format(bytes)} free ({free:P0})",
        free >= 0.15 ? "Plenty of room." : free >= 0.05 ? "Getting full. Disk map shows what is using it." : "Almost full. Windows may stop updating or slow down.",
        free >= 0.15 ? HealthLevel.Good : free >= 0.05 ? HealthLevel.Watch : HealthLevel.Problem, 1 - free);

    public static HealthItem ShutdownItem(int count) => new("Sudden shutdowns", count == 0 ? "None in 30 days" : $"{count} in 30 days",
        count == 0 ? "The PC has always shut down properly." : "The PC lost power or froze. Check the charger and battery, and whether it gets very hot.",
        count == 0 ? HealthLevel.Good : count <= 2 ? HealthLevel.Watch : HealthLevel.Problem);

    public static HealthItem BlueScreenItem(int count) => new("Blue screens", count == 0 ? "None in 30 days" : $"{count} in 30 days",
        count == 0 ? "Windows has not crashed." : "Install Windows and driver updates. If it keeps happening, have the memory and drive tested.",
        count == 0 ? HealthLevel.Good : count == 1 ? HealthLevel.Watch : HealthLevel.Problem);

    public static HealthItem CrashItem(IReadOnlyList<CrashCount> crashes)
    {
        var total = crashes.Sum(c => c.Times);
        var often = crashes.Where(c => c.Times >= 5).ToList();
        return new("App crashes", total == 0 ? "None in 30 days" : $"{total} in 30 days",
            often.Count > 0 ? $"{often[0].App} crashes the most. Update or reinstall it." : total == 0 ? "Your apps are stable." : "A few now and then is normal.",
            often.Count > 0 ? HealthLevel.Watch : HealthLevel.Good);
    }

    /// <summary>The first detail of each matching event. For app crashes that is the program's name.</summary>
    static List<string> Events(string log, string provider, int id)
    {
        var query = $"*[System[Provider[@Name='{provider}'] and EventID={id} and TimeCreated[timediff(@SystemTime) <= {Days * 86400000L}]]]";
        var list = new List<string>();
        using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query));
        while (reader.ReadEvent() is { } record)
            using (record) list.Add(record.Properties.Count > 0 ? record.Properties[0].Value?.ToString() ?? "" : "");
        return list;
    }
}
