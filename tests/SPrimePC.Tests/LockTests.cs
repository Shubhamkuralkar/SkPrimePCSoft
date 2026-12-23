using System.Security.Cryptography;
using SPrimePC.Core.Security;
using SPrimePC.Core.Tools;
namespace SPrimePC.Tests;

public sealed class LockTests : IDisposable
{
    readonly TempFolder _temp = new();
    readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    readonly string _recoveryKey = RecoveryKey.Generate();
    readonly WrappedKey _recovery;
    public LockTests() => _recovery = KeyWrap.Wrap(_key, RecoveryKey.Normalize(_recoveryKey), 1000);
    public void Dispose() => _temp.Dispose();

    string MakeFolder()
    {
        _temp.Write(@"Secret\small.txt", "hello"u8.ToArray());
        _temp.Write(@"Secret\empty.bin", 0);
        _temp.Write(@"Secret\deep\नमस्ते.dat", 3_000_001);
        _temp.Write(@"Secret\exact.bin", 1 << 20, 5);
        Directory.CreateDirectory(_temp.At("Secret", "empty folder"));
        File.SetLastWriteTimeUtc(_temp.At("Secret", "small.txt"), new DateTime(2020, 5, 5, 5, 5, 5, DateTimeKind.Utc));
        File.SetAttributes(_temp.At("Secret", "exact.bin"), FileAttributes.ReadOnly | FileAttributes.Hidden);
        return _temp.At("Secret");
    }

    static Dictionary<string, string> Snapshot(string folder) => new DirectoryInfo(folder)
        .EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .ToDictionary(i => Path.GetRelativePath(folder, i.FullName), i => i is FileInfo f
            ? $"{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName)))} {f.LastWriteTimeUtc.Ticks} {f.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden)}" : "folder");

    [Fact] public void Folder_comes_back_identical()
    {
        var folder = MakeFolder();
        var before = Snapshot(folder);
        var container = folder + ".splock";
        Assert.Null(Container.Lock(folder, container, _key, _recovery));
        Assert.False(Directory.Exists(folder));
        Assert.Equal([container], Directory.GetFileSystemEntries(_temp.Path));
        Assert.Equal(folder, Container.Unlock(container, folder, _key));
        Assert.Equal(before, Snapshot(folder));
        Assert.Equal([folder], Directory.GetFileSystemEntries(_temp.Path));
    }

