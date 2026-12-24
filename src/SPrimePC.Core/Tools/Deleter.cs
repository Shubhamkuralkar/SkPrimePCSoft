using System.Runtime.InteropServices;

namespace SPrimePC.Core.Tools;

public sealed record DeleteResult(List<string> Deleted, List<string> Failed);

public static class Deleter
{
    /// <summary>Deletes files. Protected and network files are always refused, whatever the caller selected.</summary>
    public static DeleteResult Delete(IEnumerable<string> paths, bool toRecycleBin, IntPtr owner = default)
    {
        var allowed = new List<string>();
        var failed = new List<string>();
        foreach (var path in paths)
            (File.Exists(path) && SafePaths.IsLocalFixed(path) && !SafePaths.IsProtected(path) ? allowed : failed).Add(path);

        if (toRecycleBin) Recycle(allowed, owner);
        else
            foreach (var path in allowed)
                try { File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* reported below */ }

        // Trust the disk, not the API result.
        var deleted = allowed.Where(p => !File.Exists(p)).ToList();
        failed.AddRange(allowed.Except(deleted));
        return new(deleted, failed);
    }

    /// <summary>Moves leftover settings folders to the Recycle Bin. Only folders inside AppData are accepted. Returns those that remain.</summary>
    public static List<string> RecycleLeftovers(IEnumerable<string> folders, IntPtr owner = default)
    {
        var appData = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))!;
        var all = folders.ToList();
        // At least AppData\Local\Name deep, so a whole AppData area can never be passed in.
        var allowed = all.Where(f => Directory.Exists(f) && SafePaths.IsUnder(f, appData) && !SafePaths.IsProtected(f) &&
            Path.GetRelativePath(appData, f).Split('\\').Length >= 2 && (File.GetAttributes(f) & FileAttributes.ReparsePoint) == 0).ToList();
        Recycle(allowed, owner);
        return [.. all.Where(Directory.Exists)];
    }

    static void Recycle(List<string> paths, IntPtr owner)
    {
        if (paths.Count == 0) return;
        var operation = new SHFILEOPSTRUCT
        {
            hwnd = owner, wFunc = 3, pFrom = string.Join('\0', paths) + "\0\0",
            // ALLOWUNDO | NOCONFIRMATION | WANTNUKEWARNING: Windows still asks if a file is too big for the bin.
            fFlags = 0x40 | 0x10 | 0x4000
        };
        SHFileOperation(ref operation);
    }

    public static (long Size, long Count) RecycleBinInfo()
    {
        long size = 0, count = 0;
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(drive.Name, ref info) != 0) continue;
            size += info.i64Size;
            count += info.i64NumItems;
        }
        return (size, count);
    }

    public static void EmptyRecycleBin()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            SHEmptyRecycleBin(IntPtr.Zero, drive.Name, 1 | 2 | 4); // our own dialog already asked
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings; public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);
}
