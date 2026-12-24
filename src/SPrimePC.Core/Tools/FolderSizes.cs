namespace SPrimePC.Core.Tools;

public enum NodeKind { Folder, File, Rest }

/// <summary>One item on the disk map. "Rest" adds up everything too small to show on its own.</summary>
public sealed class DiskNode(string name, string path, NodeKind kind, DiskNode? parent)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public NodeKind Kind { get; } = kind;
    public DiskNode? Parent { get; } = parent;
    public long Size { get; internal set; }
    public long Files { get; internal set; }
    public List<DiskNode> Children { get; internal set; } = [];
    public bool CanOpen => Kind == NodeKind.Folder && Children.Count > 0;
    public double ShareOfParent => Parent is { Size: > 0 } ? (double)Size / Parent.Size : 1;
}

public static class FolderSizes
{
    const long Small = 1 << 20;
    const int FilesShown = 25;
    static readonly EnumerationOptions Options = new() { IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };

    /// <summary>Adds up a drive or folder. Only looks; Windows folders are included so the total makes sense.</summary>
    public static (DiskNode Root, long Unreadable) Scan(string root, Action<string>? status = null, CancellationToken ct = default)
    {
        if (!SafePaths.IsLocalFixed(root)) throw new InvalidOperationException("Only drives inside this PC and USB drives can be mapped.");
        long unreadable = 0;
        var helpers = 0;
        var node = new DiskNode(root.Length == 3 ? $"Drive {root[..2]}" : Path.GetFileName(Path.TrimEndingDirectorySeparator(root)), root, NodeKind.Folder, null);
        Fill(node);
        return (node, unreadable);

        void Fill(DiskNode folder)
        {
            ct.ThrowIfCancellationRequested();
            status?.Invoke(folder.Path);
            FileSystemInfo[] items;
            try { items = new DirectoryInfo(folder.Path).GetFileSystemInfos("*", Options); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Interlocked.Increment(ref unreadable); return; }

            var folders = items.OfType<DirectoryInfo>().Select(d => new DiskNode(d.Name, d.FullName, NodeKind.Folder, folder)).ToList();
            FillAll(folders);

            var files = items.OfType<FileInfo>().Select(f => (Info: f, Size: SizeOnDisk(f))).OrderByDescending(f => f.Size).ToList();
            var shown = files.Take(FilesShown).Where(f => f.Size >= Small).ToList();
            var children = folders.Where(f => f.Size >= Small).ToList();
            children.AddRange(shown.Select(f => new DiskNode(f.Info.Name, f.Info.FullName, NodeKind.File, folder) { Size = f.Size, Files = 1 }));
            folder.Size = folders.Sum(f => f.Size) + files.Sum(f => f.Size);
            folder.Files = folders.Sum(f => f.Files) + files.Count;
            var rest = folder.Size - children.Sum(c => c.Size);
            if (rest > 0) children.Add(new DiskNode("Smaller items", folder.Path, NodeKind.Rest, folder) { Size = rest, Files = folder.Files - children.Sum(c => c.Files) });
            folder.Children = [.. children.OrderByDescending(c => c.Size)];
        }

        // Up to three helpers work beside the main one, wherever there are folders left. More would make the PC slow meanwhile.
        void FillAll(List<DiskNode> folders)
        {
            var handed = new List<Task>();
            foreach (var f in folders)
            {
                if (Interlocked.Increment(ref helpers) <= 3) handed.Add(Task.Run(() => { try { Fill(f); } finally { Interlocked.Decrement(ref helpers); } }));
                else { Interlocked.Decrement(ref helpers); Fill(f); }
            }
            try { Task.WaitAll([.. handed]); }
            catch (AggregateException) { ct.ThrowIfCancellationRequested(); throw; }
        }
    }

    /// <summary>Cloud-only files show a size but take no room.</summary>
    static long SizeOnDisk(FileInfo f) => (f.Attributes & (FileAttributes.Offline | (FileAttributes)0x400000)) != 0 ? 0 : f.Length;
}

public readonly record struct Tile(double X, double Y, double Width, double Height);

/// <summary>Squarified treemap: areas match sizes and shapes stay close to square, so they are easy to compare.</summary>
public static class Treemap
{
    /// <param name="sizes">Biggest first.</param>
    public static Tile[] Layout(IReadOnlyList<double> sizes, double width, double height)
    {
        var tiles = new Tile[sizes.Count];
        var total = sizes.Sum();
        if (total <= 0 || width <= 0 || height <= 0) return tiles;
        var scale = width * height / total;
        double x = 0, y = 0, w = width, h = height;
        for (var start = 0; start < sizes.Count;)
        {
            var side = Math.Min(w, h);
            var end = start + 1;
            var sum = sizes[start] * scale;
            var worst = Worst(sizes[start] * scale, sizes[start] * scale, sum, side);
            while (end < sizes.Count)
            {
                var next = sizes[end] * scale;
                var candidate = Worst(sizes[start] * scale, next, sum + next, side);
                if (candidate > worst) break;
                (worst, sum) = (candidate, sum + next);
                end++;
            }
            var thick = side <= 0 ? 0 : sum / side;
            var offset = 0.0;
            for (var i = start; i < end; i++)
            {
                var length = thick <= 0 ? 0 : sizes[i] * scale / thick;
                tiles[i] = w >= h ? new(x, y + offset, thick, length) : new(x + offset, y, length, thick);
                offset += length;
            }
            if (w >= h) { x += thick; w = Math.Max(0, w - thick); } else { y += thick; h = Math.Max(0, h - thick); }
            start = end;
        }
        return tiles;
    }

    static double Worst(double biggest, double smallest, double sum, double side) =>
        smallest <= 0 || sum <= 0 ? double.MaxValue : Math.Max(side * side * biggest / (sum * sum), sum * sum / (side * side * smallest));
}
