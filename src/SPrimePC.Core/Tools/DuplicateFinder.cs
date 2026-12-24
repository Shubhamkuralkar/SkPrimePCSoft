using System.Security.Cryptography;

namespace SPrimePC.Core.Tools;

/// <param name="LooksSame">False: the same content. True: the same photo or video in different versions, best first.</param>
public sealed record DuplicateGroup(IReadOnlyList<FoundFile> Files, bool LooksSame = false)
{
    public long Wasted => Files.Skip(1).Sum(f => f.Size);
}

public static class DuplicateFinder
{
    const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x400000;

    /// <summary>
    /// Finds files with exactly the same content, whatever their names: same size, then same start, then same full SHA-256.
    /// With <paramref name="lookAlikes"/> it also finds photos and videos that were saved again in another size or quality.
    /// </summary>
    public static List<DuplicateGroup> Find(string root, long minSize, Action<string>? status = null, CancellationToken ct = default, FileType type = FileType.All, bool lookAlikes = false)
    {
        var files = DiskScanner.Walk(root, status, ct)
            .Where(f => f.Length >= Math.Max(1, minSize) && (f.Attributes & CloudOnly) == 0 && (type == FileType.All || DiskScanner.TypeOf(f.Name) == type))
            .Select(f => new FoundFile(f.FullName, f.Length, f.LastWriteTime)).ToList();
        var same = Exact(files, status, ct);
        if (!lookAlikes) return same;
        // Pictures that programs keep in AppData are left out, unless that is the folder being searched.
        bool InPrograms(FoundFile f) => f.Path[Math.Min(root.TrimEnd('\\').Length, f.Path.Length)..].Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase);
        // One of each identical set is enough to compare; the others are already listed.
        var extra = same.SelectMany(g => g.Files.Skip(1)).Select(f => f.Path).ToHashSet();
        return [.. same, .. LookAlikes.Find(files.Where(f => !extra.Contains(f.Path) && !InPrograms(f)), status, ct)];
    }

    static List<DuplicateGroup> Exact(List<FoundFile> files, Action<string>? status, CancellationToken ct)
    {
        return [.. files.GroupBy(f => f.Size).Where(g => g.Count() > 1)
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
        var result = new HashSet<string>(); // a file can be in an identical group and a look-alike group
        foreach (var group in groups)
        {
            var kept = group.Files.Where(f => !selected.Contains(f.Path));
            if (kept.Any(Unchanged)) result.UnionWith(group.Files.Where(f => selected.Contains(f.Path) && Unchanged(f)).Select(f => f.Path));
        }
        return [.. result];
    }

    static bool Unchanged(FoundFile file)
    {
        var info = new FileInfo(file.Path);
        return info.Exists && info.Length == file.Size && info.LastWriteTime == file.Modified;
    }
}
