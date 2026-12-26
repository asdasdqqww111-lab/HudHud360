using HudHud360.Core.Common;
using HudHud360.Domain.Security;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>HH-006/020 verification: composition rules, PBKDF2 parameters, reuse history, shell-open guard.</summary>
public sealed class PasswordPolicyUnitTests
{
    private static readonly PasswordStrength Strict = new();

    [Fact]
    public void Compliant_password_passes_and_each_missing_class_fails_once()
    {
        Assert.Empty(Strict.Check("Str0ng@Pass", 10, "someone"));
        Assert.Single(Strict.Check("str0ng@pass", 10));   // no uppercase
        Assert.Single(Strict.Check("STR0NG@PASS", 10));   // no lowercase
        Assert.Single(Strict.Check("Strong@Pass", 10));   // no digit
        Assert.Single(Strict.Check("Str0ngPass", 10));    // no symbol
        Assert.Single(Strict.Check("Str0ng Pass", 10));   // a space is not a symbol
        Assert.Single(Strict.Check("Str0ng@Pass", 10, "str0ng@pass")); // equals username (case-insensitive)
    }

    [Fact]
    public void Short_and_digit_only_passwords_fail()
    {
        Assert.NotEmpty(Strict.Check("Ab1@", 10));
        Assert.True(Strict.Check("1234567890", 10).Count >= 2); // digit-only + missing classes
        Assert.NotEmpty(Strict.Check("", 10));
        Assert.NotEmpty(Strict.Check(null, 10));
    }

    [Fact]
    public void Relaxed_rules_accept_what_strict_rejects()
    {
        var relaxed = new PasswordStrength { RequireUppercase = false, RequireLowercase = false, RequireDigit = false, RequireSymbol = false };
        Assert.Empty(relaxed.Check("abc", 3));
        Assert.NotEmpty(relaxed.Check("ab", 3));
    }

    [Fact]
    public void History_count_is_clamped_to_documented_range()
    {
        var s = new PasswordStrength { HistoryCount = 999 };
        s.Normalize();
        Assert.Equal(24, s.HistoryCount);
        s.HistoryCount = -5;
        s.Normalize();
        Assert.Equal(0, s.HistoryCount);
    }
}

public sealed class PasswordHasherHardeningTests
{
    [Fact]
    public void Production_work_factor_meets_current_guidance()
    {
        // OWASP (2023+) recommends >= 600k PBKDF2-HMAC-SHA256 iterations; the previous 310k was a 2021 value.
        Assert.True(PasswordHasher.DefaultIterations >= 600_000, $"DefaultIterations={PasswordHasher.DefaultIterations}");
    }

    [Fact]
    public void Hash_format_roundtrip_and_salt_uniqueness()
    {
        var saved = PasswordHasher.Iterations;
        try
        {
            PasswordHasher.Iterations = 1000; // speed only; format/verify logic is iteration-agnostic
            var h1 = PasswordHasher.Hash("User@12345");
            var h2 = PasswordHasher.Hash("User@12345");
            Assert.Equal(5, h1.Split('$').Length);
            Assert.StartsWith("PBKDF2$SHA256$1000$", h1);
            Assert.True(PasswordHasher.Verify("User@12345", h1));
            Assert.False(PasswordHasher.Verify("Wrong@12345", h1));
            Assert.NotEqual(h1, h2); // per-hash random salt
            Assert.False(PasswordHasher.Verify("User@12345", "garbage"));
            Assert.False(PasswordHasher.Verify("User@12345", "PBKDF2$SHA256$999$AAAA$AAAA")); // below minimum work factor
        }
        finally { PasswordHasher.Iterations = saved; }
    }

    [Fact]
    public void Needs_rehash_flags_outdated_iteration_counts()
    {
        var saved = PasswordHasher.Iterations;
        try
        {
            PasswordHasher.Iterations = 1000;
            var old = PasswordHasher.Hash("User@12345");
            PasswordHasher.Iterations = PasswordHasher.DefaultIterations;
            Assert.True(PasswordHasher.NeedsRehash(old));
            Assert.False(PasswordHasher.NeedsRehash(PasswordHasher.Hash("User@12345")));
        }
        finally { PasswordHasher.Iterations = saved; }
    }

