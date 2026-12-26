using System.Security.Cryptography;
using HudHud360.Core.Common;

using HudHud360.Domain.Security;

namespace HudHud360.Security;

/// <summary>PBKDF2-HMAC-SHA256 password hashing with per-password random salt. Format: PBKDF2$SHA256$iter$salt$hash.</summary>
public static class PasswordHasher
{
    /// <summary>PBKDF2-HMAC-SHA256 work factor (OWASP 2023+ recommendation for this KDF).</summary>
    public const int DefaultIterations = 600_000;
    private const int SaltSize = 16, KeySize = 32;

    /// <summary>Iterations used for new hashes (tests may lower it to keep runs fast).</summary>
    public static int Iterations { get; set; } = DefaultIterations;

    public static string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var iterations = Iterations; // snapshot once: the derived key and the embedded count must always agree
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeySize);
        return $"PBKDF2$SHA256${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }

    public static bool Verify(string password, string stored)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(stored)) return false;
        var parts = stored.Split('$');
        if (parts.Length != 5 || parts[0] != "PBKDF2" || parts[1] != "SHA256" || !int.TryParse(parts[2], out var iter) || iter < 1000) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[3]);
            var expected = Convert.FromBase64String(parts[4]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iter, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }

    public static bool NeedsRehash(string stored) => stored.Split('$') is { Length: 5 } p && int.TryParse(p[2], out var i) && i < Iterations;

    /// <summary>Composition violations under the default (strict) <see cref="PasswordStrength"/> rules.</summary>
    public static IEnumerable<string> CheckPolicy(string password, int minLength) =>
        CheckPolicy(password, minLength, null, null);

    /// <summary>Composition violations under the configured rules (null strength = strict defaults).</summary>
    public static IReadOnlyList<string> CheckPolicy(string password, int minLength, PasswordStrength? strength, string? userName = null) =>
        (strength ?? new PasswordStrength()).Check(password, minLength, userName);

    public static void EnsurePolicy(string password, int minLength) => EnsurePolicy(password, minLength, null, null);

    public static void EnsurePolicy(string password, int minLength, PasswordStrength? strength, string? userName = null)
    {
        var errors = CheckPolicy(password, minLength, strength, userName);
        if (errors.Count > 0) throw new HudHudException(ErrorCategory.Validation, string.Join(" ", errors));
    }

    /// <summary>True when <paramref name="password"/> matches the current hash or any hash kept in the reuse history.</summary>
    public static bool IsReused(string password, string? currentHash, IEnumerable<string>? historyHashes)
    {
        if (!string.IsNullOrEmpty(password) && !string.IsNullOrEmpty(currentHash) && Verify(password, currentHash)) return true;
        return historyHashes is not null && historyHashes.Any(h => !string.IsNullOrEmpty(h) && Verify(password, h));
    }

    /// <summary>Records the outgoing hash in the reuse history, trimmed to the most recent <paramref name="keep"/> entries (0 clears).</summary>
    public static void PushHistory(List<string> history, string? outgoingHash, int keep)
    {
        if (keep <= 0) { history.Clear(); return; }
        if (!string.IsNullOrEmpty(outgoingHash)) history.Add(outgoingHash);
        while (history.Count > keep) history.RemoveAt(0);
    }
}
