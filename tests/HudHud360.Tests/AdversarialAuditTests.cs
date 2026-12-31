using System.IO.Compression;
using System.Security.Cryptography;
using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Design;
using HudHud360.Engines.Files;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Records;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>
/// Adversarial round: probes the previous audit's six fixes with fresh disguises (schema-qualified secrets,
/// UNION/CASE/CAST/window-function leaks, bracket/backtick tables, CTE name shadowing, pragma table-functions,
/// cross-system tables), plus service-layer bypasses (visual-query secret/hidden columns, field-access write
/// screening, sort injection, optimistic concurrency), account attacks (enumeration-safe messages, lockout,
/// session revocation on disable/reset/delete, last-admin protection) and file/archive/backup corruption.
/// </summary>
[Trait("Category", "SecurityTests")]
public class AdversarialAuditTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private static UserSession CreateUser(SystemServices sys, UserSession admin, string name, params RoleDef[] roles)
    {
        foreach (var r in roles) sys.Users.SaveRole(admin, r);
        sys.Users.SaveUser(admin, new UserAccount { UserName = name, DisplayName = name, RoleIds = roles.Select(r => r.Id).ToList() }, "User@12345");
        return sys.Login(name, "User@12345");
    }

    private static RoleDef SqlRunnerRole()
    {
        var role = new RoleDef { Name = "مشغّل استعلامات عدائي" };
        role.Permissions.Actions[UserSession.ActionKeys.QueryRun] = true;
        return role;
    }

    // ------------------------------------------------------------------------------------------------ SQL disguises

    [Fact]
    public void RunSql_more_secret_and_schema_variants_are_rejected()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد", ["Pin"] = "1234" });

        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT main.\"Customers\".\"Pin\" FROM main.\"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT CAST(\"Pin\" AS TEXT) FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT COALESCE(\"Pin\", '') FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT CASE WHEN \"Name\" = 'x' THEN \"Pin\" END FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT \"Name\" FROM \"Customers\" UNION SELECT \"Pin\" FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT x.\"Pin\" FROM (SELECT * FROM \"Customers\") x"));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT \"Name\", ROW_NUMBER() OVER (ORDER BY \"Pin\") FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT * FROM pragma_table_info('Customers')"));

        // a recursive CTE that touches no design table is harmless and still works
        var rec = sys.Queries.RunSql(admin, "WITH RECURSIVE c(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM c WHERE n < 3) SELECT * FROM c");
        Assert.Equal(3, rec.Rows.Count);
    }

    [Fact]
    public void RunSql_bracket_backtick_and_cte_shadowing_still_demand_view()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد" });

        var runner = CreateUser(sys, admin, "sneaky", SqlRunnerRole()); // QueryRun only, no View on Customers
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(runner, "SELECT \"Name\" FROM [Customers]"));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(runner, "SELECT \"Name\" FROM `Customers`"));
        // naming a CTE after the design table does not launder the inner reference
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(runner,
            "WITH Customers AS (SELECT \"Name\" FROM \"Customers\") SELECT * FROM Customers"));

        var bracketed = sys.Queries.RunSql(admin, "SELECT \"Name\" FROM [Customers]");
        Assert.Single(bracketed.Rows);
    }

    [Fact]
    public void RunSql_cannot_reach_another_systems_table()
    {
        var (_, sysA, adminA) = _env.NewSystem("نظام أ");
        TestEnv.AddCustomers(sysA, adminA);
        var (_, sysB, adminB) = _env.NewSystem("نظام ب");
        var d = sysB.Context.CloneDesign();
        var onlyB = DesignOps.AddTable(d, "مخزون ب", "OnlyInB");
        DesignOps.Scaffold(d, onlyB);
        sysB.Context.SaveDesign(d, adminB.UserName);

        Assert.ThrowsAny<HudHudException>(() => sysA.Queries.RunSql(adminA, "SELECT \"Name\" FROM \"OnlyInB\""));
        Assert.Empty(sysB.Queries.RunSql(adminB, "SELECT \"Name\" FROM \"OnlyInB\"").Rows);
    }

    // --------------------------------------------------------------- service-layer permission screening

    [Fact]
    public void Visual_query_rejects_secret_and_hidden_columns()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد", ["Phone"] = "01001234567", ["Pin"] = "1234" });

        var qSecret = new QueryDef
        {
            Name = "تجسس", TableId = t.Id,
            Columns = [new QueryColumn { Alias = "t", Field = SystemColumns.Id }, new QueryColumn { Alias = "t", Field = "Pin" }]
        };
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.Run(admin, qSecret));

        var role = new RoleDef { Name = "بلا هاتف" };
        role.Permissions.Tables[t.Id] = new TableAccess
        {
            Permissions = TablePermission.All,
            Fields = { [t.Field("Phone")!.Id] = FieldAccess.Hidden }
        };
        var u = CreateUser(sys, admin, "nophone", role);
        var qPhone = new QueryDef
        {
            Name = "هاتف", TableId = t.Id,
            Columns = [new QueryColumn { Alias = "t", Field = SystemColumns.Id }, new QueryColumn { Alias = "t", Field = "Phone" }]
        };
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.Run(u, qPhone));
        Assert.Single(sys.Queries.Run(admin, qPhone).Rows); // administrator unaffected
    }

    [Fact]
    public void Save_ignores_values_for_fields_without_edit_access()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);

        var role = new RoleDef { Name = "محرر محدود الحقول" };
        var ta = new TableAccess { Permissions = TablePermission.All };
        ta.Fields[t.Field("Balance")!.Id] = FieldAccess.ReadOnly;
        ta.Fields[t.Field("Phone")!.Id] = FieldAccess.Hidden;
        role.Permissions.Tables[t.Id] = ta;
        var u = CreateUser(sys, admin, "limiteditor", role);

        // direct engine call smuggling values for non-editable fields: they must not be written
        var id = sys.Records.Save(u, t, null, new Dictionary<string, object?>
            { ["Name"] = "محاولة", ["Balance"] = 999m, ["Phone"] = "0999" }).Id;
        var row = sys.Records.Get(admin, t, id)!;
        Assert.Equal("محاولة", (string)row["Name"]!);
        Assert.True(row["Balance"] is null || Convert.ToDecimal(row["Balance"], System.Globalization.CultureInfo.InvariantCulture) != 999m,
            "Balance must not be written by a user without Edit on the field");
        Assert.True(row["Phone"] is null || (string)row["Phone"]! != "0999",
            "Phone must not be written by a user without Edit on the field");
    }

    [Fact]
    public void Optimistic_concurrency_conflict_is_detected()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أول" }).Id;
        var version = Convert.ToInt64(sys.Records.Get(admin, t, id)![SystemColumns.Version], System.Globalization.CultureInfo.InvariantCulture);

        sys.Records.Save(admin, t, id, new Dictionary<string, object?> { ["Name"] = "ثانٍ" }, new SaveOptions { ExpectedVersion = version });
        var ex = Assert.ThrowsAny<HudHudException>(() =>
            sys.Records.Save(admin, t, id, new Dictionary<string, object?> { ["Name"] = "ثالث متأخر" }, new SaveOptions { ExpectedVersion = version }));
        Assert.Equal(ErrorCategory.Conflict, ex.Category);
        Assert.Equal("ثانٍ", (string)sys.Records.Get(admin, t, id)!["Name"]!);
    }

    [Fact]
    public void Sort_field_injection_is_rejected_and_table_survives()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد" });

        Assert.ThrowsAny<HudHudException>(() => sys.Records.List(admin,
            new RecordQuery { Table = t, Sort = [new SortSpec { Path = "Name; DROP TABLE Customers; --" }] }));
        Assert.Equal(1, sys.Records.Count(admin, t));
    }

    [Fact]
    public void Identifier_quoting_rejects_embedded_quotes()
    {
        Assert.Equal("\"Customers\"", Identifiers.Q("Customers"));
        Assert.ThrowsAny<HudHudException>(() => Identifiers.Q("x\"; DROP TABLE t; --"));
    }

    // -------------------------------------------------------------------------------------------------- accounts

    [Fact]
    public void Local_sessions_are_revoked_on_disable_password_reset_and_delete()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد" });

        var role = new RoleDef { Name = "مشاهد محلي" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View };
        sys.Users.SaveRole(admin, role);
        sys.Users.SaveUser(admin, new UserAccount { UserName = "local1", DisplayName = "محلي", RoleIds = [role.Id] }, "User@12345");
        var uid = sys.Users.FindUser("local1")!.Id;

        var local = sys.Login("local1", "User@12345");
        Assert.Single(sys.Records.List(local, new RecordQuery { Table = t }).Rows);

        // disabling kills the live session immediately, and blocks new logins
        sys.Users.SetActive(admin, uid, false);
        Assert.ThrowsAny<HudHudException>(() => sys.Records.List(local, new RecordQuery { Table = t }));
        Assert.ThrowsAny<HudHudException>(() => sys.Login("local1", "User@12345"));

        // reactivation does not resurrect the old session; a fresh login works
        sys.Users.SetActive(admin, uid, true);
        Assert.ThrowsAny<HudHudException>(() => sys.Records.List(local, new RecordQuery { Table = t }));
        var local2 = sys.Login("local1", "User@12345");
        Assert.Single(sys.Records.List(local2, new RecordQuery { Table = t }).Rows);

        // password reset revokes live sessions; the new password signs in
        sys.Users.ResetPassword(admin, uid, "Reset@12345", mustChange: false);
        Assert.ThrowsAny<HudHudException>(() => sys.Records.List(local2, new RecordQuery { Table = t }));
        var local3 = sys.Login("local1", "Reset@12345");
        Assert.Single(sys.Records.List(local3, new RecordQuery { Table = t }).Rows);

        // deletion revokes too
        sys.Users.DeleteUser(admin, uid);
        Assert.ThrowsAny<HudHudException>(() => sys.Records.List(local3, new RecordQuery { Table = t }));
    }

    [Fact]
    public void Platform_login_messages_do_not_enumerate_accounts()
    {
        var sec = _env.Platform.Security;
        var disabled = _env.NewPlatformUser("ghost1");
        sec.SetActive(_env.PlatformAdmin, disabled.AccountId, false);
        var active = _env.NewPlatformUser("active1");

        string MessageOf(Action attempt)
        {
            try { attempt(); return "<no error>"; }
            catch (HudHudException ex) { return ex.Message; }
        }

        var unknown = MessageOf(() => sec.Login("no_such_user_zx", "Whatever@1"));
        var wrongPassword = MessageOf(() => sec.Login("active1", "Wrong@123"));
        var disabledMsg = MessageOf(() => sec.Login("ghost1", "User@12345"));
        Assert.Equal(unknown, wrongPassword);
        Assert.Equal(unknown, disabledMsg);
    }

    [Fact]
    public void Platform_lockout_and_password_change_end_other_sessions()
    {
        var sec = _env.Platform.Security;
        var first = _env.NewPlatformUser("lockme");
        var second = sec.Login("lockme", "User@12345");

        // own password change requires the current password and ends the other session
        Assert.ThrowsAny<HudHudException>(() => sec.ChangeOwnPassword(first, "Wrong@123", "NewPass@999"));
        sec.ChangeOwnPassword(first, "User@12345", "NewPass@999");
        Assert.ThrowsAny<HudHudException>(() => sec.Verify(second));
        Assert.ThrowsAny<HudHudException>(() => sec.Login("lockme", "User@12345")); // old password dead
        var third = sec.Login("lockme", "NewPass@999");
        Assert.NotNull(third);

        // five failures lock the account even for the correct password; reactivation unlocks
        HudHudException? last = null;
        for (var i = 0; i < 5; i++)
        {
            try { sec.Login("lockme", "Bad@12345"); }
            catch (HudHudException ex) { last = ex; }
        }
        Assert.NotNull(last);
        var locked = Assert.ThrowsAny<HudHudException>(() => sec.Login("lockme", "NewPass@999"));
        Assert.Contains("مقفل", locked.Message);
        sec.SetActive(_env.PlatformAdmin, third.AccountId, true);
        Assert.NotNull(sec.Login("lockme", "NewPass@999"));
    }

    [Fact]
    public void Last_active_platform_admin_cannot_be_disabled()
    {
        Assert.ThrowsAny<HudHudException>(() =>
            _env.Platform.Security.SetActive(_env.PlatformAdmin, _env.PlatformAdmin.AccountId, false));
    }

    // ---------------------------------------------------------------------------------------------------- files

    [Fact]
    public void Attachment_junction_escape_is_rejected()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد" }).Id;
        var src = Path.Combine(_env.Root, "real.txt");
        File.WriteAllText(src, "محتوى حقيقي");
        var att = sys.Attachments.Add(admin, src, t.Id, id);
        Assert.EndsWith("real.txt", att.FileName);
        Assert.True(File.Exists(sys.Attachments.FullPath(att))); // legitimate path still resolves

        var outside = Path.Combine(_env.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "سر");
        var junction = Path.Combine(sys.Context.Paths.Attachments, "linkdir");
        try { Directory.CreateSymbolicLink(junction, outside); }
        catch (Exception ex) { Assert.Fail($"symlink creation unavailable in this environment: {ex.Message}"); }

        Assert.ThrowsAny<HudHudException>(() =>
            sys.Attachments.FullPath(new AttachmentInfo { StoredPath = Path.Combine("linkdir", "secret.txt") }));
    }

    [Fact]
    public void Archive_extraction_rejects_traversal_and_oversized_totals()
    {
        var dest = Path.Combine(_env.Root, "extract");
        Directory.CreateDirectory(dest);

        using (var ms = ZipWith(("../evil.txt", "boom")))
        using (var zip = new ZipArchive(ms))
            Assert.ThrowsAny<HudHudException>(() => ArchiveTools.ExtractSafe(zip, dest));
        Assert.False(File.Exists(Path.Combine(_env.Root, "evil.txt")));

        using (var ms = ZipWith(("a.txt", new string('a', 500)), ("sub/b.txt", new string('b', 500))))
        using (var zip = new ZipArchive(ms))
            Assert.ThrowsAny<HudHudException>(() => ArchiveTools.ExtractSafe(zip, dest, maxTotalBytes: 100));
    }

    [Fact]
    public void CopyBounded_aborts_at_cap_and_hashes_correctly()
    {
        var data = new byte[1000];
        new Random(42).NextBytes(data);

        using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        using (var src = new MemoryStream(data))
        using (var dst = new MemoryStream())
            Assert.ThrowsAny<HudHudException>(() => AttachmentService.CopyBounded(src, dst, 100, sha));

        using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        using (var src = new MemoryStream(data))
        using (var dst = new MemoryStream())
        {
            var copied = AttachmentService.CopyBounded(src, dst, 10_000, sha);
            Assert.Equal(1000, copied);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(data)), Convert.ToHexString(sha.GetHashAndReset()));
        }
    }

    private static MemoryStream ZipWith(params (string Name, string Content)[] entries)
    {
        var ms = new MemoryStream();
        using (var za = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                var e = za.CreateEntry(name);
                using var w = new StreamWriter(e.Open());
                w.Write(content);
            }
        return ms;
    }

    // ---------------------------------------------------------------------------------- backup / corruption

    [Fact]
    public void Tampered_backup_is_rejected_and_system_stays_intact()
    {
        var (info, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "قبل العبث" });
        _env.Close(sys);

        var backup = _env.Platform.Backup(_env.PlatformAdmin, info.SystemId, "manual", password: "Backup#123");
        var bytes = File.ReadAllBytes(backup.Path);
        Assert.True(bytes.Length > 4096);
        for (var i = bytes.Length / 2; i < bytes.Length / 2 + 64; i++) bytes[i] ^= 0xFF;
        File.WriteAllBytes(backup.Path, bytes);

        Assert.False(_env.Platform.VerifyBackup(_env.PlatformAdmin, backup.Path, "Backup#123").Ok);
        Assert.ThrowsAny<HudHudException>(() => _env.Platform.Restore(_env.PlatformAdmin, info.SystemId, backup.Path, "Backup#123"));

        var (sys2, admin2) = _env.Open(info.SystemId);
        var t2 = sys2.Context.Design.Table("Customers")!;
        Assert.Equal(["قبل العبث"], sys2.Records.List(admin2, new RecordQuery { Table = t2 }).Rows.Select(r => (string)r["Name"]!));
    }

    [Fact]
    public void Corrupted_database_fails_closed_without_silent_recreation()
    {
        var (info, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "يبقى" });
        var dbPath = sys.Context.Paths.Database;
        _env.Close(sys);

        var before = new FileInfo(dbPath).Length;
        Assert.True(before > 4096, "system database should be a real SQLite file");
        using (var fs = new FileStream(dbPath, FileMode.Open, FileAccess.ReadWrite))
        {
            fs.Seek(100, SeekOrigin.Begin);
            var buf = new byte[16];
            fs.ReadExactly(buf);
            for (var i = 0; i < buf.Length; i++) buf[i] ^= 0xFF;
            fs.Seek(100, SeekOrigin.Begin);
            fs.Write(buf, 0, buf.Length);
        }
        foreach (var suffix in new[] { "-wal", "-shm" })
            if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix);

        var failed = false;
        try
        {
            var (sys2, admin2) = _env.Open(info.SystemId);
            var t2 = sys2.Context.Design.Table("Customers")!;
            sys2.Records.List(admin2, new RecordQuery { Table = t2 });
        }
        catch (Exception)
        {
            failed = true; // any loud failure is acceptable; silent success would be data-loss camouflage
        }
        Assert.True(failed, "a corrupted database must fail closed, never open as an empty replacement");
        Assert.Equal(before, new FileInfo(dbPath).Length);
    }

    [Fact]
    public void Must_change_password_gates_the_session_until_changed()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد" });

        var role = new RoleDef { Name = "مشاهد مؤقت" };
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View };
        sys.Users.SaveRole(admin, role);
        sys.Users.SaveUser(admin, new UserAccount { UserName = "temp1", DisplayName = "مؤقت", RoleIds = [role.Id] }, "Start@12345");
        var uid = sys.Users.FindUser("temp1")!.Id;
        sys.Users.ResetPassword(admin, uid, "Temp@12345", mustChange: true);

        // the temporary password signs in, but every engine demand is gated until the password is changed
        var temp = sys.Login("temp1", "Temp@12345");
        var blocked = Assert.ThrowsAny<HudHudException>(() => sys.Records.List(temp, new RecordQuery { Table = t }));
        Assert.Contains("تغيير كلمة المرور", blocked.Message);

        sys.Users.ChangeOwnPassword(temp, "Temp@12345", "Mine@12345");
        Assert.Single(sys.Records.List(temp, new RecordQuery { Table = t }).Rows);
    }
}
