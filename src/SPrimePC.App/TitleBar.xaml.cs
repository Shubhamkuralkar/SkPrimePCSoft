using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace SPrimePC.App;

/// <summary>The bar at the top of the main window, with minimise, maximise and close buttons in the colours of the theme.</summary>
public partial class TitleBar : UserControl
{
    const int MaxButtonHit = 9; // HTMAXBUTTON
    Window _window = null!;
    bool _pressed;

    public TitleBar() => InitializeComponent();

    /// <summary>Call once the window has a handle.</summary>
    public void Attach(Window window)
    {
        _window = window;
        HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)!.AddHook(Hook);
        window.StateChanged += (_, _) => Fit();
        window.DpiChanged += (_, _) => Fit();
        Fit();
    }

    void Fit()
    {
        var full = _window.WindowState == WindowState.Maximized;
        MaxButton.Tag = Resources[full ? "RestoreShape" : "MaximizeShape"];
        AutomationProperties.SetName(MaxButton, full ? "Restore" : "Maximise");
        // Windows lets a maximised window stick out past the screen by the width of its frame.
        var dpi = VisualTreeHelper.GetDpi(_window);
        var frame = GetSystemMetricsForDpi(32, (uint)dpi.PixelsPerInchX) + GetSystemMetricsForDpi(92, (uint)dpi.PixelsPerInchX);
        ((FrameworkElement)_window.Content).Margin = new Thickness(full ? frame / dpi.DpiScaleX : 0);
    }

    void MinClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(_window);
    void CloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(_window);
    void MaxClick(object sender, RoutedEventArgs e)
    {
        if (_window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(_window); else SystemCommands.MaximizeWindow(_window);
    }

    void CloseTip(object sender, ToolTipEventArgs e) =>
        CloseButton.ToolTip = AppState.Settings.CloseToTray && AppState.Vault is not null ? "Close and lock. SPrimePC keeps running beside the clock." : "Close";

    /// <summary>Windows 11 shows its window layouts only over a button it knows is "maximise". It then also takes the mouse away from WPF, so hover and click are handled here.</summary>
    IntPtr Hook(IntPtr handle, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        switch (message)
        {
            case 0x84: // where is the mouse?
                var at = MaxButton.PointFromScreen(new Point((short)((long)l & 0xFFFF), (short)((long)l >> 16 & 0xFFFF)));
                var over = MaxButton.IsVisible && new Rect(MaxButton.RenderSize).Contains(at);
                Highlight(over, handle);
                if (!over) { _pressed = false; break; }
                handled = true;
                return MaxButtonHit;
            case 0x2A2: Highlight(false, handle); _pressed = false; break; // the mouse left
            case 0xA1 or 0xA3 when w == MaxButtonHit: handled = _pressed = true; break;
            case 0xA2 when w == MaxButtonHit:
                handled = true;
                if (_pressed) MaxClick(this, new());
                _pressed = false;
                break;
        }
        return IntPtr.Zero;
    }

    bool _hot;

    void Highlight(bool on, IntPtr handle)
    {
        if (_hot == on) return;
        _hot = on;
        if (MaxButton.Template.FindName("B", MaxButton) is Border b)
            if (on) b.SetResourceReference(Border.BackgroundProperty, "Line"); else b.Background = Brushes.Transparent;
        if (!on) return;
        var track = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = 0x12, hwndTrack = handle }; // tell us when it leaves
        TrackMouseEvent(ref track);
    }

    [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize, dwFlags; public IntPtr hwndTrack; public int dwHoverTime; }
    [DllImport("user32")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT track);
    [DllImport("user32")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
