using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace SPrimePC.Core.Security;

/// <param name="Yaw">Head turn: about 0 when facing the camera, negative or positive when turned.</param>
public sealed record FaceSample(Rect Box, float[] Embedding, float Yaw);

/// <summary>Finds a face in a picture and turns it into numbers that can be compared. Runs fully offline.</summary>
public sealed class FaceEngine : IDisposable
{
    // OpenCV's recommended limit for this model is 0.363. Stricter here, because this guards files.
    public const float MatchLimit = 0.45f;

    // Where the eyes, nose and mouth corners must land in the 112x112 picture the model was trained on.
    static readonly Point2f[] Template =
        [new(38.2946f, 51.6963f), new(73.5318f, 51.5014f), new(56.0252f, 71.7366f), new(41.5493f, 92.3655f), new(70.7299f, 92.2041f)];

    readonly string _detectorPath;
    readonly Net _recognizer;
    FaceDetectorYN? _detector;
    Size _detectorSize;

    public FaceEngine(string modelFolder)
    {
        _detectorPath = Path.Combine(modelFolder, "face_detect.onnx");
        _recognizer = CvDnn.ReadNetFromOnnx(Path.Combine(modelFolder, "face_recog.onnx"))
                      ?? throw new InvalidDataException("The face model could not be loaded.");
    }

    /// <summary>Returns null unless exactly one clear face is visible.</summary>
    public FaceSample? Read(Mat picture)
    {
        using var small = new Mat();
        var scale = Math.Min(1.0, 640.0 / Math.Max(picture.Width, picture.Height));
        Cv2.Resize(picture, small, new Size((int)(picture.Width * scale), (int)(picture.Height * scale)));
        if (_detector is null || _detectorSize != small.Size())
        {
            _detector?.Dispose();
            _detectorSize = small.Size();
            _detector = FaceDetectorYN.Create(_detectorPath, "", _detectorSize, 0.8f, 0.3f, 50, Backend.OPENCV, Target.CPU);
        }
        using var faces = new Mat();
        _detector.Detect(small, faces);
        if (faces.Rows != 1) return null;

        float At(int i) => faces.At<float>(0, i);
        var points = Enumerable.Range(0, 5).Select(i => new Point2f(At(4 + 2 * i), At(5 + 2 * i))).ToArray();
        var eyes = Math.Max(1f, Math.Abs(points[1].X - points[0].X));
        var yaw = (points[2].X - (points[0].X + points[1].X) / 2) / eyes;
        var box = new Rect((int)(At(0) / scale), (int)(At(1) / scale), (int)(At(2) / scale), (int)(At(3) / scale));

        using var from = InputArray.Create(points);
        using var to = InputArray.Create(Template);
        using var transform = Cv2.EstimateAffinePartial2D(from, to, method: RobustEstimationAlgorithms.LMEDS);
        if (transform is null || transform.Empty()) return null;
        using var aligned = new Mat();
        Cv2.WarpAffine(small, aligned, transform, new Size(112, 112));
        using var blob = CvDnn.BlobFromImage(aligned, 1, new Size(112, 112), new Scalar(), true, false);
        _recognizer.SetInput(blob);
        using var output = _recognizer.Forward();
        output.GetArray(out float[] embedding);
        return new FaceSample(box, embedding, yaw);
    }

    public void Dispose() { _detector?.Dispose(); _recognizer.Dispose(); }
}

public static class Similarity
{
    public static float Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0 : (float)(dot / Math.Sqrt(na * nb));
    }

    public static float Best(IEnumerable<float[]> enrolled, float[] sample) =>
        enrolled.Select(e => Cosine(e, sample)).DefaultIfEmpty(0).Max();
}

/// <summary>Collects matching frames. With the head-turn check on, a flat still photo is not enough.</summary>
public sealed class FaceUnlockSession(IReadOnlyList<float[]> enrolled, bool needsHeadTurn)
{
    const int NeededFrames = 4;
    const float NeededTurn = 0.22f;

    int _matches;
    float _minYaw = float.MaxValue, _maxYaw = float.MinValue;

    public bool Unlocked { get; private set; }
    public string Hint { get; private set; } = "Look at the camera";

    public bool Process(FaceSample? sample)
    {
        if (sample is null) { Reset("Look at the camera"); return false; }
        if (Similarity.Best(enrolled, sample.Embedding) < FaceEngine.MatchLimit)
        {
            Reset("Face not recognised");
            return false;
        }
        _matches++;
        _minYaw = Math.Min(_minYaw, sample.Yaw);
        _maxYaw = Math.Max(_maxYaw, sample.Yaw);
        var turned = !needsHeadTurn || _maxYaw - _minYaw >= NeededTurn;
        Hint = turned ? "Hold still" : "Now turn your head slowly to one side";
        return Unlocked = _matches >= NeededFrames && turned;
    }

    void Reset(string hint)
    {
        // One missed frame during a turn is normal, so progress drops instead of vanishing.
        _matches = Math.Max(0, _matches - 1);
        if (_matches == 0) { _minYaw = float.MaxValue; _maxYaw = float.MinValue; }
        Hint = hint;
    }
}
