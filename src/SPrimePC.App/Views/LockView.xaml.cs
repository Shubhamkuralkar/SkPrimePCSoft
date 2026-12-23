using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SPrimePC.Core.Security;

namespace SPrimePC.App.Views;

public partial class LockView : UserControl
{
    const int BiometricTries = 5;

    readonly Action<byte[]> _done;
    readonly KeyVault _vault = AppState.Vault!;
    readonly DispatcherTimer _wait = new() { Interval = TimeSpan.FromSeconds(1) };
    CancellationTokenSource? _scan;
    byte[]? _pinKey;
    bool _faceOk, _voiceOk;
    int _biometricFails;

    bool All => _vault.State.Mode == UnlockMode.AllRequired;
    bool FaceOn => _vault.State.FaceEnabled;
    bool VoiceOn => _vault.State.VoiceEnabled;

    public LockView(Action<byte[]> done)
    {
        _done = done;
        InitializeComponent();
        _wait.Tick += (_, _) => ShowWait();
        Loaded += (_, _) => { Pin.Focus(); ShowWait(); };
        Unloaded += (_, _) => Stop();
        Refresh();
    }

    void Refresh()
    {
        var blocked = !All && _biometricFails >= BiometricTries;
        PinRow.Visibility = _pinKey is null ? Visibility.Visible : Visibility.Collapsed;
        FaceButton.Visibility = FaceOn && !_faceOk && !blocked ? Visibility.Visible : Visibility.Collapsed;
        VoiceButton.Visibility = VoiceOn && !_voiceOk && !blocked ? Visibility.Visible : Visibility.Collapsed;
        if (!FaceOn && !VoiceOn) Intro.Text = "Enter your PIN or password.";
        else if (!All) Intro.Text = blocked ? "Too many tries. Enter your PIN or password." : "Enter your PIN, or use another way below.";
        else
        {
            var left = new List<string>();
            if (_pinKey is null) left.Add("PIN");
            if (FaceOn && !_faceOk) left.Add("face");
            if (VoiceOn && !_voiceOk) left.Add("voice");
            Intro.Text = "Still needed: " + string.Join(", ", left);
        }
    }

    /// <summary>Called when the window is brought up, so the camera never starts while the app is hidden.</summary>
    public void Opened()
    {
        Pin.Focus();
        if (AppState.Settings.ScanFaceOnOpen && FaceOn && !_faceOk && _scan is null) FaceClick(this, new RoutedEventArgs());
    }

    public void Stop() { _scan?.Cancel(); _wait.Stop(); }

    void Say(string text, bool bad = false)
    {
        Status.Text = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, bad ? "Danger" : "Muted");
    }

    void ShowWait()
    {
        var left = _vault.RetryAfter;
        PinButton.IsEnabled = Pin.IsEnabled = left == TimeSpan.Zero;
        if (left > TimeSpan.Zero)
        {
            Say($"Too many wrong tries. Wait {(left.TotalSeconds < 90 ? $"{Math.Ceiling(left.TotalSeconds)} seconds" : $"{Math.Ceiling(left.TotalMinutes)} minutes")}.", true);
            _wait.Start();
        }
        else if (_wait.IsEnabled) { _wait.Stop(); Say(""); Pin.Focus(); }
    }

    async void PinClick(object sender, RoutedEventArgs e)
    {
        var pin = Pin.Password;
        if (pin.Length == 0) return;
        PinButton.IsEnabled = false;
        var result = await Task.Run(() => _vault.UnlockWithPin(pin));
        PinButton.IsEnabled = true;
        Pin.Clear();
        if (!result.Success)
        {
            Say("That PIN is not right.", true);
            ShowWait();
            Pin.Focus();
            return;
        }
        _pinKey = result.MasterKey;
        Say("");
        Progress();
    }

    void Progress()
    {
        if (!All)
        {
            var key = _pinKey ?? (_faceOk || _voiceOk ? _vault.UnlockWithBiometrics() : null);
            if (key is not null) { Stop(); _done(key); return; }
            _faceOk = _voiceOk = false;
            Say("Windows could not release the key. Enter your PIN instead.", true);
        }
        else if (_pinKey is not null && (!FaceOn || _faceOk) && (!VoiceOn || _voiceOk)) { Stop(); _done(_pinKey); return; }
        Refresh();
    }

    async Task Scan(Func<CancellationToken, Task<bool>> scan, string failure)
    {
        _scan?.Cancel();
        var mine = _scan = new CancellationTokenSource();
        FaceButton.IsEnabled = VoiceButton.IsEnabled = false;
        try
        {
            var ok = await scan(mine.Token);
            if (mine.IsCancellationRequested) return;
            if (ok) { _biometricFails = 0; Say(""); Progress(); }
            else { _biometricFails++; Say(failure, true); Refresh(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Say(e.Message, true); }
        finally
        {
            if (_scan == mine) _scan = null;
            FaceButton.IsEnabled = VoiceButton.IsEnabled = true;
            CameraBox.Visibility = Level.Visibility = Visibility.Collapsed;
            Picture.Source = null;
        }
    }

    async void FaceClick(object sender, RoutedEventArgs e) => await Scan(async ct =>
    {
        Say("Starting the camera");
        var session = new FaceUnlockSession(_vault.Biometrics.Face, _vault.State.FaceNeedsHeadTurn);
        var until = DateTime.UtcNow.AddSeconds(60); // reset below once the first picture arrives
        var started = false;
        await Camera.Run((picture, sample) =>
        {
            if (!started) { started = true; until = DateTime.UtcNow.AddSeconds(20); CameraBox.Visibility = Visibility.Visible; }
            Picture.Source = picture;
            var ok = session.Process(sample);
            Say(session.Hint);
            return ok || DateTime.UtcNow > until;
        }, ct);
        if (session.Unlocked) _faceOk = true;
        return session.Unlocked;
    }, "Your face was not recognised. Try again with more light, or use your PIN.");

    async void VoiceClick(object sender, RoutedEventArgs e) => await Scan(async ct =>
    {
        Say("Getting ready");
        var engine = await AppState.Voice();
        Say("Say your secret phrase now");
        Level.Visibility = Visibility.Visible;
        var sound = await VoiceEngine.RecordAsync(new Progress<double>(v => Level.Value = v), ct);
        Level.Visibility = Visibility.Collapsed;
        Say("Checking");
        var ok = (await Task.Run(() => engine.Check(sound, _vault.Biometrics), ct)).Matches;
        if (ok) _voiceOk = true;
        return ok;
    }, "Your voice or phrase did not match. Try again somewhere quiet, or use your PIN.");

    async void ForgotClick(object sender, RoutedEventArgs e)
    {
        Stop();
        if (Dialog.AskText("Use your recovery key", "Type the recovery key you saved when you set up SPrimePC.", "Continue") is not { } typed) return;
        var result = await Task.Run(() => _vault.UnlockWithRecovery(typed));
        if (!result.Success) { Say("That recovery key is not right.", true); ShowWait(); return; }
        if (Dialog.AskNewPin("Choose a new PIN") is not { } pin) return;
        await Task.Run(() => _vault.ChangePin(result.MasterKey!, pin));
        _done(result.MasterKey!);
    }
}
