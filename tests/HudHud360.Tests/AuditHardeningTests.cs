using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Design;
using HudHud360.Engines.Files;
using HudHud360.Engines.Records;
using HudHud360.Engines.System;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>
/// Regressions from the full-platform audit: free-form SQL must not disguise secret columns or reach
/// metadata tables, schema-qualified/comma-joined tables must still demand View, drafts need a real
/// permission, and attachment paths must stay inside the Attachments folder. Plus one end-to-end chain:
/// design → validated save → visual query → secret reveal → backup → restore → integrity.
/// </summary>
[Trait("Category", "SecurityTests")]
public class AuditHardeningTests : IDisposable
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
        var role = new RoleDef { Name = "مشغّل استعلامات" };
        role.Permissions.Actions[UserSession.ActionKeys.QueryRun] = true;
        return role;
    }

    [Fact]
    public void RunSql_cannot_undisguise_secret_columns()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد", ["Pin"] = "1234" });

        // alias renaming, qualified reference, derived table, CTE, expression and ordering leaks must all be rejected
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT \"Pin\" AS Innocent FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT c.\"Pin\" FROM \"Customers\" c"));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT x.Innocent FROM (SELECT \"Pin\" AS Innocent FROM \"Customers\") x"));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "WITH cte AS (SELECT \"Pin\" AS Innocent FROM \"Customers\") SELECT * FROM cte"));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT \"Name\" || \"Pin\" FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT \"Name\" FROM \"Customers\" ORDER BY \"Pin\""));

        // positive controls: plain reads and innocent output aliases work.
        // (An output column *named* like a secret field stays rejected by the post-execution check —
        //  deliberate defense in depth: provenance of output names cannot be proven after execution.)
        var plain = sys.Queries.RunSql(admin, "SELECT \"Name\" FROM \"Customers\"");
        Assert.Single(plain.Rows);
        Assert.Equal("أحمد", plain.Rows[0][0]);
        var aliased = sys.Queries.RunSql(admin, "SELECT \"Name\" AS CustomerName FROM \"Customers\"");
        Assert.Equal("أحمد", aliased.Rows[0][0]);

        // successful runs are audited
        Assert.Contains(sys.Audit.Query(new AuditFilter { Limit = 50 }, admin), e => e.Operation == "تشغيل استعلام SQL");
    }

    [Fact]
    public void RunSql_rejects_metadata_and_unknown_tables_but_keeps_ctes()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد" });

        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT * FROM _hh_users"));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT * FROM sqlite_master"));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(admin, "SELECT \"Name\" FROM \"NoSuchTable\""));

        // CTEs over design tables still work
        var cte = sys.Queries.RunSql(admin, "WITH x AS (SELECT \"Name\" FROM \"Customers\") SELECT * FROM x");
        Assert.Single(cte.Rows);
        Assert.Equal("أحمد", cte.Rows[0][0]);
    }

    [Fact]
    public void RunSql_schema_qualified_tables_still_demand_view_permission()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أحمد" });

        // the tokenizer strips schema prefixes down to the physical table name
        Assert.Contains("Customers", QueryService.ReferencedTables("SELECT * FROM main.\"Customers\""));
        Assert.Contains("Customers", QueryService.ReferencedTables("SELECT * FROM \"main\".\"Customers\""));

        var runner = CreateUser(sys, admin, "runner", SqlRunnerRole()); // QueryRun only, no table rights at all
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(runner, "SELECT \"Name\" FROM \"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(runner, "SELECT \"Name\" FROM main.\"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(runner, "SELECT \"Name\" FROM \"main\".\"Customers\""));
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(runner, "SELECT \"Name\" FROM main.Customers"));

        // without the QueryRun action even designing a valid query is denied in the engine
        var plain = CreateUser(sys, admin, "plain");
        Assert.ThrowsAny<HudHudException>(() => sys.Queries.RunSql(plain, "SELECT \"Name\" FROM \"Customers\""));
    }

    [Fact]
    public void RunSql_comma_join_demands_view_on_every_table()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var d = sys.Context.CloneDesign();
        var t2 = DesignOps.AddTable(d, "الحسابات", "Accounts");
        DesignOps.Scaffold(d, t2);
        sys.Context.SaveDesign(d, admin.UserName);

        var role = SqlRunnerRole();
        role.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View }; // Customers only
        var runner = CreateUser(sys, admin, "comma", role);

        Assert.ThrowsAny<HudHudException>(() =>
            sys.Queries.RunSql(runner, "SELECT \"Customers\".\"Name\" FROM \"Customers\", \"Accounts\""));

        // the same statement is fine for the administrator (empty tables → no rows)
        var ok = sys.Queries.RunSql(admin, "SELECT \"Customers\".\"Name\" FROM \"Customers\", \"Accounts\"");
        Assert.Empty(ok.Rows);
    }

    [Fact]
    public void CreateDraft_requires_add_or_edit_permission()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);

        var viewerRole = new RoleDef { Name = "مشاهد فقط" };
        viewerRole.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View };
        var viewer = CreateUser(sys, admin, "viewer", viewerRole);
        Assert.ThrowsAny<HudHudException>(() =>
            sys.Records.CreateDraft(viewer, null, t, null, new Dictionary<string, object?> { ["Name"] = "مسودة" }));

        var editorRole = new RoleDef { Name = "محرر" };
        editorRole.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.All };
        var editor = CreateUser(sys, admin, "editor2", editorRole);
        var draftId = sys.Records.CreateDraft(editor, null, t, null, new Dictionary<string, object?> { ["Name"] = "مسودة" });
        Assert.NotNull(draftId);
        Assert.Single(sys.Records.Drafts(editor, t.Id));
        sys.Records.DeleteDraft(editor, draftId!.Value);
        Assert.Empty(sys.Records.Drafts(editor, t.Id));
    }

    [Fact]
    public void Attachment_fullpath_rejects_traversal_and_sibling_prefix()
    {
        var (_, sys, _) = _env.NewSystem();

        Assert.ThrowsAny<HudHudException>(() =>
            sys.Attachments.FullPath(new AttachmentInfo { StoredPath = "..\\secret.txt" }));
        // sibling folder sharing the root's name prefix must not pass the containment check
        Assert.ThrowsAny<HudHudException>(() =>
            sys.Attachments.FullPath(new AttachmentInfo { StoredPath = "..\\AttachmentsEvil\\evil.txt" }));

        var ok = sys.Attachments.FullPath(new AttachmentInfo { StoredPath = Path.Combine("2026", "12", "x.txt") });
        Assert.EndsWith("x.txt", ok);
    }

    [Fact]
    public void End_to_end_validation_query_backup_restore()
    {
        var (info, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);

        // design rule enforcement: Status is a choice field, an out-of-list value is a validation error
        Assert.ThrowsAny<HudHudException>(() =>
            sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "مخالف", ["Status"] = "غير موجودة" }));

        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "عميل التدقيق", ["Pin"] = "9876" }).Id;

        // visual query path sees the saved row (id column + Name)
        var q = new QueryDef
        {
            Name = t.DisplayName,
            TableId = t.Id,
            Columns = [new QueryColumn { Alias = "t", Field = SystemColumns.Id }, new QueryColumn { Alias = "t", Field = "Name" }]
        };
        var rows = sys.Queries.Run(admin, q).Rows;
        Assert.Single(rows);
        Assert.Equal("عميل التدقيق", rows[0][1]);

        // secret is revealable only through the audited, permission-checked path
        Assert.Equal("9876", sys.Records.RevealSecret(admin, t, id, t.Field("Pin")!.Id));

        _env.Close(sys);
        var backup = _env.Platform.Backup(_env.PlatformAdmin, info.SystemId, "manual", password: "Backup#123", note: "تدقيق");
        Assert.True(_env.Platform.VerifyBackup(_env.PlatformAdmin, backup.Path, "Backup#123").Ok);

        var (sys2, admin2) = _env.Open(info.SystemId);
        var t2 = sys2.Context.Design.Table("Customers")!;
        sys2.Records.Save(admin2, t2, null, new Dictionary<string, object?> { ["Name"] = "بعد النسخ" });
        _env.Close(sys2);

        _env.Platform.Restore(_env.PlatformAdmin, info.SystemId, backup.Path, "Backup#123");
        var (sys3, admin3) = _env.Open(info.SystemId);
        var t3 = sys3.Context.Design.Table("Customers")!;
        Assert.Equal(["عميل التدقيق"], sys3.Records.List(admin3, new RecordQuery { Table = t3 }).Rows.Select(r => (string)r["Name"]!));
        Assert.Equal("9876", sys3.Records.RevealSecret(admin3, t3, id, t3.Field("Pin")!.Id));
        Assert.Empty(_env.Platform.CheckIntegrity(_env.PlatformAdmin, info.SystemId).Problems);
    }
}
