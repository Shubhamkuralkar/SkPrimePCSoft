using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;

namespace SPrimePC.Core.Tools;

public enum ServiceMode { Automatic, Manual, Disabled }

/// <param name="Fixed">Why it can't be changed here, or null.</param>
public sealed record ServiceItem(string Name, string Title, string Description, bool Running, ServiceMode? Mode, string Company, string? Fixed)
{
    public bool Matches(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(word => $"{Title}\n{Name}\n{Company}\n{Description}".Contains(word, StringComparison.CurrentCultureIgnoreCase));
}

/// <summary>Background services. Most belong to Windows and are only shown.</summary>
public static partial class Services
{
    /// <summary>Services of Windows that many people never need, in plain words.</summary>
    static readonly Dictionary<string, string> Optional = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Spooler"] = "Printing. Turn it off only if you never print or save as PDF.",
        ["Fax"] = "Sending and receiving faxes.",
        ["WSearch"] = "Makes searching for files fast. Without it, searches are slower but the drive is quieter.",
        ["SysMain"] = "Loads apps you use often into memory in advance.",
        ["DiagTrack"] = "Sends usage information to Microsoft.",
        ["MapsBroker"] = "Downloads offline maps.",
        ["RetailDemo"] = "Shop display mode.",
        ["XblAuthManager"] = "Xbox sign-in for games.",
        ["XblGameSave"] = "Xbox saved games in the cloud.",
        ["XboxNetApiSvc"] = "Xbox online play.",
        ["XboxGipSvc"] = "Xbox controllers and accessories.",
        ["WMPNetworkSvc"] = "Shares Windows Media Player music on your network.",
        ["lfsvc"] = "Tells apps where you are.",
        ["PhoneSvc"] = "Phone calls through the PC.",
        ["stisvc"] = "Scanners and some cameras.",
        ["WerSvc"] = "Sends crash reports to Microsoft."
    };

    public static List<ServiceItem> List() => Read("");

    static List<ServiceItem> Read(string filter)
    {
        var companies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<ServiceItem>();
        using var search = new ManagementObjectSearcher($"SELECT Name, DisplayName, Description, State, StartMode, PathName FROM Win32_Service{filter}");
        foreach (var service in search.Get())
            using (service)
            {
                string Text(string key) => service[key]?.ToString() ?? "";
                var path = FileOf(Text("PathName"));
                if (!companies.TryGetValue(path, out var company)) companies[path] = company = CompanyOf(path);
                ServiceMode? mode = Text("StartMode") switch { "Auto" => ServiceMode.Automatic, "Manual" => ServiceMode.Manual, "Disabled" => ServiceMode.Disabled, _ => null };
                var title = Text("DisplayName") is { Length: > 0 } t ? t : Text("Name");
                list.Add(new(Text("Name"), title, Optional.TryGetValue(Text("Name"), out var plain) ? plain : Text("Description"), Text("State") == "Running", mode, company,
                    mode is null ? "Managed by Windows" : WhyFixed(Text("Name"), title, path, company)));
            }
        return [.. list.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static string? WhyFixed(string name, string title, string path, string company)
    {
        if (AppUsage.IsSecurity(company, $"{name}|{title}|{path}")) return "Security software";
        if (Optional.ContainsKey(name)) return null;
        return path.Length == 0 || SafePaths.IsUnder(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ? "Needed by Windows" : null;
    }

    /// <summary>The program in a service's command line, which may or may not have quotes and arguments.</summary>
    public static string FileOf(string command)
    {
        var match = ProgramPattern().Match(command);
        return match.Success ? Environment.ExpandEnvironmentVariables(match.Groups[1].Value) : "";
    }

    [GeneratedRegex("^\\s*\"?(.+?\\.exe)", RegexOptions.IgnoreCase)] private static partial Regex ProgramPattern();

    static string CompanyOf(string path)
    {
        try { return path.Length > 0 ? FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim() ?? "" : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    /// <summary>Runs in the helper with administrator rights. Checks the rules again, because anyone could start the helper.</summary>
    internal static int Apply(string name, ServiceMode mode)
    {
        if (!SafeName().IsMatch(name)) return 87;
        var item = Read($" WHERE Name='{name.Replace(@"\", @"\\").Replace("'", @"\'")}'").SingleOrDefault();
        if (item is null) return 1060; // no such service
        if (item.Fixed is not null) return 5;

        using var service = new ManagementObject($"Win32_Service.Name='{item.Name}'");
        uint Call(string method, params object[] with) => Convert.ToUInt32(service.InvokeMethod(method, with));
        if (Call("ChangeStartMode", mode.ToString()) is not 0 and var problem) return (int)problem;
        if (mode == ServiceMode.Automatic) return item.Running ? 0 : (int)Call("StartService") is 0 or 10 ? 0 : 1001;
        return !item.Running || (int)Call("StopService") is 0 or 6 ? 0 : 1002;
    }

    [GeneratedRegex(@"^[\w .$()\-{}&]+$")] private static partial Regex SafeName();

    public static string Explain(int code) => code switch
    {
        0 => "", 1001 => "The setting is saved, but the service did not start now. It will try again when the PC restarts.",
        1002 => "The setting is saved, but the service is still running, usually because another one needs it. It stops when the PC restarts.",
        5 or 2 => "Windows did not allow this service to be changed.",
        _ => $"Windows could not change this service (code {code})."
    };
}
