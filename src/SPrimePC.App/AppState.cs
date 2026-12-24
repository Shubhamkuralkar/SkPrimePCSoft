using SPrimePC.Core.Security;

namespace SPrimePC.App;

/// <summary>What the whole app shares: settings, the vault, and the key while unlocked.</summary>
public static class AppState
{
    static byte[]? _masterKey;
    static FaceEngine? _face;
    static VoiceEngine? _voice;

    public static AppSettings Settings { get; private set; } = new();
    public static KeyVault? Vault { get; set; }
    public static Core.Tools.SpeedGuard Guard { get; } = new();
    public static Core.Tools.ModeKeeper Modes { get; private set; } = null!;
    public static Core.Tools.AppSleeper Sleeper { get; } = new(DateTime.Now);
    public static Core.Tools.BillBook Bills { get; private set; } = null!;
    public static Locker Locker { get; private set; } = null!;
    public static bool Unlocked => _masterKey is not null;

    /// <summary>A copy, so locking the app never disturbs an encryption that is still running.</summary>
    public static byte[] MasterKey => (byte[]?)_masterKey?.Clone() ?? throw new InvalidOperationException("SPrimePC is locked.");

    public static void SetKey(byte[]? key) => _masterKey = key;

    // Loading the models takes a moment, so it happens on first use and off the UI thread.
    public static Task<FaceEngine> Face() => Task.Run(() => { lock (AppPaths.Models) return _face ??= new FaceEngine(AppPaths.Models); });
    public static Task<VoiceEngine> Voice() => Task.Run(() => { lock (AppPaths.Data) return _voice ??= new VoiceEngine(AppPaths.Models); });

    public static void Load()
    {
        Settings = AppSettings.Load();
        Modes = new(Guard, Settings);
        Vault = KeyVault.Load(KeyVault.DefaultPath);
        Locker = new Locker(Locker.DefaultPath);
        Bills = new(Core.Tools.BillBook.DefaultPath);
    }
}
