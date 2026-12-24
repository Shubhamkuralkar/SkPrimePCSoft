namespace SPrimePC.Core.Tools;

public enum FileType { All, Video, Pictures, Music, Documents, Archives, Installers, Other }

public sealed record FoundFile(string Path, long Size, DateTime Modified)
{
    /// <summary>Extra details to show, such as the picture size.</summary>
    public string Info { get; init; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string SizeText => Sizes.Format(Size);
    public FileType Type => DiskScanner.TypeOf(Path);
    /// <summary>Inside AppData: a program probably still uses it.</summary>
    public bool UsedByProgram => Path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase);
}

public static class DiskScanner
{
    static readonly Dictionary<string, FileType> Types = new(StringComparer.OrdinalIgnoreCase);

    static DiskScanner()
    {
        void Add(FileType type, string list) { foreach (var e in list.Split(' ')) Types["." + e] = type; }
        Add(FileType.Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg ts 3gp");
        Add(FileType.Pictures, "jpg jpeg png gif bmp tif tiff webp heic heif raw dng arw cr2 nef psd svg");
        Add(FileType.Music, "mp3 wav flac aac m4a ogg wma");
        Add(FileType.Documents, "pdf doc docx xls xlsx xlsm ppt pptx txt csv odt rtf epub");
        Add(FileType.Archives, "zip rar 7z tar gz bz2 xz iso img vhd vhdx bak");
        Add(FileType.Installers, "exe msi msix appx cab apk");
    }

    public static FileType TypeOf(string path) => Types.GetValueOrDefault(System.IO.Path.GetExtension(path), FileType.Other);

    /// <summary>Walks local files, skipping links, protected folders and anything not readable.</summary>
    public static IEnumerable<FileInfo> Walk(string root, Action<string>? folder = null, CancellationToken ct = default)
    {
        if (!SafePaths.IsLocalFixed(root)) throw new InvalidOperationException("Only drives inside this PC and USB drives can be scanned.");
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var current))
        {
            ct.ThrowIfCancellationRequested();
            folder?.Invoke(current.FullName);
            FileSystemInfo[] children;
            try { children = current.GetFileSystemInfos("*", options); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var child in children)
            {
                if (SafePaths.IsProtected(child.FullName)) continue;
                if (child is DirectoryInfo d) pending.Push(d);
                else if (!child.Name.EndsWith(Security.Container.Extension, StringComparison.OrdinalIgnoreCase)) yield return (FileInfo)child;
            }
        }
    }

    public static List<FoundFile> BigFiles(string root, long minSize, int limit = 2000, Action<string>? folder = null, CancellationToken ct = default)
    {
        // A small heap keeps only the biggest files, so scanning a full drive needs little memory.
        var heap = new PriorityQueue<FoundFile, long>();
        foreach (var file in Walk(root, folder, ct))
        {
            if (file.Length < minSize) continue;
            heap.Enqueue(new FoundFile(file.FullName, file.Length, file.LastWriteTime), file.Length);
            if (heap.Count > limit) heap.Dequeue();
        }
        return [.. heap.UnorderedItems.Select(i => i.Element).OrderByDescending(f => f.Size)];
    }
}
