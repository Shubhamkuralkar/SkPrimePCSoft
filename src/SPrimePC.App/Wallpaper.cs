using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SPrimePC.App;

/// <summary>The user's own picture behind the app. A copy is kept, so moving or deleting the original changes nothing.</summary>
public static class Wallpaper
{
    const int MaxWidth = 2560;
    static string File => Path.Combine(AppPaths.Data, "wallpaper.jpg");

    public static readonly (string Name, double Strength)[] Levels = [("Soft", 0.2), ("Medium", 0.35), ("Strong", 0.55)];

    public static bool On => System.IO.File.Exists(File);
    /// <summary>How much of the picture shows through the theme colour. 0 without a wallpaper.</summary>
    public static double Strength => On ? Levels[Math.Clamp(AppState.Settings.WallpaperLevel, 0, Levels.Length - 1)].Strength : 0;

    public static ImageSource? Load() => On ? Thumbs.Load(File, 0) : null;

    /// <returns>False when the file isn't a picture that Windows can read. The current wallpaper then stays.</returns>
    public static bool Set(string path)
    {
        int width, turn = 0;
        try
        {
            using var file = System.IO.File.OpenRead(path);
            var frame = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            width = frame.PixelWidth;
            try { turn = (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort o ? o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 } : 0; }
            catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException or IOException) { /* this format has no camera details */ }
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException) { return false; }
        if (Thumbs.Load(path, Math.Min(width, MaxWidth), turn) is not BitmapSource picture) return false;
        Directory.CreateDirectory(AppPaths.Data);
        var temp = File + ".tmp";
        using (var copy = System.IO.File.Create(temp))
            new JpegBitmapEncoder { QualityLevel = 90, Frames = { BitmapFrame.Create(picture) } }.Save(copy);
        System.IO.File.Move(temp, File, true);
        return true;
    }

    public static void Remove() => System.IO.File.Delete(File);
}
