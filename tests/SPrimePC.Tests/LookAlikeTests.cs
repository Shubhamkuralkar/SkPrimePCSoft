using OpenCvSharp;
using SPrimePC.Core.Tools;
namespace SPrimePC.Tests;

public sealed class LookAlikeTests : IDisposable
{
    readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    static Mat Scene(int seed, int shift = 0)
    {
        var m = new Mat(800, 1200, MatType.CV_8UC3, new Scalar(90, 120, 150));
        var r = new Random(seed);
        for (var i = 0; i < 60; i++) Cv2.Rectangle(m, new Rect(r.Next(1200) + shift, r.Next(800), r.Next(40, 300), r.Next(40, 300)), new Scalar(r.Next(255), r.Next(255), r.Next(255)), -1);
        return m;
    }

    string Save(Mat m, string name, int quality = 95)
    {
        Cv2.ImEncode(Path.GetExtension(name), m, out var data, name.EndsWith("jpg") ? [new ImageEncodingParam(ImwriteFlags.JpegQuality, quality)] : []);
        return _temp.Write(name, data);
    }

    List<DuplicateGroup> Find(FileType type = FileType.All, bool looks = true) => DuplicateFinder.Find(_temp.Path, 1, type: type, lookAlikes: looks);

    [Fact] public void Same_photo_is_found_with_another_name_size_quality_and_format()
    {
        using var scene = Scene(1);
        using var small = new Mat();
        Cv2.Resize(scene, small, new Size(600, 400), 0, 0, InterpolationFlags.Area);
        Save(scene, "IMG_1.png"); Save(small, "WhatsApp Image.jpg", 35); Save(scene, "copy of something.jpg", 60);
        using (var moved = Scene(1, 60)) Save(moved, "next shot.jpg"); // a second photo of the same place must stay separate
        using (var other = Scene(2)) Save(other, "other.jpg");
        Assert.Empty(Find(looks: false)); // their content really is different
        var group = Assert.Single(Find());
        Assert.True(group.LooksSame);
        Assert.Equal(3, group.Files.Count);
        Assert.Equal("WhatsApp Image.jpg", group.Files[^1].Name); // the smallest is last
        Assert.Equal("1200 × 800", group.Files[0].Info);
    }

    [Fact] public void Different_screenshots_of_one_program_stay_separate()
    {
        // Same window and layout, but other text: the case that went wrong with real screenshots.
        void Shot(string name, string text, int height = 900, int width = 1700, string number = " ")
        {
            using var m = new Mat(height, width, MatType.CV_8UC3, Scalar.White);
            Cv2.Rectangle(m, new Rect(0, 0, 260, height), new Scalar(80, 50, 40), -1);
            Cv2.Rectangle(m, new Rect(0, 0, 1700, 70), new Scalar(200, 120, 30), -1);
            for (var i = 0; i < 12; i++) Cv2.PutText(m, "Menu item", new Point(20, 130 + i * 60), HersheyFonts.HersheySimplex, 0.8, Scalar.White, 2);
            for (var i = 0; i < 8; i++) Cv2.PutText(m, $"{text} {i * 37 % 11}", new Point(320, 160 + i * 80), HersheyFonts.HersheySimplex, 1, Scalar.Black, 2);
            Cv2.PutText(m, number, new Point(900, 160), HersheyFonts.HersheySimplex, 1, Scalar.Black, 2);
            Save(m, name);
        }
        Shot("Screenshot 1.png", "Order 1042 paid"); Shot("Screenshot 2.png", "Order 1043 open"); Shot("Screenshot 3.jpg", "Total for March"); Shot("Screenshot 4.png", "Order 1042 paid", 893);
        // Only one reading differs, and the window is two pixels wider or was saved as a photo.
        Shot("Monitor 1.png", "Voltage", number: "10.61 V"); Shot("Monitor 2.png", "Voltage", width: 1702, number: "2.22 V"); Shot("Monitor 3.jpg", "Voltage", number: "75.36 V");
        Assert.Empty(Find());
        Assert.Empty(Photos.Similar(Photos.Scan(_temp.Path, false).Photos));
    }

    void Video(string name, int seed, int width, int height, int fps = 20, int seconds = 6)
    {
        var plain = _temp.At("temp.mp4");
        using (var writer = new VideoWriter(plain, VideoWriter.FourCC("mp4v"), fps, new Size(width, height)))
        {
            Assert.True(writer.IsOpened());
            using var scene = Scene(seed);
            using var next = Scene(seed + 100);
            using var mix = new Mat();
            using var small = new Mat();
            for (var i = 0; i < fps * seconds; i++)
            {
                var t = (double)i / (fps * seconds);
                Cv2.AddWeighted(scene, 1 - t, next, t, 0, mix);
                Cv2.Resize(mix, small, new Size(width, height), 0, 0, InterpolationFlags.Area);
                writer.Write(small);
            }
        }
        File.Move(plain, _temp.At(name));
    }

    [Fact] public void Same_video_is_found_with_another_name_size_and_frame_rate()
    {
        Video("holiday.mp4", 1, 960, 640);
        Video("मेरा वीडियो ₹.mp4", 1, 480, 320, 25); // names in any language
        Video("same length, other film.mp4", 7, 960, 640);
        Video("longer.mp4", 1, 960, 640, seconds: 9);
        var group = Assert.Single(Find(FileType.Video));
        Assert.Equal(["holiday.mp4", "मेरा वीडियो ₹.mp4"], group.Files.Select(f => f.Name));
        Assert.Equal("960 × 640, 0:00:06", group.Files[0].Info);
    }

    [Fact] public void Identical_and_look_alike_groups_never_delete_every_copy()
    {
        using var scene = Scene(1);
        var big = Save(scene, "big.png");
        var a = Save(scene, "a.jpg", 50);
        var b = _temp.Write("b.jpg", File.ReadAllBytes(a));
        _temp.Write("one.txt", 500, 3); _temp.Write("two.pdf", 500, 3);
        var groups = Find();
        Assert.Equal([false, false, true], groups.Select(g => g.LooksSame));
        Assert.DoesNotContain(Find(FileType.Pictures), g => g.Files.Any(f => f.Name == "one.txt"));
        Assert.Equal(2, groups[^1].Files.Count); // only one of the two identical files is compared
        var delete = DuplicateFinder.SafeToDelete(groups, new HashSet<string> { big, a, b });
        Assert.Empty(delete);
        delete = DuplicateFinder.SafeToDelete(groups, new HashSet<string> { a, b });
        Assert.Equal(delete.Count, delete.Distinct().Count());
        Assert.DoesNotContain(big, delete);
        Assert.NotEmpty(delete);
    }
}
