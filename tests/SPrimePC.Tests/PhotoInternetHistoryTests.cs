using System.Net;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OpenCvSharp;
using SPrimePC.Core.Tools;
namespace SPrimePC.Tests;

public sealed class PhotoInternetHistoryTests : IDisposable
{
    readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    static Mat Scene(int seed, int width = 1200, int height = 800)
    {
        var m = new Mat(height, width, MatType.CV_8UC3, new Scalar(90, 120, 150));
        var r = new Random(seed);
        for (var i = 0; i < 60; i++) Cv2.Rectangle(m, new Rect(r.Next(width), r.Next(height), r.Next(40, 300), r.Next(40, 300)), new Scalar(r.Next(255), r.Next(255), r.Next(255)), -1);
        return m;
    }

    string Save(Mat m, string name) { Cv2.ImEncode(Path.GetExtension(name), m, out var data); return _temp.Write(name, data); }

    [Fact] public void Date_comes_from_the_photo_then_its_name_then_the_file()
    {
        var pixels = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, new byte[192], 24);
        var info = new BitmapMetadata("jpg");
        info.SetQuery("/app1/ifd/exif/{ushort=36867}", "2021:03:04 10:11:12");
        var jpg = new JpegBitmapEncoder { Frames = { BitmapFrame.Create(pixels, null, info, null) } };
        using (var file = File.Create(_temp.At("IMG_20240512_1.jpg"))) jpg.Save(file);
        _temp.Write("IMG-20240512-WA0001.mp4", 10);
        var old = _temp.Write("holiday.mp4", 10);
        File.SetLastWriteTime(old, new DateTime(2019, 8, 1));
        _temp.Write("notes.txt", 10);
        var photos = Photos.Scan(_temp.Path, false).Photos;
        Assert.Equal(3, photos.Count);
        Assert.Equal((new DateTime(2021, 3, 4, 10, 11, 12), DateSource.Photo), (photos[1].Taken, photos[1].DateFrom));
        Assert.Equal((new DateTime(2024, 5, 12), DateSource.Name), (photos[2].Taken, photos[2].DateFrom));
        Assert.Equal((new DateTime(2019, 8, 1), DateSource.File), (photos[0].Taken, photos[0].DateFrom));
        Assert.Null(Photos.DateInName("DSC_20241399.jpg"));
        Assert.Null(Photos.DateInName("1202405129.jpg"));
    }

    [Fact] public void Sorting_never_overwrites_and_can_be_undone()
    {
        var undo = _temp.At("undo.json");
        var root = _temp.At("p");
        _temp.Write(@"p\a_20240512.mp4", 10, 1); _temp.Write(@"p\sub\a_20240512.mp4", 20, 2);
        Assert.Single(Photos.Scan(root, false).Photos); // subfolders only when asked
        var month = Path.GetDirectoryName(Photos.Plan(Photos.Scan(root, false).Photos, root)[0].To)!;
        Assert.StartsWith(Path.Combine(root, "2024", "05 "), month);
        Directory.CreateDirectory(month);
        File.WriteAllText(Path.Combine(month, "a_20240512.mp4"), "already here");
        var moves = Photos.Plan(Photos.Scan(root, true).Photos, root);
        Assert.Equal(2, moves.Count);
        Assert.Equal(2, Photos.Sort(moves, undo));
        Assert.Equal(3, Directory.GetFiles(month).Length);
        Assert.Equal("already here", File.ReadAllText(Path.Combine(month, "a_20240512.mp4")));
        Assert.Empty(Photos.Plan(Photos.Scan(root, true).Photos, root)); // a second run has nothing to do
        Assert.Equal(0, Photos.Undo(undo));
        Assert.Equal(10, new FileInfo(_temp.At("p", "a_20240512.mp4")).Length);
        Assert.Equal(20, new FileInfo(_temp.At("p", "sub", "a_20240512.mp4")).Length);
        Assert.Single(Directory.GetFiles(month)); // the file that was there first stays
        Assert.False(File.Exists(undo));
    }

    [Fact] public void Similar_and_blurry_photos_are_found()
    {
        using var scene = Scene(1);
        using var small = new Mat();
        using var blurred = new Mat();
        using var other = Scene(2);
        Cv2.Resize(scene, small, new Size(900, 600));
        Cv2.GaussianBlur(other, blurred, new Size(0, 0), 12);
        Save(small, "small.jpg"); Save(scene, "original.jpg"); Save(blurred, "shaky.jpg"); using (var third = Scene(3)) Save(third, "different.jpg");
        using (var plain = new Mat(800, 1200, MatType.CV_8UC3, Scalar.White)) { Save(plain, "plain1.png"); Save(plain, "plain2.png"); }
        var photos = Photos.Scan(_temp.Path, false).Photos;
        var group = Assert.Single(Photos.Similar(photos));
        Assert.Equal(["original.jpg", "small.jpg"], group.Select(p => p.Name));
        Assert.Equal("shaky.jpg", Assert.Single(Photos.Blurry(photos)).Name);
    }

    [Fact] public void Whole_drives_are_refused() => Assert.Throws<InvalidOperationException>(() => Photos.Scan(@"C:\", true));

    [Fact] public void History_lists_are_counted_and_cleared()
    {
        // A stand-in registry root, so the real history on this PC is never touched.
        var name = @"Software\SPrimePC-test-" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(name);
        try
        {
            const string explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer\";
            using (var run = root.CreateSubKey(explorer + "RunMRU")) { run.SetValue("a", @"cmd\1"); run.SetValue("b", @"calc\1"); run.SetValue("MRUList", "ab"); }
            using (var save = root.CreateSubKey(explorer + @"ComDlg32\OpenSavePidlMRU\pdf")) { save.SetValue("0", new byte[4]); save.SetValue("MRUListEx", new byte[8]); }
            using (var typed = root.CreateSubKey(explorer + "TypedPaths")) typed.SetValue("url1", @"C:\x");
            Assert.Equal((2, 1), (History.Count(HistoryKind.Run, root), History.Count(HistoryKind.OpenSave, root)));
            Assert.True(History.Clear(HistoryKind.Run, root));
            Assert.True(History.Clear(HistoryKind.OpenSave, root));
            Assert.Equal((0, 0), (History.Count(HistoryKind.Run, root), History.Count(HistoryKind.OpenSave, root)));
            Assert.Equal(1, History.Count(HistoryKind.Typed, root)); // only what was chosen
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(name); }
    }

    [Fact] public async Task Internet_use_is_read_from_windows()
    {
        List<AppTraffic>? early = null;
        var apps = await Internet.Usage(DateTimeOffset.Now.AddDays(-7), e => early = e);
        Assert.NotNull(early);
        Assert.True(early.Sum(a => a.Total) <= apps.Sum(a => a.Total));
        Assert.NotEmpty(apps);
        Assert.Equal(apps.Count, apps.Select(a => a.Name.ToLowerInvariant()).Distinct().Count());
        Assert.Equal(apps.OrderByDescending(a => a.Total).Select(a => a.Name), apps.Select(a => a.Name));
        Internet.Connected(); // must not throw
        var drives = new Dictionary<string, string> { [@"\Device\HarddiskVolume3"] = "C:" };
        Assert.Equal("notepad", Internet.Describe(@"\device\harddiskvolume3\windows\system32\notepad.exe", "", 1, 2, drives).Program);
        Assert.Equal("nothing", Internet.Describe(@"\device\harddiskvolume9\x\nothing.exe", "", 1, 2, drives).Name);
    }

    sealed class FakeServer(HttpStatusCode code) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(20, ct);
            var size = request.RequestUri!.Query.Contains("25000000") ? 1_000_000 : 0;
            return new(code) { Content = new ByteArrayContent(new byte[size]) };
        }
    }

    [Fact] public async Task Speed_test_measures_and_reports_a_blocked_server()
    {
        var result = await Internet.TestSpeed(handler: new FakeServer(HttpStatusCode.OK), seconds: 1);
        Assert.True(result is { DownMbps: > 1, UpMbps: > 1, DelayMs: > 5 });
        await Assert.ThrowsAsync<HttpRequestException>(() => Internet.TestSpeed(handler: new FakeServer(HttpStatusCode.Forbidden), seconds: 1));
    }
}
