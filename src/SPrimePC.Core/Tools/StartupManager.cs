using Microsoft.Win32;

namespace SPrimePC.Core.Tools;

public sealed record StartupItem(string Name, string Command, bool Enabled, bool CanChange, string ApprovedKey)
{
    public string Source => CanChange ? "Your account" : "All users (needs administrator)";
}

/// <summary>Uses the same on/off switches as Task Manager, so nothing is ever removed.</summary>
public static class StartupManager
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupItem> List()
    {
        var items = new List<StartupItem>();
        FromRegistry(items, Registry.CurrentUser, Run, "Run", true);
        FromRegistry(items, Registry.LocalMachine, Run, "Run", false);
        FromRegistry(items, Registry.LocalMachine, Run32, "Run32", false);
        FromFolder(items, Environment.SpecialFolder.Startup, Registry.CurrentUser, true);
        FromFolder(items, Environment.SpecialFolder.CommonStartup, Registry.LocalMachine, false);
        return [.. items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    static void FromRegistry(List<StartupItem> items, RegistryKey hive, string path, string approved, bool canChange)
    {
        using var key = hive.OpenSubKey(path);
        foreach (var name in key?.GetValueNames() ?? [])
            if (name.Length > 0)
                items.Add(new(name, key!.GetValue(name)?.ToString() ?? "", IsEnabled(hive, approved, name), canChange, approved));
    }

    static void FromFolder(List<StartupItem> items, Environment.SpecialFolder folder, RegistryKey hive, bool canChange)
    {
        var path = Environment.GetFolderPath(folder);
        if (!Directory.Exists(path)) return;
        foreach (var file in Directory.GetFiles(path).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
            items.Add(new(Path.GetFileName(file), file, IsEnabled(hive, "StartupFolder", Path.GetFileName(file)), canChange, "StartupFolder"));
    }

    static bool IsEnabled(RegistryKey hive, string approved, string name)
    {
        using var key = hive.OpenSubKey(Approved + approved);
        // No entry means enabled. Otherwise an odd first byte means disabled.
        return key?.GetValue(name) is not byte[] { Length: > 0 } value || (value[0] & 1) == 0;
    }

    public static void SetEnabled(StartupItem item, bool enabled)
    {
        if (!item.CanChange) throw new UnauthorizedAccessException("This item is set for all users and needs an administrator.");
        var value = new byte[12];
        value[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(value, 4);
        using var key = Registry.CurrentUser.CreateSubKey(Approved + item.ApprovedKey);
        key.SetValue(item.Name, value, RegistryValueKind.Binary);
    }

    const string OwnName = "SPrimePC";

    public static bool StartsWithWindows
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(Run); return key?.GetValue(OwnName) is not null && IsEnabled(Registry.CurrentUser, "Run", OwnName); }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Run);
            if (!value) { key.DeleteValue(OwnName, false); return; }
            key.SetValue(OwnName, $"\"{Environment.ProcessPath}\" --tray");
            SetEnabled(new StartupItem(OwnName, "", true, true, "Run"), true);
        }
    }
}
