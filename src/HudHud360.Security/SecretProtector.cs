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

    /// <summary>Current password-file format version (Phase 4). Layout: "HH360ENC2" | version u8 | iterations i32 LE |
    /// salt[16] | nonce[12] | tag[16] | ciphertext | SHA-256(plaintext)[32]. AES-256-GCM + PBKDF2-SHA256 (&gt;=200k).</summary>
    public const int PasswordFormatVersion = 2;
    public const int MinPbkdf2Iterations = 200_000;

    private static readonly byte[] MagicV1 = "HH360ENC1"u8.ToArray();
    private static readonly byte[] MagicV2 = "HH360ENC2"u8.ToArray();

    /// <summary>Legacy v1 layout: "HH360ENC1"[16 salt][aead blob] with fixed 200k iterations. Kept readable forever;
    /// new encryptions use <see cref="EncryptWithPassword"/> (v2).</summary>
    public static byte[] EncryptWithPasswordV1(string password, byte[] plain)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return [.. MagicV1, .. salt, .. Encrypt(DeriveKey(password, salt), plain)];
    }

    /// <summary>Encrypts with the current v2 format (explicit header: version, iterations, salt, nonce, tag,
    /// ciphertext, and a SHA-256 trailer of the plaintext for offline integrity reporting).</summary>
    public static byte[] EncryptWithPassword(string password, byte[] plain)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        var key = DeriveKey(password, salt, MinPbkdf2Iterations);
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        var trailer = System.Security.Cryptography.SHA256.HashData(plain);
        var header = new byte[9 + 1 + 4];
        MagicV2.CopyTo(header, 0);
        header[9] = PasswordFormatVersion;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(10, 4), MinPbkdf2Iterations);
        return [.. header, .. salt, .. nonce, .. tag, .. cipher, .. trailer];
    }

    /// <summary>True when the leading bytes carry a recognized password-format magic (v1 or v2).</summary>
    public static bool IsPasswordEncryptedMagic(ReadOnlySpan<byte> head) =>
        head.Length >= 9 && (head[..9].SequenceEqual(MagicV1) || head[..9].SequenceEqual(MagicV2));

    public static bool IsPasswordEncrypted(byte[] data) => data.Length > 25 && IsPasswordEncryptedMagic(data);

    /// <summary>1 or 2 for a recognized blob, 0 otherwise (staller inspection without decrypting).</summary>
    public static int PasswordFormatVersionOf(byte[] data)
    {
        if (data.Length < 10 || !IsPasswordEncryptedMagic(data)) return 0;
        return data.AsSpan(0, 9).SequenceEqual(MagicV1) ? 1 : data[9];
    }

    /// <summary>Decrypts either format version. Wrong password or any tampering (header, tag, ciphertext, trailer)
    /// surfaces as <see cref="HudHudException"/> (Security) — never partial plaintext.</summary>
    public static byte[] DecryptWithPassword(string password, byte[] data)
    {
        if (!IsPasswordEncrypted(data)) throw new HudHudException(ErrorCategory.Security, "الملف غير مشفر بكلمة مرور.");
        if (data.AsSpan(0, 9).SequenceEqual(MagicV1))
        {
            var salt = data[9..25];
            return Decrypt(DeriveKey(password, salt), data[25..]);
        }
        // v2: magic[9] version[1] iterations[4] salt[16] nonce[12] tag[16] cipher.. sha256-trailer[32]
        const int headerLen = 9 + 1 + 4 + 16 + 12 + 16;
        if (data[9] != PasswordFormatVersion || data.Length < headerLen + 32)
            throw new HudHudException(ErrorCategory.Security, "نسخة مشفرة بإصدار تنسيق غير معروف أو تالفة.");
        var iterations = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(10, 4));
        if (iterations < 1000 || iterations > 10_000_000)
            throw new HudHudException(ErrorCategory.Security, "ترويسة التشفير تالفة (عدد تكرارات غير معقول).");
        var key = DeriveKey(password, data.AsSpan(14, 16).ToArray(), iterations);
        var cipherLen = data.Length - headerLen - 32;
        var plain = new byte[cipherLen];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(data.AsSpan(30, 12), data.AsSpan(headerLen, cipherLen), data.AsSpan(42, 16), plain);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new HudHudException(ErrorCategory.Security, "تعذر فك التشفير: كلمة المرور غير صحيحة، أو أن الملف تم العبث به.", ex);
        }
        var expectedTrailer = data.AsSpan(data.Length - 32, 32);
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Security.Cryptography.SHA256.HashData(plain), expectedTrailer))
            throw new HudHudException(ErrorCategory.Security, "بصمة سلامة النسخة المفكوكة لا تطابق ذيل التحقق؛ الملف تالف.");
        return plain;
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
