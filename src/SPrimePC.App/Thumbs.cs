using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SPrimePC.App;

public static class Thumbs
{
    /// <summary>A small copy of a picture (or the full size when the width is 0), or null when it can't be read. Safe to call from any thread.</summary>
    public static ImageSource? Load(string path, int width, int turn = 0)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = width;
            image.Rotation = turn switch { 90 => Rotation.Rotate90, 180 => Rotation.Rotate180, 270 => Rotation.Rotate270, _ => Rotation.Rotate0 };
            image.StreamSource = file;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException) { return null; }
    }
}
