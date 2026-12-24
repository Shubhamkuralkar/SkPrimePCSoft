using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using OpenCvSharp;

namespace SPrimePC.Core.Tools;

public enum DateSource { Photo, Name, File }

/// <param name="Turn">Degrees to turn it for display.</param>
/// <param name="Look">A fingerprint of how it looks, or null when it can't be compared.</param>
/// <param name="Sharpness">Null when it can't be judged.</param>
public sealed record Photo(string Path, long Size, DateTime Taken, DateSource DateFrom, int Width, int Height, int Turn, ulong? Look, double? Sharpness)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public long Pixels => (long)Width * Height;
}

public sealed record PhotoMove(string From, string To);
public sealed record PhotoScan(List<Photo> Photos, int OnlineOnly);

public static partial class Photos
{
    const double BlurLimit = 40;
    static readonly HashSet<string> Comparable = new([".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tif", ".tiff"], StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> NotPhotos = new([".svg", ".psd", ".gif", ".ts"], StringComparer.OrdinalIgnoreCase);
    public static string UndoPath => Path.Combine(AppPaths.Data, "photo-moves.json");

    public static PhotoScan Scan(string root, bool subfolders, Action<string>? status = null, CancellationToken ct = default)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        // Sorting a whole drive would pull pictures out of programs and projects.
        if (Path.GetPathRoot(full) == full || full.Equals(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a photo folder, not a whole drive or user folder.");
        var files = DiskScanner.Walk(full, null, ct).Where(f => (subfolders || f.DirectoryName!.Equals(full, StringComparison.OrdinalIgnoreCase)) &&
            DiskScanner.TypeOf(f.Name) is FileType.Pictures or FileType.Video && !NotPhotos.Contains(f.Extension) && !f.FullName[full.Length..].Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)).ToList();
        // Reading an online-only file would download it.
        var local = files.Where(f => (f.Attributes & (FileAttributes.Offline | (FileAttributes)0x400000)) == 0).ToList();
        var photos = new Photo[local.Count];
        var done = 0;
        try
        {
            Parallel.For(0, local.Count, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, i =>
            {
                photos[i] = Read(local[i]);
                status?.Invoke($"{Interlocked.Increment(ref done):N0} of {local.Count:N0} checked");
            });
        }
        catch (AggregateException e) { throw e.InnerException!; }
        return new([.. photos.OrderBy(p => p.Taken)], files.Count - local.Count);
    }

    internal static Photo Read(FileInfo file)
    {
        DateTime? taken = null;
        int width = 0, height = 0, turn = 0;
        ulong? look = null;
        double? sharpness = null;
        if (DiskScanner.TypeOf(file.Name) == FileType.Pictures)
        {
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                (width, height) = (frame.PixelWidth, frame.PixelHeight);
                if (frame.Metadata is BitmapMetadata info)
                {
                    if (Query(info, "System.Photo.DateTaken") is System.Runtime.InteropServices.ComTypes.FILETIME t)
                        taken = Sensible(DateTime.FromFileTime(((long)t.dwHighDateTime << 32) | (uint)t.dwLowDateTime));
                    turn = Query(info, "System.Photo.Orientation") is ushort o ? o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 } : 0;
                }
            }
            catch (Exception e) when (IsUnreadable(e)) { /* an unknown or damaged picture still has a file date */ }
            if (Comparable.Contains(file.Extension) && file.Length < 100 << 20)
                try { (look, sharpness) = Look(File.ReadAllBytes(file.FullName), Math.Max(width, height)); }
                catch (Exception e) when (IsUnreadable(e) || e is OpenCVException or OpenCvSharpException) { /* not compared */ }
        }
        var source = DateSource.Photo;
        if (taken is null) { taken = DateInName(file.Name); source = DateSource.Name; }
        if (taken is null) { taken = file.CreationTime < file.LastWriteTime ? file.CreationTime : file.LastWriteTime; source = DateSource.File; }
        return new(file.FullName, file.Length, taken.Value, source, width, height, turn, look, sharpness);
    }

    static bool IsUnreadable(Exception e) => e is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or InvalidOperationException
        or OverflowException or System.Runtime.InteropServices.COMException;

    static object? Query(BitmapMetadata info, string name)
    {
        try { return info.GetQuery(name); } catch (Exception e) when (IsUnreadable(e)) { return null; }
    }

    static DateTime? Sensible(DateTime d) => d.Year >= 1990 && d <= DateTime.Now.AddDays(1) ? d : null;

    [GeneratedRegex(@"(?<!\d)((?:19|20)\d\d)[-_. ]?([01]\d)[-_. ]?([0-3]\d)(?!\d)")] private static partial Regex NameDate();

    /// <summary>Phones and WhatsApp put the date in the name: IMG_20240512_101112, IMG-20240512-WA0001.</summary>
    public static DateTime? DateInName(string name)
    {
        foreach (Match m in NameDate().Matches(name))
            if (DateTime.TryParseExact(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && Sensible(d) is { } ok) return ok;
        return null;
    }

    static (ulong? Look, double? Sharpness) Look(byte[] data, int longest)
    {
        using var grey = Cv2.ImDecode(data, longest > 2400 ? ImreadModes.ReducedGrayscale4 : ImreadModes.Grayscale);
        if (grey.Empty()) return (null, null);
        if (Fingerprint(grey) is not { } look) return (null, null);
        double? sharp = null;
        if (longest >= 600)
        {
            // The same size for every photo, so one limit fits all cameras.
            var scale = 512.0 / Math.Max(grey.Width, grey.Height);
            using var even = new Mat();
            using var edges = new Mat();
            Cv2.Resize(grey, even, new Size(Math.Max(1, (int)(grey.Width * scale)), Math.Max(1, (int)(grey.Height * scale))), 0, 0, InterpolationFlags.Area);
            Cv2.Laplacian(even, edges, MatType.CV_64F);
            Cv2.MeanStdDev(edges, out _, out var edge);
            sharp = edge.Val0 * edge.Val0;
        }
        return (look, sharp);
    }

    /// <summary>64 yes/no answers to "is the next spot brighter?". Survives resizing and compression. Null for a nearly plain picture.</summary>
    internal static ulong? Fingerprint(Mat grey)
    {
        Cv2.MeanStdDev(grey, out _, out var spread);
        if (spread.Val0 < 8) return null;
        using var small = new Mat();
        Cv2.Resize(grey, small, new Size(9, 8), 0, 0, InterpolationFlags.Area);
        ulong look = 0;
        for (var y = 0; y < 8; y++) for (var x = 0; x < 8; x++) look = (look << 1) | (small.At<byte>(y, x) < small.At<byte>(y, x + 1) ? 1UL : 0);
        return look;
    }

    /// <summary>The whole photo as 128 × 128 grey dots, for a closer comparison.</summary>
    internal static byte[]? Tiny(string path)
    {
        try
        {
            using var grey = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Grayscale);
            if (grey.Empty()) return null;
            using var small = new Mat();
            Cv2.Resize(grey, small, new Size(128, 128), 0, 0, InterpolationFlags.Area);
            // Thin lines move a little when a picture is made smaller; a light blur evens that out.
            Cv2.GaussianBlur(small, small, new Size(3, 3), 0);
            return small.GetArray(out byte[] dots) ? dots : null;
        }
        catch (Exception e) when (IsUnreadable(e) || e is OpenCVException or OpenCvSharpException) { return null; }
    }

    /// <summary>
    /// True when both are one picture in different versions. Two screenshots of one program, or two shots of one scene, must not
    /// pass: the shape has to match to the pixel, and no small area may differ.
    /// </summary>
    internal static bool SamePicture(Photo a, Photo b, Func<string, byte[]?> tiny)
    {
        if (a.Look is null || b.Look is null || BitOperations.PopCount(a.Look.Value ^ b.Look.Value) > 14) return false; // rough on purpose; the close look below decides
        var (aw, ah) = a.Turn is 90 or 270 ? (a.Height, a.Width) : (a.Width, a.Height);
        var (bw, bh) = b.Turn is 90 or 270 ? (b.Height, b.Width) : (b.Width, b.Height);
        if (aw <= 0 || bw <= 0 || (aw >= bw ? Math.Abs((double)ah * bw / aw - bh) : Math.Abs((double)bh * aw / bw - ah)) > 1.5) return false;
        var sameSize = (aw, ah) == (bw, bh);
        // Nobody shrinks a picture by one percent. Almost equal sizes are two screenshots of one window.
        if (!sameSize && Math.Min(aw, bw) > 0.95 * Math.Max(aw, bw)) return false;
        if (tiny(a.Path) is not { } x || tiny(b.Path) is not { } y) return false;
        // Saving again without loss changes nothing, so any difference at the same size means another picture.
        if (sameSize && Lossless(a) && Lossless(b)) return x.AsSpan().SequenceEqual(y);
        int sum = 0, apart = 0;
        for (var i = 0; i < x.Length; i++)
        {
            var d = Math.Abs(x[i] - y[i]);
            sum += d;
            if (d > 12) apart++;
        }
        // Shrinking moves thin lines a little, so it may differ more. At the same size only compression is left, and a changed number must show.
        return sum < 2 * x.Length && apart <= (sameSize ? 8 : 250);
    }

    static bool Lossless(Photo p) => Path.GetExtension(p.Path).ToLowerInvariant() is ".png" or ".bmp" or ".tif" or ".tiff";

    /// <summary>Reads each photo's small copy once.</summary>
    internal static Func<string, byte[]?> TinyCache()
    {
        var known = new Dictionary<string, byte[]?>();
        return path => known.TryGetValue(path, out var t) ? t : known[path] = Tiny(path);
    }

    /// <summary>Versions of one photo, and shots taken within a minute that look almost the same. Best one first.</summary>
    public static List<List<Photo>> Similar(IReadOnlyList<Photo> photos)
    {
        var groups = new List<List<Photo>>();
        var tiny = TinyCache();
        foreach (var photo in photos.Where(p => p.Look is not null && p.Width > 0))
        {
            // Compared with the first of each group only, so a chain of small changes can't join different photos.
            var group = groups.FirstOrDefault(g => Burst(g[0], photo) || SamePicture(g[0], photo, tiny));
            if (group is not null) group.Add(photo); else groups.Add([photo]);
        }
        return [.. groups.Where(g => g.Count > 1).Select(g => g.OrderByDescending(p => p.Pixels).ThenByDescending(p => p.Sharpness ?? 0).ThenByDescending(p => p.Size).ToList())];
    }

    /// <summary>Needs the camera's own time, because names and file dates are not exact enough.</summary>
    static bool Burst(Photo a, Photo b) => a.DateFrom == DateSource.Photo && b.DateFrom == DateSource.Photo && (a.Taken - b.Taken).Duration() <= TimeSpan.FromMinutes(1) &&
        (a.Width, a.Height) == (b.Width, b.Height) && BitOperations.PopCount(a.Look!.Value ^ b.Look!.Value) <= 5;

    public static List<Photo> Blurry(IEnumerable<Photo> photos) => [.. photos.Where(p => p.Sharpness < BlurLimit).OrderBy(p => p.Sharpness)];

    /// <summary>Where each photo would go: 2024\05 May. Photos already in the right folder are left out.</summary>
    public static List<PhotoMove> Plan(IEnumerable<Photo> photos, string root)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moves = new List<PhotoMove>();
        foreach (var photo in photos)
        {
            var folder = Path.Combine(root, photo.Taken.Year.ToString("0000", CultureInfo.InvariantCulture), $"{photo.Taken.Month:00} {CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(photo.Taken.Month)}");
            if (Path.GetDirectoryName(photo.Path)!.Equals(folder, StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(folder, photo.Name);
            for (var n = 2; File.Exists(target) || taken.Contains(target); n++) target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(photo.Name)} ({n}){Path.GetExtension(photo.Name)}");
            taken.Add(target);
            moves.Add(new(photo.Path, target));
        }
        return moves;
    }

    /// <summary>Moves the photos and remembers it for Undo. Never replaces a file. Returns how many moved.</summary>
    public static int Sort(IReadOnlyList<PhotoMove> moves, string undoPath, Action<string>? status = null)
    {
        var done = new List<PhotoMove>();
        // Written before anything moves, so Undo also works after a power cut.
        JsonStore.Save(undoPath, moves.ToList());
        try
        {
            foreach (var move in moves)
            {
                status?.Invoke($"{done.Count + 1:N0} of {moves.Count:N0} moved");
                if (Move(move.From, move.To)) done.Add(move);
            }
        }
        finally { if (done.Count > 0) JsonStore.Save(undoPath, done); else File.Delete(undoPath); }
        return done.Count;
    }

    /// <summary>Puts the photos of the last sort back. Returns how many could not go back.</summary>
    public static int Undo(string undoPath)
    {
        var moves = JsonStore.Load<List<PhotoMove>>(undoPath) ?? [];
        var left = moves.Where(m => File.Exists(m.To) && !Move(m.To, m.From)).ToList();
        foreach (var month in moves.Select(m => Path.GetDirectoryName(m.To)!).Distinct(StringComparer.OrdinalIgnoreCase)) { DeleteIfEmpty(month); DeleteIfEmpty(Path.GetDirectoryName(month)!); }
        if (left.Count > 0) JsonStore.Save(undoPath, left); else File.Delete(undoPath);
        return left.Count;
    }

    static bool Move(string from, string to)
    {
        if (SafePaths.IsProtected(from) || SafePaths.IsProtected(to) || File.Exists(to) || !File.Exists(from)) return false;
        try { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Move(from, to, false); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static void DeleteIfEmpty(string folder)
    {
        try { if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder, false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* an empty folder does no harm */ }
    }
}
