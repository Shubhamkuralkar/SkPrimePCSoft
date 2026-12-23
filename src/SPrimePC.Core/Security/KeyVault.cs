using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SPrimePC.Core.Security;

public enum UnlockMode { AnyOne, AllRequired }

public sealed class SecurityFile
{
    public WrappedKey? Pin { get; set; }
    public WrappedKey? Recovery { get; set; }
    public UnlockMode Mode { get; set; } = UnlockMode.AnyOne;
    public bool FaceEnabled { get; set; }
    public bool VoiceEnabled { get; set; }
    public bool FaceNeedsHeadTurn { get; set; } = true;
    /// <summary>Face/voice samples, protected with Windows DPAPI for this user.</summary>
    public byte[]? Biometrics { get; set; }
    /// <summary>Master key protected with DPAPI. Only present when face or voice alone may unlock.</summary>
    public byte[]? DeviceKey { get; set; }
    public int FailedAttempts { get; set; }
    public DateTime LockedUntilUtc { get; set; }
}

public sealed class BiometricData
{
    public List<float[]> Face { get; set; } = [];
    public List<float[]> Voice { get; set; } = [];
    public string VoicePhrase { get; set; } = "";
}

public sealed record UnlockResult(byte[]? MasterKey, TimeSpan RetryAfter)
{
    public bool Success => MasterKey is not null;
}

/// <summary>Holds the master key in wrapped form and decides which unlock methods can release it.</summary>
public sealed class KeyVault
{
    public const int MinPinLength = 4;
    const int FreeAttempts = 5;

    readonly string _path;
    readonly int _iterations;
    readonly Func<DateTime> _utcNow;

    public SecurityFile State { get; }
    public BiometricData Biometrics { get; }

    KeyVault(string path, SecurityFile state, int iterations, Func<DateTime>? utcNow)
    {
        _path = path;
        State = state;
        _iterations = iterations;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        Biometrics = LoadBiometrics(state);
    }

    public static string DefaultPath => Path.Combine(AppPaths.Data, "security.json");

    public static KeyVault? Load(string path, int iterations = 600_000, Func<DateTime>? utcNow = null)
    {
        var state = JsonStore.Load<SecurityFile>(path);
        if (state is null) return null;
        if (state.Pin is null || state.Recovery is null)
            throw new InvalidDataException("The security file is damaged. Restore it from a backup: " + path);
        return new KeyVault(path, state, iterations, utcNow);
    }

    public static (KeyVault Vault, byte[] MasterKey, string RecoveryKey) Create(
        string path, string pin, int iterations = 600_000, Func<DateTime>? utcNow = null)
    {
        if (File.Exists(path)) throw new InvalidOperationException("Security is already set up.");
        CheckPin(pin);
        var master = RandomNumberGenerator.GetBytes(32);
        var recovery = RecoveryKey.Generate();
        var state = new SecurityFile
        {
            Pin = KeyWrap.Wrap(master, pin, iterations),
            Recovery = KeyWrap.Wrap(master, RecoveryKey.Normalize(recovery), iterations)
        };
        var vault = new KeyVault(path, state, iterations, utcNow);
        vault.Save();
        return (vault, master, recovery);
    }

    public static void CheckPin(string pin)
    {
        if (pin.Length < MinPinLength) throw new ArgumentException($"Use at least {MinPinLength} characters.");
    }

    public TimeSpan RetryAfter
    {
        get
        {
            var wait = State.LockedUntilUtc - _utcNow();
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
    }

    public UnlockResult UnlockWithPin(string pin) => Attempt(State.Pin!, pin);

    public UnlockResult UnlockWithRecovery(string key) => Attempt(State.Recovery!, RecoveryKey.Normalize(key));

    UnlockResult Attempt(WrappedKey wrapped, string secret)
    {
        if (RetryAfter > TimeSpan.Zero) return new(null, RetryAfter);
        var master = KeyWrap.Unwrap(wrapped, secret);
        if (master is not null)
        {
            State.FailedAttempts = 0;
            State.LockedUntilUtc = default;
        }
        else if (++State.FailedAttempts >= FreeAttempts)
        {
            // 30s, 1m, 2m ... up to 1 hour
            var seconds = Math.Min(3600, 30 * Math.Pow(2, Math.Min(10, State.FailedAttempts - FreeAttempts)));
            State.LockedUntilUtc = _utcNow().AddSeconds(seconds);
        }
        Save();
        return new(master, RetryAfter);
    }

    /// <summary>Releases the key after face or voice has matched. Only works in "any one" mode.</summary>
    public byte[]? UnlockWithBiometrics()
    {
        if (State.Mode != UnlockMode.AnyOne || State.DeviceKey is null) return null;
        try { return ProtectedData.Unprotect(State.DeviceKey, null, DataProtectionScope.CurrentUser); }
        catch (CryptographicException) { return null; }
    }

    public void ChangePin(byte[] masterKey, string newPin)
    {
        CheckPin(newPin);
        State.Pin = KeyWrap.Wrap(masterKey, newPin, _iterations);
        Save();
    }

    /// <summary>Applies changes to <see cref="State"/> and <see cref="Biometrics"/> and keeps the device key in step.</summary>
    public void ApplyBiometricSettings(byte[] masterKey)
    {
        if (Biometrics.Face.Count == 0) State.FaceEnabled = false;
        if (Biometrics.Voice.Count == 0) State.VoiceEnabled = false;
        var any = State.FaceEnabled || State.VoiceEnabled;
        State.DeviceKey = any && State.Mode == UnlockMode.AnyOne
            ? ProtectedData.Protect(masterKey, null, DataProtectionScope.CurrentUser)
            : null;
        State.Biometrics = Biometrics.Face.Count + Biometrics.Voice.Count == 0
            ? null
            : ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(Biometrics), null, DataProtectionScope.CurrentUser);
        Save();
    }

    static BiometricData LoadBiometrics(SecurityFile state)
    {
        if (state.Biometrics is null) return new();
        try
        {
            var json = ProtectedData.Unprotect(state.Biometrics, null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<BiometricData>(json) ?? new();
        }
        catch (Exception e) when (e is CryptographicException or JsonException) { return new(); }
    }

    void Save() => JsonStore.Save(_path, State);
}
