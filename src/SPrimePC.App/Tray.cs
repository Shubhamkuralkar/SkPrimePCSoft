using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace SPrimePC.App;

/// <summary>The icon beside the clock. Talks to Windows directly, because Windows Forms would add 30 MB for this alone.</summary>
public sealed class Tray : IDisposable
{
    const int Callback = 0x8001;
    readonly HwndSource _window = new(new HwndSourceParameters("SPrimePC tray") { WindowStyle = 0, Width = 0, Height = 0 });
    readonly (string Text, Action Run)[] _menu;
    readonly Action _open;
    readonly IntPtr _icon;
    // Windows sends this when the taskbar restarts, for example after Explorer crashed. The icon has to be added again then.
    readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

    public Tray(Action open, params (string Text, Action Run)[] menu)
    {
        (_open, _menu) = (open, menu);
        ExtractIconEx(Environment.ProcessPath!, 0, IntPtr.Zero, out _icon, 1);
        _window.AddHook(Hook);
        Add();
    }

    NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _window.Handle, uID = 1, uFlags = flags, uCallbackMessage = Callback, hIcon = _icon,
        szTip = "SPrimePC", szInfo = "", szInfoTitle = "", uVersion = 4
    };

    /// <summary>False when there is no taskbar yet; it is then added once the taskbar starts.</summary>
    public bool Added { get; private set; }

    void Add()
    {
        var data = Data(1 | 2 | 4 | 0x80); // message, icon, tip, show tip
        Added = Shell_NotifyIcon(0, ref data);
        Shell_NotifyIcon(4, ref data);
    }

    /// <returns>False when Windows did not accept it.</returns>
    public bool Notify(string text)
    {
        var data = Data(0x10);
        data.szInfoTitle = "SPrimePC";
        data.szInfo = text.Length > 255 ? text[..254] + "…" : text;
        data.dwInfoFlags = 1;
        return Shell_NotifyIcon(1, ref data);
    }

    IntPtr Hook(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message == _taskbarCreated) Add();
        if (message != Callback) return IntPtr.Zero;
        handled = true;
        switch ((int)l & 0xFFFF)
        {
            case 0x203 or 0x401 or 0x405: _open(); break; // double-click, Enter key, click on a message
            case 0x7B: ShowMenu(); break;
        }
        return IntPtr.Zero;
    }

    void ShowMenu()
    {
        var menu = CreatePopupMenu();
        for (var i = 0; i < _menu.Length; i++) AppendMenu(menu, 0, i + 1, _menu[i].Text);
        GetCursorPos(out var at);
        SetForegroundWindow(_window.Handle); // without this the menu stays open after a click elsewhere
        var chosen = TrackPopupMenu(menu, 0x100 | 2, at.X, at.Y, 0, _window.Handle, IntPtr.Zero);
        DestroyMenu(menu);
        if (chosen > 0) _menu[chosen - 1].Run();
    }

    public void Dispose()
    {
        var data = Data(0);
        Shell_NotifyIcon(2, ref data);
        _window.Dispose();
        DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public int cbSize; public IntPtr hWnd; public int uID; public uint uFlags; public int uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int ExtractIconEx(string file, int index, IntPtr large, out IntPtr small, int count);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu, int flags, nint id, string text);
    [DllImport("user32")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32")] static extern int TrackPopupMenu(IntPtr menu, int flags, int x, int y, int reserved, IntPtr window, IntPtr area);
    [DllImport("user32")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32")] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr window);
}