    [Fact]
    public void Reuse_detection_covers_current_and_history_and_history_trims()
    {
        var saved = PasswordHasher.Iterations;
        try
        {
            PasswordHasher.Iterations = 1000;
            var h1 = PasswordHasher.Hash("First@12345");
            var h2 = PasswordHasher.Hash("Second@123");
            Assert.True(PasswordHasher.IsReused("First@12345", h1, null));
            Assert.True(PasswordHasher.IsReused("First@12345", h2, [h1]));
            Assert.False(PasswordHasher.IsReused("Third@12345", h2, [h1]));
            Assert.False(PasswordHasher.IsReused("First@12345", null, null));

            var history = new List<string> { h1 };
            PasswordHasher.PushHistory(history, h2, keep: 5);
            Assert.Equal([h1, h2], history);
            var h3 = PasswordHasher.Hash("Third@12345");
            PasswordHasher.PushHistory(history, h3, keep: 1);
            Assert.Equal([h3], history);
            PasswordHasher.PushHistory(history, h1, keep: 0);
            Assert.Empty(history);
            PasswordHasher.PushHistory(history, null, keep: 5);
            Assert.Empty(history);
        }
        finally { PasswordHasher.Iterations = saved; }
    }
}

public sealed class ShellOpenGuardTests
{
    [Theory]
    [InlineData(null, ShellOpenGuard.Verdict.Block)]
    [InlineData("", ShellOpenGuard.Verdict.Block)]
    [InlineData("   ", ShellOpenGuard.Verdict.Block)]
    [InlineData("https://example.com/file", ShellOpenGuard.Verdict.Confirm)]
    [InlineData("http://example.com", ShellOpenGuard.Verdict.Confirm)]
    [InlineData("setup.exe", ShellOpenGuard.Verdict.Block)]
    [InlineData("RUN.PS1", ShellOpenGuard.Verdict.Block)]
    [InlineData("script.bat", ShellOpenGuard.Verdict.Block)]
    [InlineData("pkg.msi", ShellOpenGuard.Verdict.Block)]
    [InlineData("shortcut.lnk", ShellOpenGuard.Verdict.Block)]
    [InlineData("app.msix", ShellOpenGuard.Verdict.Block)]
    [InlineData("module.psm1", ShellOpenGuard.Verdict.Block)]
    [InlineData("report.pdf", ShellOpenGuard.Verdict.Allow)]
    [InlineData("sheet.XLSX", ShellOpenGuard.Verdict.Allow)]
    [InlineData("photo.png", ShellOpenGuard.Verdict.Allow)]
    [InlineData("notes.txt", ShellOpenGuard.Verdict.Allow)]
    [InlineData("archive.zip", ShellOpenGuard.Verdict.Allow)]
    [InlineData("data.unknownext", ShellOpenGuard.Verdict.Confirm)]
    [InlineData("somefilewithoutext", ShellOpenGuard.Verdict.Confirm)]
    public void Verdict_matrix(string? path, ShellOpenGuard.Verdict expected) =>
        Assert.Equal(expected, ShellOpenGuard.Evaluate(path).Verdict);

    [Fact]
    public void Existing_directory_is_allowed_even_with_executable_looking_name()
    {
        var dir = Directory.CreateTempSubdirectory("hh360-guard-");
        try
        {
            Assert.Equal(ShellOpenGuard.Verdict.Allow, ShellOpenGuard.Evaluate(dir.FullName).Verdict);
            var exeNamed = Directory.CreateDirectory(Path.Combine(dir.FullName, "looks.exe"));
            Assert.Equal(ShellOpenGuard.Verdict.Allow, ShellOpenGuard.Evaluate(exeNamed.FullName).Verdict);
        }
        finally { dir.Delete(recursive: true); }
    }
}

public sealed class PasswordReuseServiceTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    [Fact]
    public void Platform_history_blocks_reuse_and_weak_change()
    {
        var session = _env.NewPlatformUser("reuseuser");
        var sec = _env.Platform.Security;
        sec.ChangeOwnPassword(session, "User@12345", "Second@123");
        Assert.Throws<HudHudException>(() => sec.ChangeOwnPassword(session, "Second@123", "User@12345")); // in history
        Assert.Throws<HudHudException>(() => sec.ChangeOwnPassword(session, "Second@123", "weak"));        // too weak/short
        Assert.Throws<HudHudException>(() => sec.ChangeOwnPassword(session, "Second@123", "Second@123")); // same as current
        sec.ChangeOwnPassword(session, "Second@123", "Third@12345");                                        // fresh one passes
    }

    [Fact]
    public void System_user_rules_enforced_on_create_and_change()
    {
        var (_, sys, admin) = _env.NewSystem();
        Assert.Throws<HudHudException>(() =>
            sys.Users.SaveUser(admin, new UserAccount { UserName = "weakuser", DisplayName = "w" }, "weak"));
        sys.Users.SaveUser(admin, new UserAccount { UserName = "reuse2", DisplayName = "r" }, "First@12345");
        var user = sys.Login("reuse2", "First@12345");
        sys.Users.ChangeOwnPassword(user, "First@12345", "Second@123");
        Assert.Throws<HudHudException>(() => sys.Users.ChangeOwnPassword(user, "Second@123", "First@12345")); // reused
        Assert.Throws<HudHudException>(() => sys.Users.ChangeOwnPassword(user, "Second@123", "short"));       // weak
    }
}
