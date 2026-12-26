namespace HudHud360.Domain.Security;

/// <summary>
/// A platform login (stored in HudHud360.Platform.db). This is the only identity that can sign in to the application.
/// Only <see cref="IsPlatformAdmin"/> accounts may create, design or administer systems and platform resources;
/// every other account can only use the systems explicitly assigned to it (<see cref="SystemAssignment"/>).
/// </summary>
public sealed class PlatformAccount
{
    public string Id { get; set; } = Ids.New();
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Email { get; set; }
    public string PasswordHash { get; set; } = "";
    /// <summary>Previous password hashes (oldest first) refused for reuse when the strength policy keeps a history.</summary>
    public List<string> PasswordHistory { get; set; } = [];
    public bool IsActive { get; set; } = true;
    /// <summary>Platform administrator. Never granted implicitly; only another platform administrator can set it (with re-authentication).</summary>
    public bool IsPlatformAdmin { get; set; }
    public bool MustChangePassword { get; set; }
    public int FailedAttempts { get; set; }
    public DateTime? LockedUntil { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
    public DateTime? DisabledAt { get; set; }
    /// <summary>Changes on password reset, disable, admin flag change and "end all sessions": every older session becomes invalid.</summary>
    public string SecurityStamp { get; set; } = Ids.New();
    /// <summary>Free attributes (e.g. Department) copied to the system profile for record-level scopes.</summary>
    public Dictionary<string, string> Attributes { get; set; } = [];
    public string? Notes { get; set; }
    public override string ToString() => string.IsNullOrWhiteSpace(DisplayName) ? UserName : DisplayName;
}

/// <summary>Explicit grant of one system to one account, with the account's roles inside that system.</summary>
public sealed class SystemAssignment
{
    public string Id { get; set; } = Ids.New();
    public string AccountId { get; set; } = "";
    public string SystemId { get; set; } = "";
    /// <summary>Role ids defined inside the system (its own permission matrix).</summary>
    public List<string> RoleIds { get; set; } = [];
    /// <summary>Optional existing user profile of the system to act as (keeps the history/ownership of a pre-1.3 local account).</summary>
    public string? LinkedSystemUserId { get; set; }
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    /// <summary>False = suspended (kept for history; the account cannot open the system).</summary>
    public bool IsActive { get; set; } = true;
    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
    public string? AssignedBy { get; set; }
    public DateTime? LastOpenedAt { get; set; }

    /// <summary>Profile id used inside the system for this account.</summary>
    public string ProfileId => string.IsNullOrWhiteSpace(LinkedSystemUserId) ? AccountId : LinkedSystemUserId!;

    public bool IsEffective(DateTime utcNow) =>
        IsActive && (ValidFrom is not { } f || f <= utcNow) && (ValidTo is not { } t || t > utcNow);

    public string StatusText(DateTime utcNow) =>
        !IsActive ? "موقوف" :
        ValidFrom is { } f && f > utcNow ? $"يبدأ {f.ToLocalTime():yyyy/MM/dd}" :
        ValidTo is { } t && t <= utcNow ? "منتهي" :
        ValidTo is { } t2 ? $"ساري حتى {t2.ToLocalTime():yyyy/MM/dd}" : "ساري";
}

/// <summary>Authentication / session policy of the platform (stored as a platform setting, changed by platform administrators only).</summary>
public sealed class PlatformSecurityPolicy
{
    public int MinPasswordLength { get; set; } = 8;
    public int LockoutThreshold { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    /// <summary>Platform session ends after this many idle minutes (0 = never).</summary>
    public int IdleMinutes { get; set; } = 30;
    /// <summary>Sensitive operations need the password again when the last confirmation is older than this.</summary>
    public int ReauthMinutes { get; set; } = 5;
    /// <summary>Composition + reuse-history rules applied to every new/changed platform password.</summary>
    public PasswordStrength PasswordStrength { get; set; } = new();

    public void Normalize()
    {
        MinPasswordLength = Math.Clamp(MinPasswordLength, 8, 128);
        LockoutThreshold = Math.Clamp(LockoutThreshold, 3, 20);
        LockoutMinutes = Math.Clamp(LockoutMinutes, 1, 1440);
        IdleMinutes = Math.Clamp(IdleMinutes, 0, 1440);
        ReauthMinutes = Math.Clamp(ReauthMinutes, 1, 60);
        (PasswordStrength ??= new PasswordStrength()).Normalize();
    }
}

/// <summary>One row of the append-only platform security log (hash-chained).</summary>
public sealed class SecurityAuditEntry
{
    public long Id { get; set; }
    public string At { get; set; } = "";
    public string? AccountId { get; set; }
    public string? UserName { get; set; }
    public string Action { get; set; } = "";
    public string? SystemId { get; set; }
    public string? Target { get; set; }
    /// <summary>"نجاح" / "فشل" / "مرفوض".</summary>
    public string Result { get; set; } = "نجاح";
    public string? Details { get; set; }
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}

public sealed class PlatformSessionRecord
{
    public string Id { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string UserName { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string? EndReason { get; set; }
    public string? Machine { get; set; }
    public bool IsActive => EndedAt is null;
}
