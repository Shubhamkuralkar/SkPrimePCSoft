namespace SPrimePC.Core.Tools;

public sealed class BackupJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Source { get; set; } = "";
    public string Destination { get; set; } = "";
    public bool Daily { get; set; } = true;
    public DateTime? LastRun { get; set; }
    public string LastResult { get; set; } = "Not run yet";

    /// <summary>Each source gets its own folder, so two jobs never mix.</summary>
    public string Target => Path.Combine(Destination, Path.GetFileName(Path.TrimEndingDirectorySeparator(Source)) is { Length: > 0 } n ? n : Source[..1] + " drive");
    public bool IsDue(DateTime now) => Daily && (LastRun is null || now - LastRun >= TimeSpan.FromDays(1));
}

public sealed record BackupResult(int Copied, long Bytes, List<string> Failed);

public static class Backup
{
    public static string? WhyInvalid(string source, string destination)
    {
        if (!Directory.Exists(source)) return "The folder to back up doesn't exist.";
        if (!Directory.Exists(destination)) return "The backup location doesn't exist or isn't connected.";
        if (SafePaths.IsUnder(destination, source)) return "The backup can't be inside the folder being backed up.";
        if (SafePaths.IsUnder(source, new BackupJob { Source = source, Destination = destination }.Target)) return "Pick a different backup location.";
        return null;
    }

    /// <summary>Copies new and changed files. Never deletes anything from the backup.</summary>
    public static BackupResult Run(BackupJob job, Action<string>? status = null, CancellationToken ct = default)
    {
        if (WhyInvalid(job.Source, job.Destination) is { } reason) throw new InvalidOperationException(reason);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var failed = new List<string>();
        var copied = 0;
        long bytes = 0;
        foreach (var file in new DirectoryInfo(job.Source).EnumerateFiles("*", options))
        {
            ct.ThrowIfCancellationRequested();
            var target = new FileInfo(Path.Combine(job.Target, Path.GetRelativePath(job.Source, file.FullName)));
            // 2 seconds of slack, because USB drives (FAT) store rougher times.
            if (target.Exists && target.Length == file.Length && Math.Abs((target.LastWriteTimeUtc - file.LastWriteTimeUtc).TotalSeconds) <= 2) continue;
            status?.Invoke(file.FullName);
            var temp = target.FullName + ".sprimepc-part";
            try
            {
                target.Directory!.Create();
                // Copy beside the old backup first, so a failed copy never destroys the previous good one.
                file.CopyTo(temp, true);
                if (target.Exists) target.Attributes = FileAttributes.Normal;
                File.Move(temp, target.FullName, true);
                copied++;
                bytes += file.Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add(file.FullName);
                try { File.Delete(temp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            }
        }
        return new(copied, bytes, failed);
    }
}
