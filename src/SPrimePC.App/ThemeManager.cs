using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace SPrimePC.App;

public sealed record Palette(string Name, bool Dark, string Back, string Panel, string Raised, string Line, string Text, string Muted, string Accent);

public static class ThemeManager
{
    public static readonly Palette[] Palettes =
    [
        new("Light",    false, "#F4F5F7", "#FFFFFF", "#ECEEF2", "#D9DCE3", "#1B1F27", "#5D6472", "#2F5FD0"),
        new("Dark",     true,  "#17181B", "#202226", "#2B2E34", "#383C44", "#ECEDEF", "#A2A8B3", "#7AA2FF"),
        new("Midnight", true,  "#0D1326", "#141C35", "#1D2747", "#2B3761", "#E6EAF8", "#9AA6CB", "#8FB0FF"),
        new("Ocean",    true,  "#08212B", "#0E2D3A", "#163C4C", "#21505F", "#E2F1F4", "#93B5BF", "#3FC5CF"),
        new("Forest",   true,  "#131C16", "#1B271F", "#25352A", "#34493B", "#E7EFE8", "#9FB3A4", "#7CC48D"),
        new("Rose",     false, "#FAF3F4", "#FFFFFF", "#F5E6E9", "#E8D0D5", "#2E1A1F", "#7A5B63", "#B8365C")
    ];

    public static readonly (string Name, string? Color)[] Accents =
    [
        ("Default", null), ("Blue", "#3B78E7"), ("Teal", "#159A94"), ("Green", "#3A9A4C"),
        ("Amber", "#D98A15"), ("Red", "#D64545"), ("Pink", "#D4488E"), ("Violet", "#8560DC")
    ];

    public static Palette Current { get; private set; } = Palettes[0];

    static bool WindowsIsDark => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    public static void Apply(string theme, string accent)
    {
        Current = Palettes.FirstOrDefault(p => p.Name == theme) ?? Palettes[WindowsIsDark ? 1 : 0];
        var accentColor = Parse(Accents.FirstOrDefault(a => a.Name == accent).Color ?? Current.Accent);
        var r = Application.Current.Resources;
        void Set(string key, Color color) { var b = new SolidColorBrush(color); b.Freeze(); r[key] = b; }
        Set("Back", Parse(Current.Back)); Set("Panel", Parse(Current.Panel)); Set("Raised", Parse(Current.Raised));
        Set("Line", Parse(Current.Line)); Set("Text", Parse(Current.Text)); Set("Muted", Mix(Parse(Current.Muted), Parse(Current.Text), Math.Min(1, Wallpaper.Strength * 1.8))); // stays readable on a picture
        Set("Accent", accentColor);
        Set("OnAccent", Luminance(accentColor) > 0.36 ? Color.FromRgb(16, 18, 24) : Colors.White);
        Set("AccentSoft", Color.FromArgb(Current.Dark ? (byte)48 : (byte)28, accentColor.R, accentColor.G, accentColor.B));
        Set("Danger", Parse(Current.Dark ? "#FF8A80" : "#B3261E"));
        Set("Good", Parse(Current.Dark ? "#7FD69A" : "#1E7A3C"));
        foreach (Window window in Application.Current.Windows) { StyleTitleBar(window); (window as MainWindow)?.ShowWallpaper(); }
    }

    static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    static Color Mix(Color a, Color b, double share)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * share);
        return Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }

    static double Luminance(Color c)
    {
        static double L(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    /// <summary>Makes the Windows title bar match the theme.</summary>
    public static void StyleTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var dark = Current.Dark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, 4);
        var c = Parse(Current.Back);
        var caption = c.R | c.G << 8 | c.B << 16;
        DwmSetWindowAttribute(handle, 35, ref caption, 4);
    }

    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
