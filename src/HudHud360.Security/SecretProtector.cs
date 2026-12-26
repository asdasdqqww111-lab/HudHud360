using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using HudHud360.Core.Common;

namespace HudHud360.Security;

/// <summary>Protects small secrets at rest for the current Windows user (DPAPI). </summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] data);
    byte[] Unprotect(byte[] data);
    string Kind { get; }
}

[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : ISecretProtector
{
    private static readonly byte[] Entropy = "HudHud360.v1.secret-entropy"u8.ToArray();
    public string Kind => "DPAPI-CurrentUser";
    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>
/// Fallback used on non-Windows hosts (automated tests only): AES-GCM with a key file. NOT equivalent to DPAPI;
/// the production Windows build always uses <see cref="DpapiProtector"/>.
/// </summary>
public sealed class KeyFileProtector(string keyFile) : ISecretProtector
{
    public string Kind => "KeyFile-Fallback";
    private byte[] Key()
    {
        if (!File.Exists(keyFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(keyFile)!);
            File.WriteAllBytes(keyFile, RandomNumberGenerator.GetBytes(32));
        }
        return File.ReadAllBytes(keyFile);
    }
    public byte[] Protect(byte[] data) => Aead.Encrypt(Key(), data);
    public byte[] Unprotect(byte[] data) => Aead.Decrypt(Key(), data);
}

public static class SecretProtectorFactory
{
    public static ISecretProtector Create(string fallbackKeyFile) =>
        OperatingSystem.IsWindows() ? new DpapiProtector() : new KeyFileProtector(fallbackKeyFile);
}

/// <summary>AES-256-GCM helpers. Layout: [12 nonce][16 tag][ciphertext].</summary>
public static class Aead
{
    public static byte[] Encrypt(byte[] key, byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        return [.. nonce, .. tag, .. cipher];
    }

    public static byte[] Decrypt(byte[] key, byte[] blob)
    {
        if (blob.Length < 28) throw new HudHudException(ErrorCategory.Security, "بيانات مشفرة تالفة.");
        var plain = new byte[blob.Length - 28];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plain);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new HudHudException(ErrorCategory.Security, "تعذر فك التشفير: كلمة المرور أو المفتاح غير صحيح، أو أن الملف تم العبث به.", ex);
        }
        return plain;
    }

    public static byte[] DeriveKey(string password, byte[] salt, int iterations = 200_000) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    /// <summary>Password-based file encryption. Layout: "HH360ENC1"[16 salt][aead blob].</summary>
    public static byte[] EncryptWithPassword(string password, byte[] plain)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return [.. "HH360ENC1"u8.ToArray(), .. salt, .. Encrypt(DeriveKey(password, salt), plain)];
    }

    public static bool IsPasswordEncrypted(byte[] data) => data.Length > 25 && data.AsSpan(0, 9).SequenceEqual("HH360ENC1"u8);

    public static byte[] DecryptWithPassword(string password, byte[] data)
    {
        if (!IsPasswordEncrypted(data)) throw new HudHudException(ErrorCategory.Security, "الملف غير مشفر بكلمة مرور.");
        var salt = data[9..25];
        return Decrypt(DeriveKey(password, salt), data[25..]);
    }
}

/// <summary>Per-system data key used for Secret fields. Stored wrapped by <see cref="ISecretProtector"/>.</summary>
public sealed class SystemKeyRing(ISecretProtector protector, string keyFilePath)
{
    private byte[]? _key;
    public string KeyFilePath => keyFilePath;

    public byte[] GetOrCreateKey()
    {
        if (_key is not null) return _key;
        if (File.Exists(keyFilePath))
        {
            try { _key = protector.Unprotect(File.ReadAllBytes(keyFilePath)); }
            catch (CryptographicException ex)
            {
                throw new HudHudException(ErrorCategory.Security, "تعذر فتح مفتاح القيم السرية لهذا النظام (ربما نُقل من مستخدم أو جهاز آخر). القيم السرية لن تكون قابلة للقراءة.", ex);
            }
        }
        else
        {
            _key = RandomNumberGenerator.GetBytes(32);
            ImportKey(_key);
        }
        return _key;
    }

    public void ImportKey(byte[] key)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(keyFilePath)!);
        File.WriteAllBytes(keyFilePath, protector.Protect(key));
        _key = key;
    }

    public string EncryptValue(string plain) => "enc1:" + Convert.ToBase64String(Aead.Encrypt(GetOrCreateKey(), Encoding.UTF8.GetBytes(plain)));

    public string DecryptValue(string stored)
    {
        if (!stored.StartsWith("enc1:", StringComparison.Ordinal)) return stored;
        return Encoding.UTF8.GetString(Aead.Decrypt(GetOrCreateKey(), Convert.FromBase64String(stored[5..])));
    }
}
