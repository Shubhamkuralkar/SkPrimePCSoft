using SPrimePC.Core.Tools;

namespace SPrimePC.Core;

public sealed class AppSettings
{
    public string Theme { get; set; } = "System";
    public string Accent { get; set; } = "Default";
    public int AutoLockMinutes { get; set; } = 10;
    public bool LockWithWindows { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool ScanFaceOnOpen { get; set; } = true;
    public List<BackupJob> Backups { get; set; } = [];

    static string DefaultPath => Path.Combine(AppPaths.Data, "settings.json");
    public static AppSettings Load()
    {
        try { return JsonStore.Load<AppSettings>(DefaultPath) ?? new(); }
        catch (System.Text.Json.JsonException) { return new(); }
    }
    public void Save() => JsonStore.Save(DefaultPath, this);
}
