using SPrimePC.Core.Tools;

namespace SPrimePC.Core;

public sealed class AppSettings
{
    public string Theme { get; set; } = "System";
    public string Accent { get; set; } = "Default";
    /// <summary>0 soft, 1 medium, 2 strong. Only used when there is a wallpaper.</summary>
    public int WallpaperLevel { get; set; } = 1;
    public int AutoLockMinutes { get; set; } = 10;
    public bool LockWithWindows { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool ScanFaceOnOpen { get; set; } = true;
    public bool AutoSpeed { get; set; } = true;
    public bool SleepApps { get; set; }
    public int SleepAfterMinutes { get; set; } = 30;
    /// <summary>The power mode to go back to after game mode. Null when game mode is off.</summary>
    public Guid? PowerBefore { get; set; }
    /// <summary>How the Windows effects were before they were turned off. Null when they are as the user had them.</summary>
    public Dictionary<string, bool>? EffectsBefore { get; set; }
    /// <summary>How each service started before the user first changed it here.</summary>
    public Dictionary<string, ServiceMode> ServicesBefore { get; set; } = [];
    /// <summary>Program paths the user allowed to be closed when the PC is slow.</summary>
    public List<string> CloseWhenSlow { get; set; } = [];
    /// <summary>Health problems already announced, so each is only announced once.</summary>
    public List<string> HealthAnnounced { get; set; } = [];
    public DateTime HealthChecked { get; set; }
    public List<BackupJob> Backups { get; set; } = [];

    static string DefaultPath => Path.Combine(AppPaths.Data, "settings.json");
    public static AppSettings Load()
    {
        try { return JsonStore.Load<AppSettings>(DefaultPath) ?? new(); }
        catch (System.Text.Json.JsonException) { return new(); }
    }
    public void Save() => JsonStore.Save(DefaultPath, this);
}
