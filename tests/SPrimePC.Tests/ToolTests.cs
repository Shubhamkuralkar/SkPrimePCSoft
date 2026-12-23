using SPrimePC.Core.Tools;
namespace SPrimePC.Tests;

public sealed class ToolTests : IDisposable
{
    readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact] public void Big_files_are_sorted_and_limited()
    {
        _temp.Write("a.bin", 5000); _temp.Write(@"x\b.mp4", 9000); _temp.Write("c.txt", 100); _temp.Write("d.zip", 7000);
        Assert.Equal(["b.mp4", "d.zip", "a.bin"], DiskScanner.BigFiles(_temp.Path, 1000).Select(f => f.Name));
        Assert.Equal(["b.mp4", "d.zip"], DiskScanner.BigFiles(_temp.Path, 1000, 2).Select(f => f.Name));
        Assert.Equal(FileType.Video, DiskScanner.TypeOf("B.MP4"));
    }

    [Fact] public void Duplicates_need_identical_content()
    {
        _temp.Write("1.bin", 200_000, 7); _temp.Write(@"in\2.bin", 200_000, 7);
        var almost = File.ReadAllBytes(_temp.At("1.bin")); almost[^1] ^= 1; // same size and same start
        _temp.Write("3.bin", almost);
        var group = Assert.Single(DuplicateFinder.Find(_temp.Path, 1));
        Assert.Equal(["1.bin", "2.bin"], group.Files.Select(f => f.Name).Order());
    }

    [Fact] public void One_copy_always_survives()
    {
        var a = _temp.Write("1.bin", 5000, 7); var b = _temp.Write("2.bin", 5000, 7);
        var groups = DuplicateFinder.Find(_temp.Path, 1);
        Assert.Empty(DuplicateFinder.SafeToDelete(groups, new HashSet<string> { a, b }));
        Assert.Equal([a], DuplicateFinder.SafeToDelete(groups, new HashSet<string> { a }));
        File.WriteAllText(b, "the copy to keep has changed");
        Assert.Empty(DuplicateFinder.SafeToDelete(groups, new HashSet<string> { a }));
    }

    [Fact] public void Delete_refuses_windows_files()
    {
        var mine = _temp.Write("mine.bin", 10);
        var hosts = @"C:\Windows\System32\drivers\etc\hosts";
        var result = Deleter.Delete([mine, hosts], toRecycleBin: false);
        Assert.Equal([mine], result.Deleted);
        Assert.Equal([hosts], result.Failed);
        Assert.True(File.Exists(hosts));
    }

    [Fact] public void Cleaner_leaves_new_files_and_links_alone()
    {
        var old = _temp.Write(@"T\old.tmp", 100); var fresh = _temp.Write(@"T\new.tmp", 100);
        File.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-3)); File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
        var category = new CleanCategory("t", "", [_temp.At("T")], TimeSpan.FromDays(1));
        Assert.Equal(1, Cleaner.Scan(category).Count);
        Assert.Equal(100, Cleaner.Clean(category));
        Assert.False(File.Exists(old)); Assert.True(File.Exists(fresh));
    }

    [Fact] public void Backup_copies_changes_and_never_deletes()
    {
        _temp.Write(@"src\a.txt", 10); _temp.Write(@"src\sub\b.txt", 20);
        Directory.CreateDirectory(_temp.At("dst"));
        var job = new BackupJob { Source = _temp.At("src"), Destination = _temp.At("dst") };
        Assert.Equal(2, Backup.Run(job).Copied);
        Assert.Equal(0, Backup.Run(job).Copied);
        _temp.Write(@"src\a.txt", 11); File.Delete(_temp.At("src", "sub", "b.txt"));
        Assert.Equal(1, Backup.Run(job).Copied);
        Assert.True(File.Exists(_temp.At("dst", "src", "sub", "b.txt")));
        Assert.Equal(11, new FileInfo(_temp.At("dst", "src", "a.txt")).Length);
        Assert.NotNull(Backup.WhyInvalid(_temp.At("src"), _temp.At("src", "sub")));
    }

    [Fact] public void Monitor_reads_sane_values()
    {
        var monitor = new SystemMonitor(); monitor.Read(); Thread.Sleep(300);
        var s = monitor.Read();
        Assert.InRange(s.Cpu, 0, 1); Assert.InRange(s.Ram, 0.01, 1); Assert.True(s.RamTotal > 1L << 30);
        Assert.NotEmpty(SystemMonitor.TopProcesses(5));
        Assert.All(StartupManager.List(), i => Assert.NotEmpty(i.Name));
    }
}
