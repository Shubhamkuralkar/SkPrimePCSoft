using System.Security.Cryptography;

namespace SPrimePC.Core.Tools;

public sealed record DuplicateGroup(IReadOnlyList<FoundFile> Files)
{
    public long Wasted => Files[0].Size * (Files.Count - 1);
}

public static class DuplicateFinder
{
    const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x400000;

    /// <summary>Finds files with exactly the same content: same size, then same start, then same full SHA-256.</summary>
    public static List<DuplicateGroup> Find(string root, long minSize, Action<string>? status = null, CancellationToken ct = default)
    {
        var bySize = DiskScanner.Walk(root, status, ct)
            .Where(f => f.Length >= Math.Max(1, minSize) && (f.Attributes & CloudOnly) == 0)
            .Select(f => new FoundFile(f.FullName, f.Length, f.LastWriteTime))
            .GroupBy(f => f.Size).Where(g => g.Count() > 1).ToList();

        return [.. bySize
            .SelectMany(g => Split(g, 65536, status, ct))
            .SelectMany(g => g[0].Size <= 65536 ? [g] : Split(g, long.MaxValue, status, ct))
            .Select(g => new DuplicateGroup([.. g.OrderBy(f => f.Modified).ThenBy(f => f.Path.Length)]))
            .OrderByDescending(g => g.Wasted)];
    }

    static List<List<FoundFile>> Split(IEnumerable<FoundFile> files, long bytes, Action<string>? status, CancellationToken ct)
    {
        var groups = new Dictionary<string, List<FoundFile>>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            status?.Invoke(file.Path);
            if (Hash(file.Path, bytes, ct) is not { } hash) continue;
            if (!groups.TryGetValue(hash, out var list)) groups[hash] = list = [];
            list.Add(file);
        }
        return [.. groups.Values.Where(g => g.Count > 1)];
    }

    static string? Hash(string path, long limit, CancellationToken ct)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[(int)Math.Min(1 << 18, limit)];
            for (int n; limit > 0 && (n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, limit))) > 0; limit -= n)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, n);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Drops any group from the selection where no unselected, unchanged copy would be left.</summary>
    public static List<string> SafeToDelete(IEnumerable<DuplicateGroup> groups, ISet<string> selected)
    {
        var result = new List<string>();
        foreach (var group in groups)
        {
            var kept = group.Files.Where(f => !selected.Contains(f.Path));
            if (kept.Any(Unchanged)) result.AddRange(group.Files.Where(f => selected.Contains(f.Path) && Unchanged(f)).Select(f => f.Path));
        }
        return result;
    }

    static bool Unchanged(FoundFile file)
    {
        var info = new FileInfo(file.Path);
        return info.Exists && info.Length == file.Size && info.LastWriteTime == file.Modified;
    }
}
