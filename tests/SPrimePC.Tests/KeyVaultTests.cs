using SPrimePC.Core.Security;
namespace SPrimePC.Tests;

public sealed class KeyVaultTests : IDisposable
{
    readonly TempFolder _temp = new();
    DateTime _now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    string File1 => _temp.At("security.json");
    KeyVault Reload() => KeyVault.Load(File1, 1000, () => _now)!;
    (KeyVault Vault, byte[] MasterKey, string RecoveryKey) New() => KeyVault.Create(File1, "2468", 1000, () => _now);
    public void Dispose() => _temp.Dispose();

    [Fact] public void Right_pin_releases_key_after_reload()
    {
        var made = New();
        Assert.Equal(made.MasterKey, Reload().UnlockWithPin("2468").MasterKey);
        Assert.False(Reload().UnlockWithPin("2469").Success);
    }

    [Fact] public void Recovery_key_works_with_sloppy_typing()
    {
        var made = New();
        Assert.Equal(made.MasterKey, Reload().UnlockWithRecovery(made.RecoveryKey.ToLower().Replace("-", " ")).MasterKey);
    }

    [Fact] public void Five_wrong_pins_cause_a_wait_that_survives_restart()
    {
        New();
        for (var i = 0; i < 5; i++) Assert.False(Reload().UnlockWithPin("0000").Success);
        var blocked = Reload().UnlockWithPin("2468");
        Assert.False(blocked.Success);
        Assert.InRange(blocked.RetryAfter.TotalSeconds, 1, 30);
        _now = _now.AddSeconds(31);
        Assert.True(Reload().UnlockWithPin("2468").Success);
    }

    [Fact] public void Changing_pin_keeps_the_same_key()
    {
        var made = New();
        made.Vault.ChangePin(made.MasterKey, "new-pin");
        Assert.False(Reload().UnlockWithPin("2468").Success);
        Assert.Equal(made.MasterKey, Reload().UnlockWithPin("new-pin").MasterKey);
    }

    [Fact] public void Setup_refuses_short_pin_and_overwriting()
    {
        Assert.Throws<ArgumentException>(() => KeyVault.Create(File1, "12", 1000));
        New();
        Assert.Throws<InvalidOperationException>(() => New());
    }

    [Fact] public void Biometrics_release_key_only_when_any_one_is_allowed()
    {
        var (vault, key, _) = New();
        Assert.Null(vault.UnlockWithBiometrics());
        vault.Biometrics.Face.Add([1, 2, 3]);
        vault.State.FaceEnabled = true;
        vault.ApplyBiometricSettings(key);
        Assert.Equal(key, Reload().UnlockWithBiometrics());
        Assert.Equal([1, 2, 3], Reload().Biometrics.Face[0]);

        vault.State.Mode = UnlockMode.AllRequired;
        vault.ApplyBiometricSettings(key);
        Assert.Null(Reload().State.DeviceKey);
        Assert.Null(Reload().UnlockWithBiometrics());
    }

    [Fact] public void Biometric_method_without_samples_is_switched_off()
    {
        var (vault, key, _) = New();
        vault.State.VoiceEnabled = true;
        vault.ApplyBiometricSettings(key);
        Assert.False(vault.State.VoiceEnabled);
        Assert.Null(vault.State.DeviceKey);
    }
}
