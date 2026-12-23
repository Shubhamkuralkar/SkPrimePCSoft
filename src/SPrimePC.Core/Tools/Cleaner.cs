namespace SPrimePC.Core.Tools;

/// <param name="MinAge">Files changed more recently than this are left alone, because a program may be using them.</param>
public sealed record CleanCategory(string Name, string Description, string[] Folders, TimeSpan MinAge, string Pattern = "*", bool SelectedByDefault = true)
{
    public bool IsRecycleBin => Folders.Length == 0;
}

public sealed record CleanScan(CleanCategory Category, long Size, long Count);

public static class Cleaner
{
    static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
    };

    public static List<CleanCategory> Categories()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var day = TimeSpan.FromDays(1);
        return
        [
            new("Temporary files", "Leftovers from programs, older than 1 day", [Path.Combine(local, "Temp")], day),
            new("Windows temporary files", "Older than 1 day, where Windows allows it", [Path.Combine(windows, "Temp")], day),
            new("Browser cache", "Chrome and Edge page cache. Passwords, history and logins stay", BrowserCaches(local), TimeSpan.Zero),
            new("Crash reports", "Error dumps saved when programs crash",
                [Path.Combine(local, "CrashDumps"), Path.Combine(local, @"Microsoft\Windows\WER")], TimeSpan.Zero),
            new("Thumbnail cache", "Windows rebuilds it when needed", [Path.Combine(local, @"Microsoft\Windows\Explorer")], TimeSpan.Zero, "thumbcache_*.db"),
            new("Recycle Bin", "Files in here can't be recovered afterwards", [], TimeSpan.Zero, SelectedByDefault: false)
        ];
    }

    static string[] BrowserCaches(string local)
    {
        string[] roots = [Path.Combine(local, @"Google\Chrome\User Data"), Path.Combine(local, @"Microsoft\Edge\User Data")];
        return [.. roots.Where(Directory.Exists).SelectMany(r => Directory.GetDirectories(r))
            .Where(p => Path.GetFileName(p) == "Default" || Path.GetFileName(p).StartsWith("Profile "))
            .SelectMany(p => new[] { Path.Combine(p, "Cache"), Path.Combine(p, "Code Cache"), Path.Combine(p, "GPUCache") })];
    }

    static IEnumerable<FileInfo> Files(CleanCategory category)
    {
        var newest = DateTime.UtcNow - category.MinAge;
        return category.Folders.Where(Directory.Exists)
            .SelectMany(f => new DirectoryInfo(f).EnumerateFiles(category.Pattern, Options))
            .Where(f => f.LastWriteTimeUtc <= newest && f.CreationTimeUtc <= newest);
    }

    public static CleanScan Scan(CleanCategory category, CancellationToken ct = default)
    {
        if (category.IsRecycleBin) { var bin = Deleter.RecycleBinInfo(); return new(category, bin.Size, bin.Count); }
        long size = 0, count = 0;
        foreach (var file in Files(category)) { ct.ThrowIfCancellationRequested(); size += file.Length; count++; }
        return new(category, size, count);
    }

    /// <summary>Permanently deletes the category's files. Files in use are skipped. Returns bytes freed.</summary>
    public static long Clean(CleanCategory category, CancellationToken ct = default)
    {
        if (category.IsRecycleBin)
        {
            var before = Deleter.RecycleBinInfo().Size;
            Deleter.EmptyRecycleBin();
            return before - Deleter.RecycleBinInfo().Size;
        }
        long freed = 0;
        foreach (var file in Files(category))
        {
            ct.ThrowIfCancellationRequested();
            try { var size = file.Length; file.Delete(); freed += size; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use */ }
        }
        return freed;
    }
}
