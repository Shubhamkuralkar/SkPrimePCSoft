using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SPrimePC.Core.Tools;

/// <param name="Blocked">Why it can't be removed from here, or null.</param>
/// <param name="Caution">Something to know before removing it, or null.</param>
public sealed record InstalledApp(string Name, string Publisher, long Size, string? Folder, string Command, DateTime? Installed, DateTime? LastUsed,
    RegistryHive Hive, RegistryView View, string Key, string? Blocked, string? Caution)
{
    public bool StillInstalled
    {
        get { using var root = RegistryKey.OpenBaseKey(Hive, View); using var key = root.OpenSubKey(Uninstaller.Path + "\\" + Key); return key is not null; }
    }
}

public sealed record Leftover(string Path, long Size);

public static partial class Uninstaller
{
    internal const string Path = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> List()
    {
        var used = LastUsed();
        var apps = new List<InstalledApp>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Registry64) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(Path);
            foreach (var id in list?.GetSubKeyNames() ?? [])
            {
                using var key = list!.OpenSubKey(id);
                string Text(string value) => key?.GetValue(value)?.ToString()?.Trim() ?? "";
                var name = Text("DisplayName");
                var command = Text("UninstallString");
                // The same things Windows itself leaves out of its list: parts of other programs, and updates.
                if (name.Length == 0 || command.Length == 0 || key?.GetValue("SystemComponent") is 1 || Text("ParentKeyName").Length > 0) continue;
                var publisher = Text("Publisher");
                var folder = FolderOf(Text("InstallLocation"), Text("DisplayIcon"));
                var size = key?.GetValue("EstimatedSize") is int kb ? (long)(uint)kb * 1024 : 0;
                DateTime? installed = DateTime.TryParseExact(Text("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
                var last = folder is null ? null : used.Where(u => SafePaths.IsUnder(u.Path, folder)).Select(u => (DateTime?)u.Time).Max();
                apps.Add(new(name, publisher, size, folder, command, installed, last, hive, view, id, key?.GetValue("NoRemove") is 1 ? "Can't be removed" : WhyBlocked(name, publisher, folder), CautionFor(name)));
            }
        }
        return [.. apps.DistinctBy(a => (a.Name, a.Command)).OrderByDescending(a => a.Size)];
    }

    static string? FolderOf(string location, string icon)
    {
        foreach (var candidate in new[] { location.Trim('"'), IconFolder(icon) })
        {
            if (candidate.Length < 4 || !System.IO.Path.IsPathFullyQualified(candidate) || !Directory.Exists(candidate)) continue;
            var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(candidate));
            // "C:\Program Files" itself is not one program's folder.
            if (System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(full) ?? "") is null) continue;
            if (SafePaths.IsUnder(full, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) continue;
            return full;
        }
        return null;

