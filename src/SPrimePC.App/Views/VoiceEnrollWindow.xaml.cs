using System.Windows;
using System.Windows.Controls;
using SPrimePC.Core.Security;

namespace SPrimePC.App.Views;

public partial class VoiceEnrollWindow : Window
{
    readonly CancellationTokenSource _stop = new();

    public List<float[]> Samples { get; } = [];
    public string PhraseText { get; private set; } = "";

    public VoiceEnrollWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.StyleTitleBar(this);
        Loaded += (_, _) => Phrase.Focus();
        Closed += (_, _) => _stop.Cancel();
    }

    void Say(string text, bool bad = false)
    {
        Hint.Text = text;
        Hint.SetResourceReference(TextBlock.ForegroundProperty, bad ? "Danger" : "Text");
    }

    async void RecordClick(object sender, RoutedEventArgs e)
    {
        PhraseText = string.Join(' ', Phrase.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (VoiceEngine.CheckPhrase(PhraseText) is { } problem) { Say(problem, true); return; }
        RecordButton.IsEnabled = Phrase.IsEnabled = false;
        try
        {
            Say("Getting ready");
            var engine = await AppState.Voice();
            Say($"Say now: \"{PhraseText}\"");
            var sound = await VoiceEngine.RecordAsync(new Progress<double>(v => Level.Value = v), _stop.Token);
            Say("Checking");
            var (heard, print) = await Task.Run(() => VoiceEngine.HeardPhrase(sound, PhraseText) ? (true, engine.Embed(sound)) : (false, []), _stop.Token);
            if (!heard) Say("The phrase wasn't clear. Speak a little louder and try again, or choose different words.", true);
            else if (Samples.Count > 0 && Similarity.Best(Samples, print) < VoiceEngine.MatchLimit) Say("That sounded different from before. Try again in your normal voice.", true);
            else
            {
                Samples.Add(print);
                if (Samples.Count == 3) { DialogResult = true; return; }
                Say("Good. Now say it again.");
                RecordButton.Content = $"Record ({Samples.Count + 1} of 3)";
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception x) { Say(x.Message, true); }
        Level.Value = 0;
        RecordButton.IsEnabled = true;
        Phrase.IsEnabled = Samples.Count == 0; // every recording has to be the same phrase
    }
}
