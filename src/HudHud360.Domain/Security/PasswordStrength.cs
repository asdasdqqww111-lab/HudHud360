namespace HudHud360.Domain.Security;

/// <summary>
/// Password composition and reuse rules (HH-006/HH-020). The defaults require an uppercase letter, a
/// lowercase letter, a digit and a symbol, and remember the last <see cref="HistoryCount"/> password
/// hashes per account so they cannot be reused. Every rule is configurable by the administrator;
/// enforcement happens in the services (<c>PasswordHasher</c>), never only in the UI.
/// </summary>
public sealed class PasswordStrength
{
    public bool RequireUppercase { get; set; } = true;
    public bool RequireLowercase { get; set; } = true;
    public bool RequireDigit { get; set; } = true;
    public bool RequireSymbol { get; set; } = true;

    /// <summary>How many previous password hashes are kept on the account and refused on reuse (0 = history disabled).</summary>
    public int HistoryCount { get; set; } = 5;

    public void Normalize() => HistoryCount = Math.Clamp(HistoryCount, 0, 24);

    /// <summary>All composition violations of <paramref name="password"/> (empty = compliant). Messages are user-facing Arabic.</summary>
    public IReadOnlyList<string> Check(string? password, int minLength, string? userName = null)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(password) || password.Length < minLength)
            errors.Add($"يجب ألا تقل كلمة المرور عن {minLength} أحرف.");
        if (string.IsNullOrEmpty(password)) return errors;
        if (password.All(char.IsDigit)) errors.Add("يجب ألا تتكون كلمة المرور من أرقام فقط.");
        if (RequireUppercase && !password.Any(char.IsUpper)) errors.Add("يجب أن تحتوي كلمة المرور على حرف كبير واحد على الأقل.");
        if (RequireLowercase && !password.Any(char.IsLower)) errors.Add("يجب أن تحتوي كلمة المرور على حرف صغير واحد على الأقل.");
        if (RequireDigit && !password.Any(char.IsDigit)) errors.Add("يجب أن تحتوي كلمة المرور على رقم واحد على الأقل.");
        if (RequireSymbol && !password.Any(IsSymbol)) errors.Add("يجب أن تحتوي كلمة المرور على رمز واحد على الأقل (مثل @ أو ! أو #).");
        if (!string.IsNullOrEmpty(userName) && string.Equals(password, userName, StringComparison.OrdinalIgnoreCase))
            errors.Add("يجب ألا تطابق كلمة المرور اسم المستخدم.");
        return errors;
    }

    /// <summary>A symbol is a non-alphanumeric, non-whitespace character (a space does not count).</summary>
    private static bool IsSymbol(char c) => !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c);

    /// <summary>Advisory 0–100 score for strength meters in dialogs. Enforcement always uses <see cref="Check"/>.</summary>
    public int Score(string? password)
    {
        if (string.IsNullOrEmpty(password)) return 0;
        var score = Math.Min(password.Length, 20) * 2;
        if (password.Any(char.IsUpper)) score += 15;
        if (password.Any(char.IsLower)) score += 15;
        if (password.Any(char.IsDigit)) score += 15;
        if (password.Any(IsSymbol)) score += 15;
        if (password.All(char.IsDigit)) score -= 30;
        return Math.Clamp(score, 0, 100);
    }

    public string Level(string? password) => Score(password) switch
    {
        < 40 => "ضعيفة",
        < 60 => "متوسطة",
        < 80 => "قوية",
        _ => "ممتازة"
    };
}
