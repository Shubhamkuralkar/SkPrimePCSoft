using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using SPrimePC.Core.Security;

namespace SPrimePC.App;

public static class Camera
{
    static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Shows camera frames until the callback returns true or the token is cancelled. Nothing is saved.</summary>
    public static async Task Run(Func<BitmapSource, FaceSample?, bool> onFrame, CancellationToken ct)
    {
        var engine = await AppState.Face();
        await Gate.WaitAsync(ct); // a previous scan must release the camera first
        try
        {
            await Task.Run(async () =>
            {
                using var camera = new VideoCapture(0, VideoCaptureAPIs.DSHOW);
                if (!camera.IsOpened())
                    throw new InvalidOperationException("The camera could not be opened. Check the camera cover, close other apps using it, and allow camera access in Windows Settings.");
                using var frame = new Mat();
                var misses = 0;
                while (!ct.IsCancellationRequested)
                {
                    if (!camera.Read(frame) || frame.Empty())
                    {
                        if (++misses > 50) throw new InvalidOperationException("The camera stopped sending pictures.");
                        await Task.Delay(40, ct);
                        continue;
                    }
                    misses = 0;
                    var sample = engine.Read(frame);
                    var picture = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr24, null,
                        frame.Data, (int)(frame.Step() * frame.Height), (int)frame.Step());
                    picture.Freeze();
                    if (await Application.Current.Dispatcher.InvokeAsync(() => !ct.IsCancellationRequested && onFrame(picture, sample))) return;
                }
            }, ct);
        }
        finally { Gate.Release(); }
    }
}
