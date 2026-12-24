using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SPrimePC.Core.Tools;

/// <summary>The animations, shadows and see-through effects of Windows. The values from before are kept, so they can be put back exactly.</summary>
public static class LightEffects
{
    // The number to read each setting; the one to write it is always one higher.
    static readonly (string Name, uint Read)[] Effects =
    [
        ("Animations", 0x1042), ("Shadows", 0x1024), ("Menus", 0x1002), ("Lists", 0x1004), ("Scrolling", 0x1006), ("Fading", 0x1014), ("Tips", 0x1016)
    ];

    static readonly (string Name, string Key, string Value)[] Switches =
    [
        ("Transparency", @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency"),
        ("Taskbar", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAnimations")
    ];

    public static Dictionary<string, bool> Read()
    {
        var now = new Dictionary<string, bool>();
        foreach (var (name, read) in Effects) if (SystemParametersInfo(read, 0, out int on, 0)) now[name] = on != 0;
        var windows = new ANIMATIONINFO { Size = 8 };
        if (SystemParametersInfo(0x48, 8, ref windows, 0)) now["Windows"] = windows.Animate != 0;
        foreach (var (name, key, value) in Switches)
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            now[name] = k?.GetValue(value) is not int n || n != 0; // on unless someone turned it off
        }
        return now;
    }

    /// <summary>Can take seconds, because Windows tells every open app.</summary>
    public static void Write(IReadOnlyDictionary<string, bool> wanted)
    {
        var now = Read();
        if (wanted.All(w => !now.TryGetValue(w.Key, out var on) || on == w.Value)) return;
        bool Differs(string name, out bool on) => wanted.TryGetValue(name, out on) && now.TryGetValue(name, out var was) && was != on;
        foreach (var (name, read) in Effects) if (Differs(name, out var on)) SystemParametersInfo(read + 1, 0, on ? 1 : IntPtr.Zero, 3);
        if (Differs("Windows", out var animate))
        {
            var windows = new ANIMATIONINFO { Size = 8, Animate = animate ? 1 : 0 };
            SystemParametersInfo(0x49, 8, ref windows, 3);
        }
        foreach (var (name, key, value) in Switches)
            if (Differs(name, out var on)) { using var k = Registry.CurrentUser.CreateSubKey(key); k.SetValue(value, on ? 1 : 0, RegistryValueKind.DWord); }
        SendMessageTimeout(0xFFFF, 0x1A, 0, "ImmersiveColorSet", 2, 200, out _); // tells Windows to look at the settings again
    }

    public static Dictionary<string, bool> Light() => Read().ToDictionary(e => e.Key, _ => false);

    [StructLayout(LayoutKind.Sequential)] struct ANIMATIONINFO { public uint Size; public int Animate; }
    [DllImport("user32", EntryPoint = "SystemParametersInfoW")] static extern bool SystemParametersInfo(uint action, uint size, out int value, uint how);
    [DllImport("user32", EntryPoint = "SystemParametersInfoW")] static extern bool SystemParametersInfo(uint action, uint size, IntPtr value, uint how);
    [DllImport("user32", EntryPoint = "SystemParametersInfoW")] static extern bool SystemParametersInfo(uint action, uint size, ref ANIMATIONINFO value, uint how);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(nint window, uint message, nint w, string l, uint how, uint wait, out nint result);
}
