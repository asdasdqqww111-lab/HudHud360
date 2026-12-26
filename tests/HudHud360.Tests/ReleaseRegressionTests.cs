using System.Globalization;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Design;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Records;
using HudHud360.Engines.Templates;
using HudHud360.Reporting;
using HudHud360.Security;
using Xunit;
using S = HudHud360.Domain.Platform.WarehouseSchema;

namespace HudHud360.Tests;

public sealed class ReleaseRegressionTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Classic_report_checks_print_and_export_independently(bool exporting)
    {
        var (_, sys, admin) = _env.NewSystem();
        var table = TestEnv.AddCustomers(sys, admin);
        var role = new RoleDef { Name="Test" };
        role.Permissions.Tables[table.Id] = new TableAccess { Permissions = TablePermission.View | (exporting ? TablePermission.Export : TablePermission.Print) };
        var user = new UserSession(new UserAccount { Id="viewer", UserName="viewer" }, [role]);
        var report = new ReportDef { TableId=table.Id, Title="Test", Columns=ReportDataBuilder.DefaultColumns(table) };
        Assert.NotNull(ReportDataBuilder.Build(sys, user, report, exporting: exporting));
        Assert.Throws<PermissionDeniedException>(() => ReportDataBuilder.Build(sys, user, report, exporting: !exporting));
    }

    private static Dictionary<string, object?> Named(string name) => new() { ["Name"] = name };

    [Fact]
    public void RollbackTo_discards_nested_operations_and_their_events()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var events = new List<RecordEvent>();
        sys.Records.RecordChanged += events.Add;
        var result = sys.Transactions.Run(admin, "savepoints", tx =>
        {
            var id = tx.Save(t, Named("first"));
            tx.Savepoint("outer");
            tx.Update(t, id, Named("reverted"));
            tx.Savepoint("inner");
            tx.Save(t, Named("discarded"));
            tx.RollbackTo("outer");
            tx.Save(t, Named("last"));
            Assert.Empty(events);
        });
        Assert.True(result.Committed);
        Assert.Equal(2, result.OperationCount);
        Assert.Equal(2, sys.Records.Count(admin, t));
        Assert.Equal(new[] { "first", "last" }, events.Select(e => (string)e.New!["Name"]!));
        Assert.Equal(result.Operations.Select(o => o.Id), events.Select(e => e.Id));
        Assert.Equal("first", sys.Records.Get(admin, t, events[0].Id)!["Name"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Subscriber_failure_after_commit_never_reports_rollback(bool useAsync)
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        const string source = "subscriber-failure";
        var calls = 0;
        sys.Records.RecordChanged += _ =>
        {
            calls++;
            throw new InvalidOperationException("postcommit subscriber");
        };
        var result = useAsync
            ? await sys.Transactions.RunAsync(admin, source, tx =>
            {
                tx.Save(t, Named("committed"));
                return Task.CompletedTask;
            })
            : sys.Transactions.Run(admin, source, tx => tx.Save(t, Named("committed")));
        Assert.True(result.Committed);
        Assert.Equal(1, calls);
        Assert.Equal("committed", sys.Records.Get(admin, t, result.LastId)!["Name"]);
        using var db = sys.Context.Db.Open();
        var operations = db.Query<string>("SELECT operation FROM _hh_audit WHERE source = @source", new { source });
        Assert.Contains("معاملة نفّذت", operations);
        Assert.DoesNotContain("معاملة رُجِعت", operations);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Each_suppression_flag_independently_prevents_workflow_events(bool draft, bool skip)
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var events = new List<RecordEvent>();
        sys.Records.RecordChanged += events.Add;
        var result = sys.Transactions.Run(admin, "flags", tx =>
        {
            tx.Save(t, Named("silent"), new SaveOptions { Draft = draft, SkipWorkflows = skip });
            tx.Save(t, Named("visible"));
        });
        Assert.Equal(2, result.OperationCount);
        Assert.Equal(result.LastId, Assert.Single(events).Id);
        using var db = sys.Context.Db.Open();
        Assert.Equal(draft ? 1 : 0, db.ExecuteScalar<int>("SELECT _draft FROM Customers WHERE Name='silent'"));
    }

    [Fact]
    public void Transaction_restore_publishes_restored_not_archived()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, Named("restore")).Id;
        sys.Records.SetArchived(admin, t, id, true);
        var events = new List<RecordEvent>();
        sys.Records.RecordChanged += events.Add;
        sys.Transactions.Run(admin, "restore", tx => tx.Archive(t, id, false));
        var restored = Assert.Single(events);
        Assert.Equal(RecordEventKind.Restored, restored.Kind);
        Assert.Equal(id, restored.Id);
        Assert.Equal(1, sys.Records.Count(admin, t));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Backup_cannot_verify_with_missing_or_same_size_corrupt_attachment(bool missing)
    {
        var (info, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, Named("attachment")).Id;
        var path = Path.Combine(_env.Root, "source.txt");
        File.WriteAllText(path, "original");
        var stored = sys.Attachments.FullPath(sys.Attachments.Add(admin, path, t.Id, id));
        _env.Close(sys);
        var platform = _env.Platform;
        var owner = _env.PlatformAdmin;
        var good = platform.Backup(owner, info.SystemId);
        Assert.True(platform.VerifyBackup(owner, good.Path).Ok);
        if (missing) File.Delete(stored);
        else File.WriteAllText(stored, "tampered");
        var destination = Directory.CreateDirectory(Path.Combine(_env.Root, "damaged")).FullName;
        try
        {
            var backup = platform.Backup(owner, info.SystemId, destinationFolder: destination);
            Assert.False(platform.VerifyBackup(owner, backup.Path).Ok);
        }
        catch (HudHudException) { /* Refusing the damaged backup is also valid. */ }
    }

    [Fact]
    public void Design_write_fault_rolls_back_schema_and_design_together()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        DesignOps.AddTable(d, "اختبار", "FaultProbe");
        using var db = sys.Context.Db.Open();
        const string snapshot = "SELECT json, version FROM _hh_design WHERE id=1";
        var before = db.QuerySingle<(string Json, int Version)>(snapshot);
        // A TEMP trigger would not be visible to SaveDesign's own connection.
        db.Execute("""
            CREATE TRIGGER fail_design BEFORE INSERT ON _hh_design
            BEGIN SELECT RAISE(ABORT, 'injected design fault'); END;
            CREATE TRIGGER fail_design_update BEFORE UPDATE ON _hh_design
            BEGIN SELECT RAISE(ABORT, 'injected design fault'); END;
            """);
        var error = Record.Exception(() => { sys.Context.SaveDesign(d, admin); });
        Assert.NotNull(error);
        Assert.Contains("injected design fault", error.ToString());
        Assert.Equal(before, db.QuerySingle<(string Json, int Version)>(snapshot));
        Assert.Null(sys.Context.Design.Table("FaultProbe"));
        Assert.Equal(0, db.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='FaultProbe'"));
    }

    [Fact]
    public void Csv_table_export_includes_all_100001_data_rows()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        DesignOps.AddTable(d, "تصدير", "CsvRows");
        sys.Context.SaveDesign(d, admin);
        using (var db = sys.Context.Db.Open())
            db.Execute("""
                WITH RECURSIVE seq(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM seq WHERE i<100001)
                INSERT INTO CsvRows(Name) SELECT 'row-' || i FROM seq;
                """);
        var file = Path.Combine(_env.Root, "all.csv");
        new ExportService(() => sys).ExportTable(admin, sys.Context.Design.Table("CsvRows")!, "csv", file);
        var lines = File.ReadLines(file).Skip(1).ToHashSet();
        Assert.Equal(100001, lines.Count);
        Assert.Equal(100002, File.ReadLines(file).Count());
    }

    [Fact]
    public void DateReached_processes_501_due_records_once_under_ar_SA()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        var table = DesignOps.AddTable(d, "المواعيد", "Deadlines");
        DesignOps.AddField(d, table, "التاريخ", FieldType.Date, name: "Due");
        var wf = new WorkflowDef
        {
            Name = "Due notice",
            Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.DateReached, TableId = table.Id, FieldId = table.Field("Due")!.Id },
            Steps = [new WorkflowStep { Name = "Notify", Type = WorkflowStepType.Notify, Params = { ["Title"] = "Due" } }]
        };
        d.Workflows.Add(wf);
        sys.Context.SaveDesign(d, admin);
        using (var db = sys.Context.Db.Open())
            db.Execute("""
                WITH RECURSIVE seq(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM seq WHERE i<=501)
                INSERT INTO Deadlines(Name, Due) SELECT 'entry-' || i, CASE WHEN i=502 THEN '2099-01-01' ELSE '2020-01-01' END FROM seq;
                """);
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            sys.Workflows.Tick();
            Assert.Equal(501, sys.Workflows.Runs(wf.Id, 503).Count);
            sys.Workflows.Tick();
            var runs = sys.Workflows.Runs(wf.Id, 503);
            Assert.Equal(Enumerable.Range(1, 501).Select(i => (long?)i), runs.Select(r => r.RecordId).OrderBy(id => id));
            Assert.All(runs, r => Assert.Equal("Completed", r.Status));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void Moving_portable_root_reopens_existing_system_at_new_location()
    {
        var (info, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, Named("portable")).Id;
        _env.Close(sys);
        var folder = Directory.CreateDirectory(_env.Root + "-moved").FullName;
        var paths = new PlatformPaths(PlatformPaths.DefaultPortableRoot(folder));
        Directory.Move(_env.Root, paths.Root);
        try
        {
            var platform = new PlatformService(paths, new KeyFileProtector(Path.Combine(paths.Root, "keys", "test.key")));
            var owner = platform.Security.Login(TestEnv.OwnerName, TestEnv.AdminPassword);
            using var moved = platform.Open(owner, info.SystemId);
            var session = platform.Security.IssueSystemSession(owner, moved);
            Assert.Equal(paths.SystemFolder(info.SystemId), moved.Context.Info.StoragePath);
            Assert.Equal("portable", moved.Records.Get(session, moved.Context.Design.Table("Customers")!, id)!["Name"]);
        }
        finally
        {
            SqliteDb.ReleaseAll();
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Concurrent_updates_to_one_movement_keep_the_stored_balance_consistent()
    {
        var (_, sys, admin) = _env.NewSystem("", HudHudWarehouseTemplate.Id);
        var items = sys.Context.Design.Table(S.Items)!;
        var movements = sys.Context.Design.Table(S.StockMovements)!;
        var item = sys.Records.Save(admin, items, null, new Dictionary<string, object?>
        {
            ["Name"] = "A", ["ItemType"] = "مخزني", ["Unit"] = "قطعة", ["IsActive"] = true
        }).Id;
        var warehouse = sys.Warehouse;
        var id = warehouse.Save(admin, new Dictionary<string, object?>
        {
            ["ItemID"] = item, ["MovementDate"] = "2026-01-10", ["InboundQty"] = 1d
        }, S.TypeIn).MovementId;
        const int workers = 6;
        for (var round = 0; round < 8; round++)
        {
            using var gate = new Barrier(workers);
            var errors = new Exception?[workers];
            var quantities = Enumerable.Range(2 + round * workers, workers).ToArray();
            var threads = quantities.Select((qty, i) => new Thread(() =>
            {
                var input = new Dictionary<string, object?> { ["InboundQty"] = (double)qty };
                gate.SignalAndWait();
                try { warehouse.Update(admin, id, input); }
                catch (Exception ex) { errors[i] = ex; }
            })).ToArray();
            foreach (var thread in threads) thread.Start();
            foreach (var thread in threads) thread.Join();
            foreach (var error in errors.OfType<Exception>())
                Assert.Equal(ErrorCategory.Conflict, Assert.IsAssignableFrom<HudHudException>(error).Category);
            var stored = Convert.ToDecimal(sys.Records.Get(admin, movements, id)!["InboundQty"]);
            Assert.Contains(stored, quantities.Where((_, i) => errors[i] is null).Select(q => (decimal)q));
            Assert.Equal(stored, warehouse.Balance(admin, item));
        }
    }
}
