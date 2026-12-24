using System.Numerics;
using OpenCvSharp;

namespace SPrimePC.Core.Tools;

/// <summary>
/// Finds the same photo or video saved again with another name, size, quality or format.
/// Such files have different content, so they are compared by how they look.
/// </summary>
public static class LookAlikes
{
    const int Frames = 6;

    /// <summary>Best version first in every group. Only looks at the files given.</summary>
    public static List<DuplicateGroup> Find(IEnumerable<FoundFile> files, Action<string>? status = null, CancellationToken ct = default)
    {
        var all = files.ToList();
        return [.. SamePhotos([.. all.Where(f => f.Type == FileType.Pictures)], status, ct), .. SameVideos([.. all.Where(f => f.Type == FileType.Video)], status, ct)];
    }

    static T[] ReadAll<T>(IReadOnlyList<FoundFile> files, int side, string what, Func<FoundFile, T> read, Action<string>? status, CancellationToken ct)
    {
        var result = new T[files.Count];
        var done = 0;
        try
        {
            Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = side, CancellationToken = ct }, i =>
            {
                result[i] = read(files[i]);
                status?.Invoke($"{what}: {Interlocked.Increment(ref done):N0} of {files.Count:N0}");
            });
        }
        catch (AggregateException e) { ct.ThrowIfCancellationRequested(); throw e.InnerException!; }
        return result;
    }

    /// <summary>Everything is compared with the first of each group, so small differences can't add up to join different things.</summary>
    static List<List<T>> Group<T>(IEnumerable<T> items, Func<T, T, bool> same, CancellationToken ct)
    {
        var groups = new List<List<T>>();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var found = false;
            foreach (var group in groups)
                if (same(group[0], item)) { group.Add(item); found = true; break; }
            if (!found) groups.Add([item]);
        }
        return [.. groups.Where(g => g.Count > 1)];
    }

    static bool SameShape(double a, double b) => Math.Abs(a - b) < 0.02 * a;

    static List<DuplicateGroup> SamePhotos(List<FoundFile> files, Action<string>? status, CancellationToken ct)
    {
        var photos = ReadAll(files, 3, "Looking at photos", f => (File: f, Photo: Photos.Read(new FileInfo(f.Path))), status, ct)
            .Where(p => p.Photo.Look is not null && Math.Min(p.Photo.Width, p.Photo.Height) >= 200) // icons look alike too often
            .OrderByDescending(p => p.Photo.Pixels).ThenByDescending(p => p.File.Size).ToList();
        var tiny = Photos.TinyCache();
        return [.. Group(photos, (a, b) => Photos.SamePicture(a.Photo, b.Photo, tiny), ct)
            .Select(g => new DuplicateGroup([.. g.Select(p => p.File with { Info = $"{p.Photo.Width} × {p.Photo.Height}" })], true)).OrderByDescending(g => g.Wasted)];
    }

    sealed record Clip(FoundFile File, double Seconds, int Width, int Height)
    {
        public ulong?[] Looks { get; init; } = [];
        public long Pixels => (long)Width * Height;
    }

    static List<DuplicateGroup> SameVideos(List<FoundFile> files, Action<string>? status, CancellationToken ct)
    {
        var clips = ReadAll(files, 2, "Reading video lengths", Open, status, ct).OfType<Clip>().OrderBy(c => c.Seconds).ToList();
        // Pictures are only taken from videos that share their length with another one. That skips most of the work.
        var near = clips.Where((c, i) => i > 0 && SameLength(clips[i - 1], c) || i + 1 < clips.Count && SameLength(c, clips[i + 1])).ToDictionary(c => c.File.Path);
        var seen = ReadAll([.. near.Values.Select(c => c.File)], 2, "Comparing videos", f => near[f.Path] with { Looks = Look(near[f.Path], ct) }, status, ct);
        return [.. Group(seen.OrderByDescending(c => c.Pixels).ThenByDescending(c => c.File.Size), SameClip, ct)
            .Select(g => new DuplicateGroup([.. g.Select(c => c.File with { Info = $"{c.Width} × {c.Height}, {TimeSpan.FromSeconds(c.Seconds):h\\:mm\\:ss}" })], true)).OrderByDescending(g => g.Wasted)];
    }

    static bool SameLength(Clip a, Clip b) => Math.Abs(a.Seconds - b.Seconds) <= Math.Max(0.5, 0.005 * a.Seconds);

    static bool SameClip(Clip a, Clip b)
    {
        if (!SameLength(a, b) || !SameShape((double)a.Width / a.Height, (double)b.Width / b.Height)) return false;
        int compared = 0, apart = 0;
        for (var i = 0; i < Frames; i++)
            if (a.Looks[i] is { } x && b.Looks[i] is { } y)
            {
                var d = BitOperations.PopCount(x ^ y);
                if (d > 12) return false; // one clearly different moment is enough
                compared++;
                apart += d;
            }
        return compared >= 3 && apart <= 5 * compared;
    }

    /// <summary>Makes one small video in two sizes and checks that they are matched. Fails when the video files of the app are missing.</summary>
    public static bool CanCompareVideos()
    {
        var folder = Directory.CreateTempSubdirectory("sprimepc-check-").FullName;
        try
        {
            foreach (var (name, width) in new[] { ("a.mp4", 320), ("दो.mp4", 160) })
            {
                var plain = Path.Combine(folder, "plain.mp4");
                using (var writer = new VideoWriter(plain, VideoWriter.FourCC("mp4v"), 10, new Size(width, width * 3 / 4)))
                    for (var i = 0; i < 30; i++)
                    {
                        using var frame = new Mat(width * 3 / 4, width, MatType.CV_8UC3, new Scalar(40, 90, 160));
                        Cv2.Rectangle(frame, new Rect(i * width / 40, width / 8, width / 4, width / 3), new Scalar(230, 220, 60), -1);
                        writer.Write(frame);
                    }
                File.Move(plain, Path.Combine(folder, name));
            }
            return Find(Directory.GetFiles(folder).Select(f => new FoundFile(f, new FileInfo(f).Length, DateTime.Now))).Count == 1;
        }
        catch (Exception e) when (e is IOException or OpenCVException or OpenCvSharpException) { return false; }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { /* temporary files */ } }
    }

    /// <summary>The library's own Open loses letters outside the Western alphabet, so names like "मेरा.mp4" are passed as UTF-8 here.</summary>
    static bool OpenFile(VideoCapture video, string path) =>
        videoio_VideoCapture_open1(video.CvPtr, System.Text.Encoding.UTF8.GetBytes(path + "\0"), (int)VideoCaptureAPIs.FFMPEG, out var opened) == 0 && opened != 0;

    [System.Runtime.InteropServices.DllImport("OpenCvSharpExtern", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    static extern int videoio_VideoCapture_open1(IntPtr video, byte[] name, int api, out int opened);

    static Clip? Open(FoundFile file)
    {
        try
        {
            using var video = new VideoCapture();
            if (!OpenFile(video, file.Path) || video.Fps is not (> 0 and < 1000) || video.FrameCount < Frames || video.FrameWidth <= 0 || video.FrameHeight <= 0) return null;
            return new(file, video.FrameCount / video.Fps, video.FrameWidth, video.FrameHeight);
        }
        catch (Exception e) when (e is OpenCVException or OpenCvSharpException or ArgumentException) { return null; }
    }

    static ulong?[] Look(Clip clip, CancellationToken ct)
    {
        var looks = new ulong?[Frames];
        try
        {
            using var video = new VideoCapture();
            if (!OpenFile(video, clip.File.Path)) return looks;
            using var frame = new Mat();
            using var grey = new Mat();
            for (var i = 0; i < Frames; i++)
            {
                ct.ThrowIfCancellationRequested();
                video.Set(VideoCaptureProperties.PosFrames, Math.Floor(video.FrameCount * (i + 0.5) / Frames));
                if (!video.Read(frame) || frame.Empty()) continue;
                Cv2.CvtColor(frame, grey, ColorConversionCodes.BGR2GRAY);
                looks[i] = Photos.Fingerprint(grey);
            }
        }
        catch (Exception e) when (e is OpenCVException or OpenCvSharpException) { /* compared by the pictures it did give */ }
        return looks;
    }
}
