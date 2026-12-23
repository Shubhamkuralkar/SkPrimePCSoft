using System.Security.Cryptography;
using SPrimePC.Core.Security;
namespace SPrimePC.Tests;

/// <summary>Runs the full locker in a throwaway folder next to the solution, because the user's temp folder is off limits to it.</summary>
public sealed class LockerTests : IDisposable
{
    readonly string _root;
    readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    readonly WrappedKey _recovery;
    string Store => Path.Combine(_root, "locks.json");

    public LockerTests()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "SPrimePC.sln"))) folder = folder.Parent!;
        _root = Path.Combine(folder.FullName, ".test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(_root, "Private", "inner"));
        File.WriteAllText(Path.Combine(_root, "Private", "note.txt"), "secret");
        _recovery = KeyWrap.Wrap(_key, "X", 1000);
    }
    public void Dispose() => Directory.Delete(_root, true);

    [Theory] [InlineData(LockKind.Quick)] [InlineData(LockKind.Encrypted)]
    public void Lock_is_remembered_after_restart_and_fully_undone(LockKind kind)
    {
        var folder = Path.Combine(_root, "Private");
        if (kind == LockKind.Quick) new Locker(Store).QuickLock(folder);
        else { new Locker(Store).Encrypt(folder, _key, _recovery, out var leftover); Assert.Null(leftover); }

        var later = new Locker(Store); // a fresh start of the app
        var item = Assert.Single(later.Items);
        try
        {
            Assert.Equal(kind, item.Kind);
            Assert.ThrowsAny<Exception>(() => Directory.GetFiles(folder));
            Assert.Throws<InvalidOperationException>(() => later.QuickLock(_root)); // contains something locked
        }
        finally { Assert.Equal(folder, later.Unlock(item, _key)); }
        Assert.Equal("secret", File.ReadAllText(Path.Combine(folder, "note.txt")));
        Assert.True(Directory.Exists(Path.Combine(folder, "inner")));
        Assert.Empty(new Locker(Store).Items);
    }
}
