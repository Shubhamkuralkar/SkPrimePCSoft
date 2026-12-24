using System.Windows;
using SPrimePC.Core.Security;

namespace SPrimePC.App;

public partial class App : Application
{
    Mutex? _single;
    EventWaitHandle? _show;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Helper modes: no window, just an exit code.
        if (e.Args.FirstOrDefault() == DriveAcl.Argument) { Shutdown(DriveAcl.Run(e.Args)); return; }
        if (e.Args.FirstOrDefault() == Core.Tools.AdminTask.Argument) { Shutdown(Core.Tools.AdminTask.Perform(e.Args)); return; }
        if (e.Args.Contains("--has-locks")) { Shutdown(new Locker(Locker.DefaultPath).Items.Count > 0 ? 1 : 0); return; }

        if (e.Args.Contains("--self-test")) { Shutdown(SelfTest()); return; }

        _single = new Mutex(true, @"Local\SPrimePC.Single", out var first);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SPrimePC.Show");
#if DEBUG
        first |= e.Args.Contains("--screenshots"); // may run beside an installed copy
#endif
        if (!first) { _show.Set(); Shutdown(); return; }

        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            Dialog.Error(x.Exception);
        };
        try
        {
            AppState.Load();
        }
        catch (Exception x)
        {
            MessageBox.Show(x.Message, "SPrimePC could not start", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        ThemeManager.Apply(AppState.Settings.Theme, AppState.Settings.Accent);
        var window = new MainWindow();
        MainWindow = window;
#if DEBUG
        if (Array.IndexOf(e.Args, "--screenshots") is >= 0 and var i) { _ = Screenshots.Run(window, e.Args[i + 1], e.Args.Contains("--quick")); return; }
#endif
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(window.Open), null, -1, false);
        if (e.Args.Contains("--tray") && AppState.Vault is not null) window.StartHidden(); else window.Open();
    }

    /// <summary>Checks that an installed copy has everything face and voice unlock need. Opens no camera or microphone.</summary>
    static int SelfTest()
    {
        try { using var face = new FaceEngine(AppPaths.Models); } catch (Exception) { return 10; }
        try { using var voice = new VoiceEngine(AppPaths.Models); voice.Embed(new byte[VoiceEngine.SampleRate * 4]); } catch (Exception) { return 11; }
        if (!Core.Tools.LookAlikes.CanCompareVideos()) return 13;
        return VoiceEngine.Recognizer is null ? 12 : 0;
    }
}
