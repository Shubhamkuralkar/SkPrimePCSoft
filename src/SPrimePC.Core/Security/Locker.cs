using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using SPrimePC.Core.Tools;

namespace SPrimePC.Core.Security;

public enum LockKind { Quick, Encrypted, Drive }

public sealed record LockItem(Guid Id, LockKind Kind, string Path, bool IsFolder, DateTime LockedUtc, string? ContainerPath = null)
{
    public string KindText => Kind switch { LockKind.Encrypted => "Encrypted", LockKind.Drive => "Drive lock", _ => "Quick lock" };
    public string Where => ContainerPath ?? Path;
}

/// <summary>Locks and unlocks files, folders and drives, and remembers what is locked.</summary>
public sealed class Locker
{
    readonly string _storePath;
    readonly List<LockItem> _items;

    public Locker(string storePath)
    {
        _storePath = storePath;
        _items = JsonStore.Load<List<LockItem>>(storePath) ?? [];
    }

    public static string DefaultPath => System.IO.Path.Combine(AppPaths.Data, "locks.json");
    public IReadOnlyList<LockItem> Items => _items;

    public LockItem QuickLock(string path)
    {
        path = Check(path);
        var item = new LockItem(Guid.NewGuid(), LockKind.Quick, path, Directory.Exists(path), DateTime.UtcNow);
        Add(item); // recorded first, so an interruption can never leave an unknown lock
        try { QuickAcl.Set(path, true); }
        catch (Exception e)
        {
            Remove(item);
            if (e is UnauthorizedAccessException)
                throw new UnauthorizedAccessException("Windows did not allow this. You need to be the owner of the file or folder.", e);
            throw;
        }
        return item;
    }

    /// <summary>Encrypts the path. <paramref name="leftover"/> is set when some originals could not be deleted.</summary>
    public LockItem Encrypt(string path, byte[] masterKey, WrappedKey recovery, out string? leftover,
        IProgress<Progress>? progress = null, CancellationToken ct = default)
    {
        path = Check(path);
        var item = new LockItem(Guid.NewGuid(), LockKind.Encrypted, path, Directory.Exists(path), DateTime.UtcNow, path + Container.Extension);
        leftover = Container.Lock(path, item.ContainerPath!, masterKey, recovery, progress, ct);
        Add(item);
        return item;
    }

    public LockItem LockDrive(string drive)
    {
        var info = new DriveInfo(drive);
        if (SafePaths.WhyNotLockableDrive(info) is { } reason) throw new InvalidOperationException(reason);
        var item = new LockItem(Guid.NewGuid(), LockKind.Drive, info.Name, true, DateTime.UtcNow);
        if (_items.Any(i => i.Kind == LockKind.Drive && i.Path == info.Name)) throw new InvalidOperationException("This drive is already locked.");
        Add(item);
        try { DriveAcl.RunElevated(info.Name, true); }
        catch { Remove(item); throw; }
        return item;
    }

    /// <summary>Returns the path that is accessible again.</summary>
    public string Unlock(LockItem item, byte[] masterKey, IProgress<Progress>? progress = null, CancellationToken ct = default)
    {
        var result = item.Path;
        switch (item.Kind)
        {
            case LockKind.Quick: if (System.IO.Path.Exists(item.Path)) QuickAcl.Set(item.Path, false); break;
            case LockKind.Drive: DriveAcl.RunElevated(item.Path, false); break;
            case LockKind.Encrypted:
                if (!File.Exists(item.ContainerPath))
                    throw new FileNotFoundException("The locked file was moved or deleted. Find it, then use \"Open a .splock file\".", item.ContainerPath);
                result = Container.Unlock(item.ContainerPath, item.Path, masterKey, progress, ct);
                break;
        }
        Remove(item);
        return result;
    }

    /// <summary>Removes a list entry without touching any file. Only for entries whose files are gone.</summary>
    public void Forget(LockItem item) => Remove(item);

    public void ForgetContainer(string container)
    {
        if (_items.Find(i => string.Equals(i.ContainerPath, container, StringComparison.OrdinalIgnoreCase)) is { } item) Remove(item);
    }

    string Check(string path)
    {
        if (SafePaths.WhyNotLockable(path) is { } reason) throw new InvalidOperationException(reason);
        path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
        if (path.EndsWith(Container.Extension, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("This is already locked.");
        if (_items.Any(i => SafePaths.IsUnder(i.Where, path) || SafePaths.IsUnder(path, i.Where)))
            throw new InvalidOperationException("This is already locked, or it contains something that is locked. Unlock that first.");
        return path;
    }

    void Add(LockItem item) { _items.Add(item); Save(); }
    void Remove(LockItem item) { _items.Remove(item); Save(); }
    void Save() => JsonStore.Save(_storePath, _items);
}

/// <summary>Blocks access with a Windows permission rule. Instant and fully reversible, but not encryption.</summary>
public static class QuickAcl
{
    static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);

    const FileSystemRights FolderRights = FileSystemRights.ListDirectory | FileSystemRights.Traverse | FileSystemRights.CreateFiles |
        FileSystemRights.CreateDirectories | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.Delete;
    const FileSystemRights FileRights = FileSystemRights.ReadData | FileSystemRights.WriteData | FileSystemRights.AppendData |
        FileSystemRights.ExecuteFile | FileSystemRights.Delete;

    public static void Set(string path, bool locked)
    {
        // Only our own rule is added or removed. Every other permission stays exactly as it was.
        if (Directory.Exists(path)) Apply(new DirectoryInfo(path), Everyone, FolderRights, locked);
        else
        {
            var info = new FileInfo(path);
            var acl = info.GetAccessControl(AccessControlSections.Access);
            var rule = new FileSystemAccessRule(Everyone, FileRights, AccessControlType.Deny);
            if (locked) acl.AddAccessRule(rule); else acl.RemoveAccessRule(rule);
            info.SetAccessControl(acl);
        }
    }

    internal static void Apply(DirectoryInfo info, SecurityIdentifier who, FileSystemRights rights, bool locked)
    {
        var acl = info.GetAccessControl(AccessControlSections.Access);
        var rule = new FileSystemAccessRule(who, rights, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
        if (locked) acl.AddAccessRule(rule); else acl.RemoveAccessRule(rule);
        info.SetAccessControl(acl);
    }
}

/// <summary>Drive roots belong to Windows, so the change runs in a second copy of the app with admin rights.</summary>
public static class DriveAcl
{
    public const string Argument = "--drive-acl";

    public static void RunElevated(string drive, bool locked)
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true, Verb = "runas",
            Arguments = $"{Argument} {(locked ? "lock" : "unlock")} {drive[0]} {sid}"
        };
        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException("Windows could not change this drive's permissions.");
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Administrator permission was not given. Nothing was changed.", e);
        }
    }

    /// <summary>Entry point of the elevated copy. Returns the process exit code.</summary>
    public static int Run(string[] args)
    {
        try
        {
            if (args.Length != 4 || args[2].Length != 1 || !char.IsAsciiLetter(args[2][0])) return 2;
            var drive = new DriveInfo(args[2]);
            var locked = args[1] == "lock";
            if (locked && SafePaths.WhyNotLockableDrive(drive) is not null) return 3;
            QuickAcl.Apply(new DirectoryInfo(drive.Name), new SecurityIdentifier(args[3]),
                FileSystemRights.ListDirectory | FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories, locked);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return 1; }
    }
}
