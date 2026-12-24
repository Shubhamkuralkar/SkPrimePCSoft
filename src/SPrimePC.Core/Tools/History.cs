using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SPrimePC.Core.Tools;

public enum HistoryKind { Recent, Typed, Searches, Run, OpenSave, Clipboard }

public sealed record HistoryItem(HistoryKind Kind, string Name, string Description, bool SelectedByDefault);

/// <summary>Clears the lists Windows keeps about what you opened. The files themselves are never touched.</summary>
public static class History
{
    const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";

    public static readonly HistoryItem[] Items =
    [
        new(HistoryKind.Recent, "Recent files and folders", "The Recent list in File Explorer, Start and taskbar right-click menus. Pinned items and Favorites stay.", true),
        new(HistoryKind.Typed, "Typed folder addresses", "Suggestions in the File Explorer address bar.", true),
        new(HistoryKind.Searches, "File Explorer searches", "Words you typed in the search box.", true),
        new(HistoryKind.Run, "Run box", "Commands you typed after pressing Windows + R.", true),
        new(HistoryKind.OpenSave, "Open and Save windows", "File names and folders that programs suggest when you open or save.", true),
        new(HistoryKind.Clipboard, "Copied items", "What you see after pressing Windows + V. Pinned items stay.", false),
    ];

    static string[] Keys(HistoryKind kind) => kind switch
    {
        HistoryKind.Typed => [Explorer + @"\TypedPaths"],
        HistoryKind.Searches => [Explorer + @"\WordWheelQuery"],
        HistoryKind.Run => [Explorer + @"\RunMRU"],
        HistoryKind.OpenSave => [Explorer + @"\ComDlg32\OpenSavePidlMRU", Explorer + @"\ComDlg32\LastVisitedPidlMRU"],
        _ => []
    };

    /// <summary>How many entries there are, or null when Windows doesn't say.</summary>
    public static int? Count(HistoryKind kind, RegistryKey? user = null) => kind switch
    {
        HistoryKind.Recent => RecentLinks(),
        HistoryKind.Clipboard => null,
        _ => Keys(kind).Sum(k => CountValues(user ?? Registry.CurrentUser, k))
    };

    static int RecentLinks()
    {
        try { return Directory.GetFiles(Environment.GetFolderPath(Environment.SpecialFolder.Recent), "*.lnk").Length; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    static int CountValues(RegistryKey root, string path)
    {
        using var key = root.OpenSubKey(path);
        if (key is null) return 0;
        // MRUList and MRUListEx only hold the order of the others.
        return key.GetValueNames().Count(n => n.Length > 0 && !n.StartsWith("MRUList", StringComparison.OrdinalIgnoreCase)) + key.GetSubKeyNames().Sum(s => CountValues(root, path + "\\" + s));
    }

    /// <returns>False when Windows refused or some entries are still there.</returns>
    public static bool Clear(HistoryKind kind, RegistryKey? user = null)
    {
        if (kind == HistoryKind.Clipboard) return Windows.ApplicationModel.DataTransfer.Clipboard.ClearHistory();
        if (kind == HistoryKind.Recent)
        {
            // The documented way to clear this list. Deleting its files by hand would also lose pinned items.
            SHAddToRecentDocs(0, IntPtr.Zero);
            for (var i = 0; i < 20 && RecentLinks() > 0; i++) Thread.Sleep(150);
            return RecentLinks() == 0;
        }
        var root = user ?? Registry.CurrentUser;
        foreach (var path in Keys(kind))
        {
            root.DeleteSubKeyTree(path, false);
            root.CreateSubKey(path).Dispose();
        }
        return Count(kind, root) == 0;
    }

    /// <summary>The Windows setting behind "Show recently opened items in Start, Jump Lists and File Explorer".</summary>
    public static bool KeepsRecent
    {
        get => Read(Explorer + @"\Advanced", "Start_TrackDocs");
        set => Registry.SetValue(@"HKEY_CURRENT_USER\" + Explorer + @"\Advanced", "Start_TrackDocs", value ? 1 : 0);
    }

    /// <summary>Online files from Office.com in File Explorer. They come from the account, so clearing this PC doesn't remove them.</summary>
    public static bool ShowsOnlineFiles
    {
        get => Read(Explorer, "ShowCloudFilesInQuickAccess");
        set => Registry.SetValue(@"HKEY_CURRENT_USER\" + Explorer, "ShowCloudFilesInQuickAccess", value ? 1 : 0);
    }

    static bool Read(string path, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue(name) is not 0; // missing means on
    }

    [DllImport("shell32")] static extern void SHAddToRecentDocs(uint flags, IntPtr nothing);
}