    [Fact] public void Single_file_comes_back_identical()
    {
        var file = _temp.Write("one.bin", 2_500_000);
        File.SetAttributes(file, FileAttributes.Normal); // no archive flag: renaming sets it
        var before = File.ReadAllBytes(file);
        Container.Lock(file, file + ".splock", _key, _recovery);
        Assert.False(File.Exists(file));
        Container.Unlock(file + ".splock", file, _key);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact] public void Nothing_readable_is_left_in_the_container()
    {
        _temp.Write(@"S\findme-name.txt", "findme-content"u8.ToArray());
        Container.Lock(_temp.At("S"), _temp.At("S.splock"), _key, _recovery);
        Assert.DoesNotContain("findme", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(_temp.At("S.splock"))));
    }

    [Theory] [InlineData(0.5)] [InlineData(0.999)]
    public void Damaged_container_is_refused_and_kept(double where)
    {
        var folder = MakeFolder();
        var container = folder + ".splock";
        Container.Lock(folder, container, _key, _recovery);
        var bytes = File.ReadAllBytes(container);
        bytes[(int)(bytes.Length * where)] ^= 1;
        File.WriteAllBytes(container, bytes);
        Assert.Throws<InvalidDataException>(() => Container.Unlock(container, folder, _key));
        Assert.Equal([container], Directory.GetFileSystemEntries(_temp.Path));
    }

    [Fact] public void Truncated_container_is_refused()
    {
        var folder = MakeFolder();
        Container.Lock(folder, folder + ".splock", _key, _recovery);
        using (var f = File.OpenWrite(folder + ".splock")) f.SetLength(f.Length - 40);
        Assert.Throws<InvalidDataException>(() => Container.Unlock(folder + ".splock", folder, _key));
    }

    [Fact] public void Open_file_stops_the_lock_and_changes_nothing()
    {
        var folder = MakeFolder();
        var before = Snapshot(folder);
        using (File.Open(Path.Combine(folder, "small.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => Container.Lock(folder, folder + ".splock", _key, _recovery));
        Assert.Equal([folder], Directory.GetFileSystemEntries(_temp.Path));
        Assert.Equal(before, Snapshot(folder));
    }

    [Fact] public void Cancel_changes_nothing()
    {
        var folder = MakeFolder();
        var before = Snapshot(folder);
        using var cts = new CancellationTokenSource();
        var progress = new Direct(p => { if (p.Text.StartsWith("Checking")) cts.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => Container.Lock(folder, folder + ".splock", _key, _recovery, progress, cts.Token));
        Assert.Equal([folder], Directory.GetFileSystemEntries(_temp.Path));
        Assert.Equal(before, Snapshot(folder));
    }
    sealed class Direct(Action<Progress> a) : IProgress<Progress> { public void Report(Progress p) => a(p); }

    [Fact] public void Existing_folder_is_never_overwritten_on_unlock()
    {
        var folder = MakeFolder();
        Container.Lock(folder, folder + ".splock", _key, _recovery);
        _temp.Write(@"Secret\new.txt", 10);
        var restored = Container.Unlock(folder + ".splock", folder, _key);
        Assert.Equal(folder + " (restored)", restored);
        Assert.True(File.Exists(Path.Combine(folder, "new.txt")));
    }

    [Fact] public void Wrong_key_is_refused_but_recovery_key_opens_it_anywhere()
    {
        var folder = MakeFolder();
        var container = folder + ".splock";
        Container.Lock(folder, container, _key, _recovery);
        var other = RandomNumberGenerator.GetBytes(32);
        Assert.False(Container.BelongsTo(container, other));
        Assert.Throws<UnauthorizedAccessException>(() => Container.Unlock(container, folder, other));
        Assert.Null(Container.KeyFromRecovery(container, RecoveryKey.Generate()));
        Assert.Equal(_key, Container.KeyFromRecovery(container, _recoveryKey));
    }

    [Fact] public void Folder_with_a_link_is_refused()
    {
        var folder = MakeFolder();
        var outside = _temp.Write(@"Outside\keep.txt", 10);
        var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{Path.Combine(folder, "link")}\" \"{Path.GetDirectoryName(outside)}\"") { CreateNoWindow = true })!;
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
        Assert.Throws<IOException>(() => Container.Lock(folder, folder + ".splock", _key, _recovery));
        Assert.True(File.Exists(outside));
        Directory.Delete(Path.Combine(folder, "link"));
    }

    [Fact] public void Quick_lock_blocks_folder_and_restores_exact_permissions()
    {
        // Under the user profile's temp folder, which the app itself refuses, so the ACL layer is tested directly.
        var folder = MakeFolder();
        string Acl() => new DirectoryInfo(folder).GetAccessControl(System.Security.AccessControl.AccessControlSections.Access)
            .GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access)
            .Replace("D:AI(", "D:("); // bookkeeping flag Windows sets on any edit; it grants or denies nothing
        var before = Acl();
        QuickAcl.Set(folder, true);
        try { Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(folder)); }
        finally { QuickAcl.Set(folder, false); }
        Assert.Equal(before, Acl());
        Assert.Equal(3, Directory.GetFiles(folder).Length);
    }

    [Fact] public void Quick_lock_blocks_a_file()
    {
        var file = _temp.Write("a.txt", 10);
        QuickAcl.Set(file, true);
        try { Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllBytes(file)); }
        finally { QuickAcl.Set(file, false); }
        Assert.Equal(10, File.ReadAllBytes(file).Length);
    }

    [Fact] public void Important_places_cannot_be_locked()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var path in new[] { @"C:\", @"C:\Windows", @"C:\Windows\System32", @"C:\Program Files", @"C:\Users", profile,
                     Path.Combine(profile, "AppData"), Path.Combine(profile, "Desktop"), AppContext.BaseDirectory, @"C:\does-not-exist" })
            Assert.True(SafePaths.WhyNotLockable(path) is not null, path);
        Assert.NotNull(SafePaths.WhyNotLockableDrive(new DriveInfo("C")));
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network)) Assert.NotNull(SafePaths.WhyNotLockableDrive(d));
    }
}
