using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using SPrimePC.Core.Security;
namespace SPrimePC.Tests;

/// <summary>Uses Windows' own computer voices as different speakers. No microphone or camera is opened.</summary>
public class BiometricTests(Xunit.Abstractions.ITestOutputHelper log)
{
    const string Phrase = "open my secret garden";
    static byte[] Say(string voice, string text, int rate = 0)
    {
        using var synth = new SpeechSynthesizer { Rate = rate };
        synth.SelectVoice(voice);
        using var ms = new MemoryStream();
        synth.SetOutputToAudioStream(ms, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synth.Speak(text);
        return ms.ToArray();
    }

    [Fact] public void Voice_needs_right_person_and_right_phrase()
    {
        using var synth = new SpeechSynthesizer();
        var voices = synth.GetInstalledVoices().Where(v => v.VoiceInfo.Culture.TwoLetterISOLanguageName == "en").Select(v => v.VoiceInfo.Name).ToList();
        log.WriteLine(string.Join(", ", voices));
        Assert.True(voices.Count >= 2);
        using var engine = new VoiceEngine(Path.Combine(AppContext.BaseDirectory, "models"));
        var enrolled = new BiometricData { VoicePhrase = Phrase, Voice = [engine.Embed(Say(voices[0], Phrase)), engine.Embed(Say(voices[0], Phrase, 1))] };
        var same = engine.Check(Say(voices[0], Phrase, -1), enrolled);
        var wrongPhrase = engine.Check(Say(voices[0], "please close the window now"), enrolled);
        var others = voices.Skip(1).Select(v => engine.Check(Say(v, Phrase), enrolled)).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew(); VoiceEngine.HeardPhrase(Say(voices[0], Phrase), Phrase); log.WriteLine($"one phrase check: {clock.ElapsedMilliseconds} ms");
        log.WriteLine($"same {same}; wrong phrase {wrongPhrase}; others {string.Join(" ", others)}");
        Assert.True(same.Matches);
        Assert.False(wrongPhrase.PhraseOk);
        Assert.All(others, o => Assert.False(o.Matches));
    }

    static FaceSample Face(float yaw, params float[] v) => new(default, v, yaw);

    [Fact] public void Face_session_wants_a_head_turn_and_the_right_face()
    {
        float[][] me = [[1, 0]];
        var still = new FaceUnlockSession(me, true);
        for (var i = 0; i < 30; i++) Assert.False(still.Process(Face(0.01f, 1, 0)));
        Assert.True(still.Process(Face(0.3f, 1, 0)));

        var stranger = new FaceUnlockSession(me, false);
        for (var i = 0; i < 30; i++) Assert.False(stranger.Process(Face(i % 2, 0, 1)));

        var simple = new FaceUnlockSession(me, false);
        Assert.Equal([false, false, false, true], Enumerable.Range(0, 4).Select(_ => simple.Process(Face(0, 1, 0))));
        Assert.False(new FaceUnlockSession([], false).Process(Face(0, 1, 0)));
    }
}
