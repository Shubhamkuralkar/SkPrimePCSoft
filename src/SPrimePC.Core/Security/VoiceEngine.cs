using System.Globalization;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using NAudio.Wave;
using SherpaOnnx;

namespace SPrimePC.Core.Security;

public sealed record VoiceCheck(bool PhraseOk, float Similarity)
{
    public bool Matches => PhraseOk && Similarity >= VoiceEngine.MatchLimit;
}

/// <summary>Checks both what was said (secret phrase) and who said it (voice print). Runs fully offline.</summary>
public sealed class VoiceEngine : IDisposable
{
    public const int SampleRate = 16000;
    public const float MatchLimit = 0.55f;
    const float PhraseConfidence = 0.5f;

    readonly SpeakerEmbeddingExtractor _extractor;

    public VoiceEngine(string modelFolder)
    {
        var model = Path.Combine(modelFolder, "voice.onnx");
        if (!File.Exists(model)) throw new FileNotFoundException("The voice model is missing.", model);
        _extractor = new SpeakerEmbeddingExtractor(new SpeakerEmbeddingExtractorConfig { Model = model, NumThreads = 2, Provider = "cpu" });
    }

    public static RecognizerInfo? Recognizer => SpeechRecognitionEngine.InstalledRecognizers()
        .OrderByDescending(r => r.Culture.Name == CultureInfo.CurrentCulture.Name)
        .FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en");

    public static string? CheckPhrase(string phrase)
    {
        var words = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 3) return "Use at least 3 English words.";
        return words.All(w => w.All(c => char.IsAsciiLetter(c) || c == '\'')) ? null : "Use only English letters.";
    }

    /// <summary>Records until you stop speaking (or 7 seconds pass). Returns 16-bit mono sound.</summary>
    public static async Task<byte[]> RecordAsync(IProgress<double>? level = null, CancellationToken ct = default)
    {
        if (WaveIn.DeviceCount == 0) throw new InvalidOperationException("No microphone was found.");
        using var mic = new WaveIn { WaveFormat = new WaveFormat(SampleRate, 16, 1), BufferMilliseconds = 50 };
        var sound = new MemoryStream();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        double spoken = 0, silence = 0, total = 0;
        mic.DataAvailable += (_, e) =>
        {
            if (done.Task.IsCompleted) return;
            sound.Write(e.Buffer, 0, e.BytesRecorded);
            var volume = Volume(e.Buffer.AsSpan(0, e.BytesRecorded));
            level?.Report(Math.Min(1, volume * 8));
            var seconds = e.BytesRecorded / 2.0 / SampleRate;
            total += seconds;
            if (volume > 0.012) { spoken += seconds; silence = 0; } else silence += seconds;
            if (total > 7 || (spoken > 0.6 && silence > 0.9)) done.TrySetResult();
        };
        mic.RecordingStopped += (_, e) => { if (e.Exception is not null) done.TrySetException(e.Exception); };
        using var cancel = ct.Register(() => done.TrySetCanceled(ct));
        mic.StartRecording();
        try { await done.Task; } finally { mic.StopRecording(); }
        return sound.ToArray();
    }

    static double Volume(ReadOnlySpan<byte> pcm)
    {
        double sum = 0;
        for (var i = 0; i + 1 < pcm.Length; i += 2) { var s = BitConverter.ToInt16(pcm[i..]) / 32768.0; sum += s * s; }
        return pcm.Length < 2 ? 0 : Math.Sqrt(sum / (pcm.Length / 2));
    }

    public float[] Embed(byte[] pcm)
    {
        var samples = new float[pcm.Length / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
        using var stream = _extractor.CreateStream();
        stream.AcceptWaveform(SampleRate, samples);
        stream.InputFinished();
        if (!_extractor.IsReady(stream)) throw new InvalidOperationException("That was too short. Please say the whole phrase.");
        return _extractor.Compute(stream);
    }

    /// <summary>True when the recording contains the phrase and not something else.</summary>
    public static bool HeardPhrase(byte[] pcm, string phrase)
    {
        var info = Recognizer ?? throw new InvalidOperationException("Windows English speech recognition is not installed.");
        using var engine = new SpeechRecognitionEngine(info);
        engine.LoadGrammar(new Grammar(new GrammarBuilder(phrase) { Culture = info.Culture }) { Name = "phrase", Weight = 1f, Priority = 1 });
        // Free dictation competes with the phrase, so other sentences are not squeezed into a false match.
        engine.LoadGrammar(new DictationGrammar { Name = "other", Weight = 0.5f });
        engine.SetInputToAudioStream(new MemoryStream(pcm), new SpeechAudioFormatInfo(SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        var heard = false;
        using var finished = new ManualResetEventSlim();
        engine.SpeechRecognized += (_, e) => heard |= e.Result.Confidence >= PhraseConfidence &&
            (e.Result.Grammar.Name == "phrase" || string.Equals(e.Result.Text, phrase, StringComparison.OrdinalIgnoreCase));
        engine.RecognizeCompleted += (_, _) => finished.Set(); // raised at the end of the recording
        engine.RecognizeAsync(RecognizeMode.Multiple);
        if (!finished.Wait(TimeSpan.FromSeconds(15))) engine.RecognizeAsyncCancel();
        return heard;
    }

    public VoiceCheck Check(byte[] pcm, BiometricData enrolled)
    {
        var phrase = HeardPhrase(pcm, enrolled.VoicePhrase);
        return new VoiceCheck(phrase, phrase ? Similarity.Best(enrolled.Voice, Embed(pcm)) : 0);
    }

    public void Dispose() => _extractor.Dispose();
}
