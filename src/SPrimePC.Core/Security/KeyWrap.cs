using System.Security.Cryptography;
using System.Text;

namespace SPrimePC.Core.Security;

/// <summary>The master key encrypted with a key derived from a PIN or recovery key.</summary>
public sealed record WrappedKey(byte[] Salt, int Iterations, byte[] Nonce, byte[] Cipher, byte[] Tag);

public static class KeyWrap
{
    public static WrappedKey Wrap(byte[] masterKey, string secret, int iterations)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[masterKey.Length];
        var tag = new byte[16];
        var kek = Derive(secret, salt, iterations);
        using var aes = new AesGcm(kek, 16);
        aes.Encrypt(nonce, masterKey, cipher, tag);
        CryptographicOperations.ZeroMemory(kek);
        return new WrappedKey(salt, iterations, nonce, cipher, tag);
    }

    /// <summary>Returns null when the secret is wrong.</summary>
    public static byte[]? Unwrap(WrappedKey wrapped, string secret)
    {
        var kek = Derive(secret, wrapped.Salt, wrapped.Iterations);
        try
        {
            var plain = new byte[wrapped.Cipher.Length];
            using var aes = new AesGcm(kek, 16);
            aes.Decrypt(wrapped.Nonce, wrapped.Cipher, wrapped.Tag, plain);
            return plain;
        }
        catch (AuthenticationTagMismatchException) { return null; }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    static byte[] Derive(string secret, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret), salt, iterations, HashAlgorithmName.SHA256, 32);
}

public static class RecoveryKey
{
    const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // 32 symbols, no 0/O/1/I

    public static string Generate()
    {
        var chars = new string(RandomNumberGenerator.GetBytes(30).Select(b => Alphabet[b & 31]).ToArray());
        return string.Join('-', chars.Chunk(5).Select(c => new string(c)));
    }

    public static string Normalize(string input) =>
        new(input.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
}
