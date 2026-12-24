using System.Runtime.InteropServices;
using SPrimePC.Core.Tools;

namespace SPrimePC.App;

/// <summary>Tells at once when the user switches to another app, so a sleeping app wakes without a delay.</summary>
public sealed class ForegroundWatcher : IDisposable
{
    delegate void Callback(IntPtr hook, uint kind, IntPtr window, int item, int child, uint thread, uint time);
    readonly Callback _callback; // kept here, because Windows holds on to it
    readonly IntPtr _hook;

    public ForegroundWatcher(Action<int> switched)
    {
        _callback = (_, _, _, _, _, _, _) => switched(AppUsage.FrontProcess());
        _hook = SetWinEventHook(3, 3, IntPtr.Zero, _callback, 0, 0, 2);
    }

    public void Dispose() => UnhookWinEvent(_hook);

    [DllImport("user32")] static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, Callback callback, uint process, uint thread, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr hook);
}
