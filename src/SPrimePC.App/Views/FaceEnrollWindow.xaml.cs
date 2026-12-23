using System.Windows;
using SPrimePC.Core.Security;

namespace SPrimePC.App.Views;

public partial class FaceEnrollWindow : Window
{
    readonly CancellationTokenSource _stop = new();
    long _last;
    float _side;

    public List<float[]> Samples { get; } = [];

    public FaceEnrollWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.StyleTitleBar(this);
        Closed += (_, _) => _stop.Cancel();
        Loaded += async (_, _) =>
        {
            try
            {
                await Camera.Run((picture, sample) => { Picture.Source = picture; return Take(sample); }, _stop.Token);
                if (Samples.Count == 7) DialogResult = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Dialog.Error(e); if (IsVisible) Close(); }
        };
    }

    /// <summary>3 samples facing forward, 2 turned one way, 2 turned the other way.</summary>
    bool Take(FaceSample? face)
    {
        var n = Samples.Count;
        Hint.Text = n < 3 ? "Look straight at the camera" : n < 5 ? "Turn your head a little to one side" : "Now turn to the other side";
        if (face is null || Environment.TickCount64 - _last < 350) return false;
        var fits = n < 3 ? Math.Abs(face.Yaw) < 0.13 : n < 5 ? Math.Abs(face.Yaw) is > 0.17f and < 0.6f && (n == 3 || Math.Sign(face.Yaw) == _side)
            : Math.Abs(face.Yaw) is > 0.17f and < 0.6f && Math.Sign(face.Yaw) == -_side;
        // Every sample must be the same person as the first one.
        if (!fits || (n > 0 && Similarity.Best(Samples, face.Embedding) < FaceEngine.MatchLimit)) return false;
        if (n == 3) _side = Math.Sign(face.Yaw);
        Samples.Add(face.Embedding);
        Bar.Value = Samples.Count;
        _last = Environment.TickCount64;
        return Samples.Count == 7;
    }
}
