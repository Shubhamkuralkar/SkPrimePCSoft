namespace SPrimePC.Core.Tools;

/// <summary>Central rules for what the app may delete or lock.</summary>
public static class SafePaths
{
    static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    static readonly string SystemRoot = Path.GetPathRoot(Environment.SystemDirectory)!;

    static readonly string[] SystemFolders = new[]
    {
        Folder(Environment.SpecialFolder.Windows), Folder(Environment.SpecialFolder.ProgramFiles),
        Folder(Environment.SpecialFolder.ProgramFilesX86), Folder(Environment.SpecialFolder.CommonApplicationData),
        Path.Combine(SystemRoot, "Recovery"), Path.Combine(SystemRoot, "Boot"), Path.Combine(SystemRoot, "EFI"),
        Path.Combine(SystemRoot, "$WinREAgent"), Path.Combine(SystemRoot, "Program Files")
    }.Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    static readonly string[] RootOnlyNames =
        ["pagefile.sys", "hiberfil.sys", "swapfile.sys", "bootmgr", "BOOTNXT", "DumpStack.log.tmp", "$Recycle.Bin", "System Volume Information"];

    public static bool IsUnder(string path, string folder)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(folder.EndsWith('\\') ? folder : folder + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsLocalFixed(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        return root is { Length: 3 } && new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable;
    }

    /// <summary>Windows, installed programs and this app's own files.</summary>
    public static bool IsProtected(string path)
    {
        var full = Path.GetFullPath(path);
        if (SystemFolders.Any(f => IsUnder(full, f))) return true;
        if (IsUnder(full, AppPaths.Data) || IsUnder(full, AppContext.BaseDirectory)) return true;
        var root = Path.GetPathRoot(full)!;
        return RootOnlyNames.Any(n => IsUnder(full, Path.Combine(root, n)));
    }

    /// <summary>Returns the reason a path can't be locked, or null when it is fine.</summary>
    public static string? WhyNotLockable(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.Exists(path)) return "That file or folder doesn't exist.";
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!IsLocalFixed(full)) return "Network drives can't be locked, because other people may be using them.";
        if (full == Path.GetPathRoot(full)) return "Use \"Lock a drive\" for a whole drive.";
        if (IsProtected(full)) return "This belongs to Windows, an installed program or SPrimePC itself.";
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return "This is a link to another place. Pick the real folder.";

        // Locking any of these, or a parent of them, would break Windows sign-in, the desktop or this app.
        string[] needed =
        [
            Folder(Environment.SpecialFolder.UserProfile), Folder(Environment.SpecialFolder.DesktopDirectory),
            Folder(Environment.SpecialFolder.ApplicationData), Folder(Environment.SpecialFolder.LocalApplicationData),
            AppPaths.Data, AppContext.BaseDirectory, .. SystemFolders
        ];
        if (needed.Any(n => n.Length > 0 && IsUnder(n, full))) return "Windows or SPrimePC needs this folder to work.";
        if (IsUnder(full, Path.Combine(Folder(Environment.SpecialFolder.UserProfile), "AppData"))) return "Programs keep their settings here.";
        return null;
    }

    /// <summary>Returns the reason a drive can't be locked, or null when it is fine.</summary>
    public static string? WhyNotLockableDrive(DriveInfo drive)
    {
        if (drive.DriveType != DriveType.Fixed) return "Only drives inside this PC can be locked.";
        if (!drive.IsReady || drive.DriveFormat != "NTFS") return "Only NTFS drives can be locked.";
        if (IsUnder(SystemRoot, drive.Name)) return "Windows is on this drive.";
        if (IsUnder(AppContext.BaseDirectory, drive.Name) || IsUnder(AppPaths.Data, drive.Name)) return "SPrimePC runs from this drive.";
        if (IsUnder(Folder(Environment.SpecialFolder.UserProfile), drive.Name)) return "Your Windows profile is on this drive.";
        return null;
    }
}