        static string IconFolder(string icon)
        {
            var file = icon.Split(',')[0].Trim('"', ' ');
            return System.IO.Path.IsPathFullyQualified(file) ? System.IO.Path.GetDirectoryName(file) ?? "" : "";
        }
    }

    static string? WhyBlocked(string name, string publisher, string? folder) =>
        name.StartsWith("SPrimePC", StringComparison.OrdinalIgnoreCase) ? "This app"
        : AppUsage.IsSecurity(publisher, $"{name}|{folder}") ? "Security software" : null;

    static string? CautionFor(string name)
    {
        string[] shared = ["Redistributable", "Runtime", ".NET", "WebView2", "Framework", "SDK", "Driver", "Chipset", "Firmware"];
        return shared.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase)) ? "Other apps or parts of this PC may need it" : null;
    }

    /// <summary>Opens the program's own uninstaller, exactly as Windows Settings would.</summary>
    public static Process? Start(InstalledApp app)
    {
        if (app.Blocked is not null) throw new InvalidOperationException($"{app.Name} can't be removed here: {app.Blocked}.");
        var (file, arguments) = Split(app.Command);
        return Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true });
    }

    public static (string File, string Arguments) Split(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        string file, rest;
        if (command.StartsWith('"') && command.IndexOf('"', 1) is > 0 and var quote) (file, rest) = (command[1..quote], command[(quote + 1)..]);
        else
        {
            // Unquoted paths may contain spaces, so cut after ".exe" and not at the first space.
            var exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            var cut = exe > 0 ? exe + 4 : command.IndexOf(' ') is > 0 and var space ? space : command.Length;
            (file, rest) = (command[..cut], command[cut..]);
        }
        rest = rest.Trim();
        // Windows Installer entries often say /I, which opens "repair" instead of removing.
        if (System.IO.Path.GetFileNameWithoutExtension(file).Equals("msiexec", StringComparison.OrdinalIgnoreCase)) rest = MsiInstall().Replace(rest, "/X{");
        return (file, rest);
    }

    [GeneratedRegex(@"/I\s*\{", RegexOptions.IgnoreCase)] private static partial Regex MsiInstall();
    [GeneratedRegex(@"\(.*?\)|\b(version|x64|x86|64-bit|32-bit)\b|\bv?\d+(\.\d+)*\b", RegexOptions.IgnoreCase)] private static partial Regex Noise();

    /// <summary>"Notepad++ (64-bit x64) 8.6" and "notepad++" compare as equal.</summary>
    static string Plain(string name) => new([.. Noise().Replace(name, "").ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    static readonly HashSet<string> Shared = ["microsoft", "google", "windows", "packages", "programs", "temp", "adobe", "intel", "common", "data", "cache", "local", "mozilla", "apple", "python", "java", "nvidia"];

    static string[] DataRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return [Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), local, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(local)!, "LocalLow")];
    }

    /// <summary>
    /// Settings folders a removed program left in your profile. Only exact name matches count,
    /// because guessing here could delete another program's data.
    /// </summary>
    public static List<Leftover> FindLeftovers(InstalledApp removed, IReadOnlyList<InstalledApp> remaining, string[]? roots = null)
    {
        var name = Plain(removed.Name);
        if (name.Length < 4 || Shared.Contains(name) || remaining.Any(a => Plain(a.Name) == name)) return [];
        var publisher = Plain(removed.Publisher);
        var found = new List<string>();
        foreach (var root in (roots ?? DataRoots()).Where(Directory.Exists))
            foreach (var folder in Folders(root))
            {
                var plain = Plain(System.IO.Path.GetFileName(folder));
                if (plain == name) found.Add(folder);
                else if (plain.Length > 3 && publisher.StartsWith(plain)) found.AddRange(Folders(folder).Where(f => Plain(System.IO.Path.GetFileName(f)) == name));
            }
        return [.. found.Where(f => !SafePaths.IsProtected(f) && !remaining.Any(a => a.Folder is not null && (SafePaths.IsUnder(a.Folder, f) || SafePaths.IsUnder(f, a.Folder))))
            .Select(f => new Leftover(f, FolderSizes.Scan(f).Root.Size))];
    }

    static IEnumerable<string> Folders(string path)
    {
        try { return Directory.GetDirectories(path, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The program file behind each short name Windows uses in the Start menu.</summary>
    static Dictionary<string, string> StartMenuNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (var item in shell.Namespace("shell:AppsFolder").Items())
                if (item.ExtendedProperty("System.Link.TargetParsingPath") is string { Length: > 0 } target) names[(string)item.Path] = target;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentNullException) { /* dates then show as not known */ }
        return names;
    }

    /// <summary>When Windows last saw each program being opened from the Start menu, desktop or taskbar.</summary>
    static List<(string Path, DateTime Time)> LastUsed()
    {
        var list = new List<(string, DateTime)>();
        var shortNames = StartMenuNames();
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count");
        foreach (var coded in key?.GetValueNames() ?? [])
        {
            if (key!.GetValue(coded) is not byte[] { Length: >= 68 } data) continue;
            var ticks = BitConverter.ToInt64(data, 60);
            if (ticks <= 0) continue;
            // Windows stores these names with each letter shifted by 13.
            var path = new string([.. coded.Select(c => char.IsAsciiLetterLower(c) ? (char)((c - 'a' + 13) % 26 + 'a') : char.IsAsciiLetterUpper(c) ? (char)((c - 'A' + 13) % 26 + 'A') : c)])
                .Replace("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)
                .Replace("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), StringComparison.OrdinalIgnoreCase);
            // Apps opened from the taskbar are often recorded under a short name such as "MSEdge".
            path = shortNames.GetValueOrDefault(path, path);
            if (System.IO.Path.IsPathFullyQualified(path)) list.Add((path, DateTime.FromFileTime(ticks)));
        }
        return list;
    }
}
