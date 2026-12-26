using HudHud360.Domain.Data;
using HudHud360.Data.Records;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Logic;
using HudHud360.Reporting.Import;
using HudHud360.Engines;
using HudHud360.Engines.Blocks;
using HudHud360.Engines.Design;
using HudHud360.Engines.Records;
using HudHud360.Engines.Transactions;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Engine-level tests for the general TransactionEngine: atomic multi-record operations with all-or-nothing
/// semantics, savepoint-based partial rollback, and the guarantee that a rolled-back transaction leaves NO
/// partial, inconsistent data behind. These verify the database itself, not the UI.
/// </summary>
public class TransactionEngineTests : IClassFixture<TestEnv>
{
    private readonly TestEnv _env;

    public TransactionEngineTests(TestEnv env) => _env = env;

    private (SystemServices sys, UserSession s, TableDef t1, TableDef t2) Setup()
    {
        var (info, sys, admin) = _env.NewSystem("محرك معاملات_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        var d = sys.Context.CloneDesign();
        var t1 = DesignOps.AddTable(d, "الحركة", "Movements", withNameField: false);
        DesignOps.AddField(d, t1, "الصنف", FieldType.ShortText, required: true, name: "Item");
        DesignOps.AddField(d, t1, "الكمية", FieldType.Decimal, name: "Qty");
        DesignOps.AddField(d, t1, "النوع", FieldType.SingleChoice, name: "Type", choices: ["وارد", "صادر"]);
        DesignOps.Scaffold(d, t1);

        var t2 = DesignOps.AddTable(d, "المجموع", "Sums", withNameField: false);
        DesignOps.AddField(d, t2, "الاسم", FieldType.ShortText, name: "Name");
        DesignOps.AddField(d, t2, "القيمة", FieldType.Decimal, name: "Value");
        DesignOps.Scaffold(d, t2);

        sys.Context.SaveDesign(d, admin);
        return (sys, admin, sys.Context.Design.Table("Movements")!, sys.Context.Design.Table("Sums")!);
    }

    [Fact]
    public void Tx_Commit_Persists_All_Operations()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            var result = sys.Transactions.Run(s, "اختبار إ commit", scope =>
            {
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 10m, ["Type"] = "وارد" });
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 20m, ["Type"] = "صادر" });
                scope.Save(t2, new Dictionary<string, object?> { ["Name"] = "مجموع", ["Value"] = 30m });
            });

            Assert.True(result.Committed);
            Assert.Equal(3, result.OperationCount);
            Assert.Equal(2, sys.Records.Count(s, t1));
            Assert.Equal(1, sys.Records.Count(s, t2));
        }
    }

    [Fact]
    public void Tx_Rollback_First_Step_Leaves_No_Data()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            Action act = () => sys.Transactions.Run(s, "فشل أولى", scope =>
            {
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 10m, ["Type"] = "وارد" });
                throw new HudHud360.Core.Common.HudHudException(HudHud360.Core.Common.ErrorCategory.Validation, "فشل قسمي");
            });

            Assert.Throws<HudHud360.Core.Common.HudHudException>(act);
            Assert.Equal(0, sys.Records.Count(s, t1));
        }
    }

    [Fact]
    public void Tx_Rollback_Middle_Step_Leaves_No_Data()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            Action act = () => sys.Transactions.Run(s, "فشل وسطي", scope =>
            {
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 10m, ["Type"] = "وارد" });
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 20m, ["Type"] = "صادر" });
                scope.Save(t2, new Dictionary<string, object?> { ["Name"] = "مجموع", ["Value"] = 30m });
                throw new HudHud360.Core.Common.HudHudException(HudHud360.Core.Common.ErrorCategory.Validation, "فشل أخير");
            });

            Assert.Throws<HudHud360.Core.Common.HudHudException>(act);
            Assert.Equal(0, sys.Records.Count(s, t1));
            Assert.Equal(0, sys.Records.Count(s, t2));
        }
    }

    [Fact]
    public void Tx_Rollback_Last_Step_Leaves_No_Data()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            Action act = () => sys.Transactions.Run(s, "فشل أخير", scope =>
            {
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 10m, ["Type"] = "وارد" });
                scope.Save(t2, new Dictionary<string, object?> { ["Name"] = "مجموع", ["Value"] = 30m });
                scope.Save(t1, new Dictionary<string, object?> { ["Qty"] = 5m }); // missing required Item
            });

            Assert.Throws<HudHud360.Core.Common.ValidationFailedException>(act);
            Assert.Equal(0, sys.Records.Count(s, t1));
            Assert.Equal(0, sys.Records.Count(s, t2));
        }
    }

    [Fact]
    public void Tx_Savepoint_Partial_Rollback_Keeps_Earlier_Work()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            sys.Transactions.Run(s, "savepoint", scope =>
            {
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 10m, ["Type"] = "وارد" });
                scope.Savepoint("sp1");
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 20m, ["Type"] = "صادر" });
                scope.RollbackTo("sp1");
                scope.Save(t2, new Dictionary<string, object?> { ["Name"] = "بعد", ["Value"] = 1m });
            });

            Assert.Equal(1, sys.Records.Count(s, t1));
            Assert.Equal(1, sys.Records.Count(s, t2));
            var row = sys.Records.List(s, new RecordQuery { Table = t1 }).Rows.First();
            Assert.Equal("أ", row["Item"]);
        }
    }

    [Fact]
    public void Tx_Rollback_Does_Not_Fire_AfterSave_SideEffects()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            var fired = 0;
            sys.Records.RecordChanged += _ => fired++;

            Action act = () => sys.Transactions.Run(s, "لا آثار", scope =>
            {
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 10m, ["Type"] = "وارد" });
                throw new HudHud360.Core.Common.HudHudException(HudHud360.Core.Common.ErrorCategory.Validation, "فشل");
            });

            Assert.Throws<HudHud360.Core.Common.HudHudException>(act);
            Assert.Equal(0, fired);
        }
    }

    [Fact]
    public void Tx_Delete_And_Update_Are_Atomic()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            var id1 = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 10m, ["Type"] = "وارد" }).Id;
            var id2 = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 20m, ["Type"] = "صادر" }).Id;

            sys.Transactions.Run(s, "حذف+تعديل", scope =>
            {
                scope.Delete(t1, id2);
                scope.Update(t1, id1, new Dictionary<string, object?> { ["Qty"] = 99m });
            });

            Assert.Equal(1, sys.Records.Count(s, t1));
            var row = sys.Records.Get(s, t1, id1)!;
            Assert.Equal(99m, Convert.ToDecimal(row["Qty"]));
        }
    }

    [Fact]
    public void Tx_Rollback_On_Delete_Keeps_Record()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            var id1 = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 10m, ["Type"] = "وارد" }).Id;
            var id2 = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 20m, ["Type"] = "صادر" }).Id;

            Action act = () => sys.Transactions.Run(s, "حذف فاشل", scope =>
            {
                scope.Delete(t1, id2);
                scope.Save(t1, new Dictionary<string, object?> { ["Qty"] = 5m }); // missing Item
            });

            Assert.Throws<HudHud360.Core.Common.ValidationFailedException>(act);
            Assert.Equal(2, sys.Records.Count(s, t1));
        }
    }

    private static BlockDefinition MakeTxnRun(TableDef t1, string values, string? failAfter = null)
    {
        var inner = new BlockGraph();
        var n1 = new BlockNode { Id = "n1", BlockId = "auto.start" };
        var n2 = new BlockNode { Id = "n2", BlockId = "data.create", Props = new() { ["table"] = t1.Id, ["values"] = values } };
        inner.Nodes.Add(n1); inner.Nodes.Add(n2);
        inner.Links.Add(new BlockLink { FromNodeId = "n1", FromPort = "next", ToNodeId = "n2", ToPort = "in" });
        BlockNode? last = n2;
        if (failAfter is not null)
        {
            // a second create that violates a validation rule (missing required Item) -> fails inside the transaction
            var n3 = new BlockNode { Id = "n3", BlockId = "data.create", Props = new() { ["table"] = t1.Id, ["values"] = "Qty=5" } };
            inner.Nodes.Add(n3);
            inner.Links.Add(new BlockLink { FromNodeId = "n2", FromPort = "next", ToNodeId = "n3", ToPort = "in" });
            last = n3;
        }
        return new BlockDefinition
        {
            BlockId = "txn.run", Name = "معاملة", Inner = inner,
            Ports =
            [
                new PortDef { Name = "in", Direction = PortDirection.Input, Type = PortType.Flow },
                new PortDef { Name = "next", Direction = PortDirection.Output, Type = PortType.Flow }
            ],
            Exposed =
            [
                new ExposedPort { Name = "in", InnerNodeId = "n1", InnerPort = "next" },
                new ExposedPort { Name = "next", InnerNodeId = last.Id, InnerPort = "next" }
            ]
        };
    }

    private static BlockGraph MakeTxnGraph()
    {
        var graph = new BlockGraph();
        graph.Nodes.Add(new BlockNode { Id = "start", BlockId = "auto.start" });
        graph.Nodes.Add(new BlockNode { Id = "root", BlockId = "txn.run" });
        graph.Links.Add(new BlockLink { FromNodeId = "start", FromPort = "next", ToNodeId = "root", ToPort = "in" });
        return graph;
    }

    [Fact]
    public async Task Txn_Run_Block_Commits_Inner_Data_Create()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            var def = MakeTxnRun(t1, "Item=أ\nQty=10\nType=وارد");
            var be = new BlockEngine(sys, () => [def]);
            var graph = MakeTxnGraph();
            var result = await be.RunAsync(graph, new BlockRunContext { Session = s });

            Assert.True(result.Success);
            Assert.Equal(1, sys.Records.Count(s, t1));
        }
    }

    [Fact]
    public async Task Txn_Run_Block_Rolls_Back_Inner_On_Failure()
    {
        var (sys, s, t1, t2) = Setup();
        using (sys)
        {
            var def = MakeTxnRun(t1, "Item=أ\nQty=10\nType=وارد", failAfter: "فشل في المخطط");
            var be = new BlockEngine(sys, () => [def]);
            var graph = MakeTxnGraph();
            var result = await be.RunAsync(graph, new BlockRunContext { Session = s });

            Assert.False(result.Success);
            Assert.Equal(0, sys.Records.Count(s, t1));
        }
    }

    // ------------------------------------------------------------------ optimistic concurrency

    private long VersionOf(SystemServices sys, UserSession s, TableDef t, long id) =>
        long.Parse(((sys.Records.Get(s, t, id)!["_version"])?.ToString() ?? "0"), global::System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void Concurrency_Version_Column_Exists_And_Increments()
    {
        var (sys, s, t1, _) = Setup();
        using (sys)
        {
            var saved = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 5, ["Type"] = "وارد" });
            Assert.Equal(1, VersionOf(sys, s, t1, saved.Id)); // new rows start at version 1

            // update with the matching expected version → succeeds and bumps the version
            var v1 = VersionOf(sys, s, t1, saved.Id);
            sys.Records.Save(s, t1, saved.Id, new Dictionary<string, object?> { ["Qty"] = 7 },
                new SaveOptions { ExpectedVersion = v1 });
            Assert.Equal(v1 + 1, VersionOf(sys, s, t1, saved.Id));
        }
    }

    [Fact]
    public void Concurrency_Stale_ExpectedVersion_Raises_Conflict()
    {
        var (sys, s, t1, _) = Setup();
        using (sys)
        {
            var saved = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 5, ["Type"] = "وارد" });
            var v1 = VersionOf(sys, s, t1, saved.Id);

            // a competing writer bumps the version
            sys.Records.Save(s, t1, saved.Id, new Dictionary<string, object?> { ["Qty"] = 99 },
                new SaveOptions { ExpectedVersion = v1 });

            // the original caller, still holding v1, tries to update → conflict
            var ex = Assert.Throws<HudHudException>(() =>
                sys.Records.Save(s, t1, saved.Id, new Dictionary<string, object?> { ["Qty"] = 7 },
                    new SaveOptions { ExpectedVersion = v1 }));
            Assert.Equal(ErrorCategory.Conflict, ex.Category);
        }
    }

    [Fact]
    public void Concurrency_No_ExpectedVersion_Update_Still_Works()
    {
        var (sys, s, t1, _) = Setup();
        using (sys)
        {
            var saved = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 5, ["Type"] = "وارد" });
            // backward-compatible path: no expected version → update always applies (no conflict check)
            sys.Records.Save(s, t1, saved.Id, new Dictionary<string, object?> { ["Qty"] = 7 });
            Assert.Equal(2, VersionOf(sys, s, t1, saved.Id));
        }
    }

    // ------------------------------------------------------------------ lookup / auto-fill engine

    [Fact]
    public void Lookup_Engine_AutoFills_Calculated_Field_From_Related_Record()
    {
        var (info, sys, admin) = _env.NewSystem("محرك lookup_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        var d = sys.Context.CloneDesign();
        var customers = DesignOps.AddTable(d, "العملاء", "Customers", withNameField: false);
        DesignOps.AddField(d, customers, "الاسم", FieldType.ShortText, required: true, name: "Name");
        var orders = DesignOps.AddTable(d, "الطلبات", "Orders", withNameField: false);
        // OneToMany: orders.CustomersId → customers.id
        DesignOps.AddRelation(d, customers, orders, RelationType.OneToMany, ReferentialAction.Cascade);
        var calc = DesignOps.AddField(d, orders, "اسم العميل", FieldType.Calculated, name: "CustomerName");
        calc.Settings.Expression = "=LOOKUP('CustomersId', 'Name')";
        DesignOps.Scaffold(d, customers);
        DesignOps.Scaffold(d, orders);
        sys.Context.SaveDesign(d, admin);

        using (sys)
        {
            var s = admin;
            var cust = sys.Records.Save(s, sys.Context.Design.Table("Customers")!, null,
                new Dictionary<string, object?> { ["Name"] = "أحمد" });
            // creating the order auto-fills CustomerName from the related customer via LOOKUP
            var order = sys.Records.Save(s, sys.Context.Design.Table("Orders")!, null,
                new Dictionary<string, object?> { ["CustomersId"] = cust.Id });
            var fetched = sys.Records.Get(s, sys.Context.Design.Table("Orders")!, order.Id);
            Assert.Equal("أحمد", fetched!["CustomerName"]);
        }
    }

    [Fact]
    public void Lookup_Engine_Returns_Null_When_Relation_Empty()
    {
        var (info, sys, admin) = _env.NewSystem("محرك lookup2_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        var d = sys.Context.CloneDesign();
        var customers = DesignOps.AddTable(d, "العملاء", "Customers", withNameField: false);
        DesignOps.AddField(d, customers, "الاسم", FieldType.ShortText, name: "Name");
        var orders = DesignOps.AddTable(d, "الطلبات", "Orders", withNameField: false);
        DesignOps.AddRelation(d, customers, orders, RelationType.OneToMany, ReferentialAction.Cascade);
        var calc = DesignOps.AddField(d, orders, "اسم العميل", FieldType.Calculated, name: "CustomerName");
        calc.Settings.Expression = "=LOOKUP('CustomersId', 'Name')";
        DesignOps.Scaffold(d, customers);
        DesignOps.Scaffold(d, orders);
        sys.Context.SaveDesign(d, admin);

        using (sys)
        {
            // no related customer → lookup yields null (no crash)
            var order = sys.Records.Save(admin, sys.Context.Design.Table("Orders")!, null,
                new Dictionary<string, object?>());
            var fetched = sys.Records.Get(admin, sys.Context.Design.Table("Orders")!, order.Id);
            Assert.True(Values.IsEmpty(fetched!["CustomerName"]));
        }
    }

    // ------------------------------------------------------------------ transactional import

    private (SystemServices sys, UserSession admin, TableDef t) SetupImport(RuleDef? blockingRule = null)
    {
        var (info, sys, admin) = _env.NewSystem("استيراد_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        var d = sys.Context.CloneDesign();
        var t = DesignOps.AddTable(d, "البيانات", "Data", withNameField: false);
        DesignOps.AddField(d, t, "الصنف", FieldType.ShortText, required: true, name: "Item");
        if (blockingRule is not null) { blockingRule.TableId = t.Id; blockingRule.Triggers = [RuleTrigger.BeforeSave]; d.Rules.Add(blockingRule); }
        DesignOps.Scaffold(d, t);
        sys.Context.SaveDesign(d, admin);
        return (sys, admin, sys.Context.Design.Table("Data")!);
    }

    private static TabularFile File(params string?[][] rows) => new()
    {
        FileName = "test.csv", Headers = ["الصنف"], Rows = [.. rows]
    };

    [Fact]
    public void Import_Commits_All_Valid_Rows_In_One_Transaction()
    {
        var (sys, admin, t) = SetupImport();
        using (sys)
        {
            var imp = new ImportService(sys);
            var result = imp.Import(admin, t, File(["أ"], ["ب"], ["ج"]), ImportService.AutoMap(t, File(["أ"], ["ب"], ["ج"])));
            Assert.Equal(3, result.Inserted);
            // records are visible via a fresh query (committed transaction)
            Assert.Equal(3, sys.Records.Count(admin, t));
        }
    }

    [Fact]
    public void Import_Rolls_Back_Whole_Batch_When_A_Row_Fails_At_Save()
    {
        // A BeforeSave rule blocks any row whose Item == "ممنوع". Preview does NOT run rules, so the
        // blocking row passes preview but fails at save → the entire transaction must roll back.
        var blocking = new RuleDef { Name = "المنع", Branches = [new RuleBranch { Condition = ConditionNode.Compare("Item", CompareOp.Equals, "ممنوع"), Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "ممنوع" }] }] };
        var (sys, admin, t) = SetupImport(blocking);
        using (sys)
        {
            var imp = new ImportService(sys);
            var ex = Assert.Throws<ValidationFailedException>(() => imp.Import(admin, t, File(["أ"], ["ممنوع"]), ImportService.AutoMap(t, File(["أ"], ["ممنوع"]))));
            Assert.Contains("ممنوع", ex.Message);
            // atomic: the first (valid) row must NOT remain after the rollback
            Assert.Equal(0, sys.Records.Count(admin, t));
        }
    }

    // ------------------------------------------------------------------ extended rule triggers

    private static RuleDef NotifyRule(string name, RuleTrigger trigger, string tableId, string title) => new()
    {
        Name = name, TableId = tableId, Triggers = [trigger],
        Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.Notify, Message = title, Value = title + " (تنبيه)" }] }]
    };

    [Fact]
    public void BeforeDelete_Rule_Blocks_Deletion()
    {
        var (sys, s, t1, _) = Setup();
        var d = sys.Context.CloneDesign();
        d.Rules.Add(new RuleDef { Name = "منع الحذف", TableId = t1.Id, Triggers = [RuleTrigger.BeforeDelete],
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الحذف ممنوع" }] }] });
        sys.Context.SaveDesign(d, s);
        using (sys)
        {
            var rec = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" });
            var ex = Assert.Throws<HudHudException>(() => sys.Records.Delete(s, t1, rec.Id));
            Assert.Contains("الحذف ممنوع", ex.Message);
            Assert.Equal(1, sys.Records.Count(s, t1)); // still present — delete was refused
        }
    }

    [Fact]
    public void AfterDelete_Rule_Fires_Notification_Post_Commit()
    {
        var (sys, s, t1, _) = Setup();
        var d = sys.Context.CloneDesign();
        d.Rules.Add(NotifyRule("إشعار بعد الحذف", RuleTrigger.AfterDelete, t1.Id, "تم حذف السجل"));
        sys.Context.SaveDesign(d, s);
        using (sys)
        {
            var rec = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" });
            sys.Records.Delete(s, t1, rec.Id);
            var notes = sys.Notifications.List(s);
            Assert.Contains(notes, n => n.Title.Contains("تم حذف السجل"));
        }
    }

    [Fact]
    public void TransactionCompletion_Rule_Fires_After_Commit()
    {
        var (sys, s, t1, _) = Setup();
        var d = sys.Context.CloneDesign();
        d.Rules.Add(NotifyRule("إشعار اكتمال المعاملة", RuleTrigger.TransactionCompletion, t1.Id, "اكتملت المعاملة"));
        sys.Context.SaveDesign(d, s);
        using (sys)
        {
            sys.Transactions.Run(s, "اختبار اكتمال", scope =>
                scope.Save(t1, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" }));
            var notes = sys.Notifications.List(s);
            Assert.Contains(notes, n => n.Title.Contains("اكتملت المعاملة"));
        }
    }

    // ------------------------------------------------------------------ advanced query: CountDistinct / HAVING / DISTINCT

    private QueryDef Q(Action<QueryDef> build)
    {
        var q = new QueryDef { TableId = _qTableId! };
        build(q);
        return q;
    }
    private string? _qTableId;

    [Fact]
    public void Query_CountDistinct_Counts_Unique_Values()
    {
        var (sys, s, t1, _) = Setup();
        _qTableId = t1.Id;
        using (sys)
        {
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" });
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 2, ["Type"] = "وارد" });
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 3, ["Type"] = "صادر" });
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "ج", ["Qty"] = 4, ["Type"] = "وارد" });

            var q = Q(c => c.Columns.Add(new QueryColumn { Alias = "t", Field = "Item", Aggregate = QueryAggregate.CountDistinct }));
            var r = sys.Queries.Run(s, q);
            Assert.Equal(3, Convert.ToInt64(r.Rows[0][0], global::System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void Query_Having_Filters_Aggregated_Groups()
    {
        var (sys, s, t1, _) = Setup();
        _qTableId = t1.Id;
        using (sys)
        {
            // وارد: 10 + 10 = 20 ; صادر: 5 + 5 = 10
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 10, ["Type"] = "وارد" });
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 10, ["Type"] = "وارد" });
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "ج", ["Qty"] = 5, ["Type"] = "صادر" });
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "د", ["Qty"] = 5, ["Type"] = "صادر" });

            var q = Q(c =>
            {
                c.Columns.Add(new QueryColumn { Alias = "t", Field = "Type", GroupBy = true });
                c.Columns.Add(new QueryColumn { Alias = "t", Field = "Qty", Aggregate = QueryAggregate.Sum });
                c.Having = ConditionNode.Compare("Qty", CompareOp.GreaterThan, "12"); // only groups with SUM(Qty) > 12
            });
            var r = sys.Queries.Run(s, q);
            // only وارد (sum 20) qualifies; صادر (sum 10) is filtered out by HAVING
            Assert.Single(r.Rows);
            Assert.Equal("وارد", r.Rows[0][0]);
            Assert.Equal(20.0, r.Rows[0][1]);
        }
    }

    [Fact]
    public void Query_Distinct_Returns_Unique_Rows()
    {
        var (sys, s, t1, _) = Setup();
        _qTableId = t1.Id;
        using (sys)
        {
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" });
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 2, ["Type"] = "وارد" });
            sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 3, ["Type"] = "صادر" });

            var q = Q(c =>
            {
                c.Distinct = true;
                c.Columns.Add(new QueryColumn { Alias = "t", Field = "Item" });
            });
            var r = sys.Queries.Run(s, q);
            Assert.Equal(2, r.Rows.Count);
        }
    }

    // ------------------------------------------------------------------ rule triggers: RelationChange / UserAction / WorkflowEvent

    [Fact]
    public void RelationChange_Rule_Fires_When_Relation_Field_Changes()
    {
        var (info, sys, admin) = _env.NewSystem("تغيير علاقة_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        var d = sys.Context.CloneDesign();
        var customers = DesignOps.AddTable(d, "العملاء", "Customers", withNameField: false);
        DesignOps.AddField(d, customers, "الاسم", FieldType.ShortText, name: "Name");
        var orders = DesignOps.AddTable(d, "الطلبات", "Orders", withNameField: false);
        DesignOps.AddRelation(d, customers, orders, RelationType.OneToMany, ReferentialAction.Cascade);
        d.Rules.Add(NotifyRule("إشعار تغيير العلاقة", RuleTrigger.RelationChange, orders.Id, "تغيرت العلاقة"));
        DesignOps.Scaffold(d, customers);
        DesignOps.Scaffold(d, orders);
        sys.Context.SaveDesign(d, admin);

        using (sys)
        {
            var s = admin;
            var c1 = sys.Records.Save(s, sys.Context.Design.Table("Customers")!, null, new Dictionary<string, object?> { ["Name"] = "أحمد" });
            var c2 = sys.Records.Save(s, sys.Context.Design.Table("Customers")!, null, new Dictionary<string, object?> { ["Name"] = "علي" });
            var order = sys.Records.Save(s, sys.Context.Design.Table("Orders")!, null, new Dictionary<string, object?> { ["CustomersId"] = c1.Id });

            // changing the relation field fires the RelationChange rule
            sys.Records.Save(s, sys.Context.Design.Table("Orders")!, order.Id, new Dictionary<string, object?> { ["CustomersId"] = c2.Id });
            var notes = sys.Notifications.List(s);
            Assert.Contains(notes, n => n.Title.Contains("تغيرت العلاقة"));
        }
    }

    [Fact]
    public void UserAction_Rule_Fires_On_Explicit_Trigger()
    {
        var (sys, s, t1, _) = Setup();
        var d = sys.Context.CloneDesign();
        d.Rules.Add(NotifyRule("إشعار إجراء المستخدم", RuleTrigger.UserAction, t1.Id, "تم تشغيل الإجراء"));
        sys.Context.SaveDesign(d, s);
        using (sys)
        {
            var rec = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" });
            sys.Records.RunUserAction(s, t1, rec.Id, "اعتماد");
            var notes = sys.Notifications.List(s);
            Assert.Contains(notes, n => n.Title.Contains("تم تشغيل الإجراء"));
        }
    }

    [Fact]
    public void WorkflowEvent_Rule_Fires_On_Run_Completion()
    {
        var (sys, s, t1, _) = Setup();
        var d = sys.Context.CloneDesign();
        d.Rules.Add(NotifyRule("إشعار حدث سير العمل", RuleTrigger.WorkflowEvent, t1.Id, "انتهى سير العمل"));
        // a minimal single-step (End) workflow on the table
        var wf = new WorkflowDef { Name = "سير بسيط",
            Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.Manual, TableId = t1.Id },
            Steps = [new WorkflowStep { Name = "ابدأ", Type = WorkflowStepType.End }] };
        d.Workflows.Add(wf);
        sys.Context.SaveDesign(d, s);
        using (sys)
        {
            var rec = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" });
            var runId = sys.Workflows.StartManual(wf, t1, rec.Id, s)!.Value;
            sys.Workflows.Continue(runId);
            var notes = sys.Notifications.List(s);
            Assert.Contains(notes, n => n.Title.Contains("انتهى سير العمل"));
        }
    }

    // ------------------------------------------------------------------ audit integrity (SHA-256 chained, append-only)

    [Fact]
    public void Audit_Chain_Is_Intact_After_Write_Operations()
    {
        var (sys, s, t1, _) = Setup();
        using (sys)
        {
            var rec = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" });
            sys.Records.Save(s, t1, rec.Id, new Dictionary<string, object?> { ["Qty"] = 5 });
            sys.Records.SetArchived(s, t1, rec.Id, true);
            sys.Records.SetArchived(s, t1, rec.Id, false);
            sys.Records.Delete(s, t1, rec.Id);

            var (intact, brokenAt, count) = sys.Audit.VerifyChain();
            Assert.True(intact, $"سلسلة التدقيق مكسورة عند المدخل {brokenAt}");
            Assert.True(count >= 4, $"يجب أن تحتوي السلسلة على عدة مدخلات، لكن العدد {count}");
        }
    }

    // ------------------------------------------------------------------ atomic bulk operations

    [Fact]
    public void BulkUpdate_Commits_All_Records_Atomic()
    {
        var (sys, s, t1, _) = Setup();
        using (sys)
        {
            var a = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" });
            var b = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 2, ["Type"] = "وارد" });
            var n = sys.Records.BulkUpdate(s, t1, [a.Id, b.Id], "Qty", 99);
            Assert.Equal(2, n);
            Assert.Equal(99, Convert.ToDecimal(sys.Records.Get(s, t1, a.Id)!["Qty"]));
            Assert.Equal(99, Convert.ToDecimal(sys.Records.Get(s, t1, b.Id)!["Qty"]));
        }
    }

    [Fact]
    public void BulkUpdate_Rolls_Back_Whole_Batch_On_Failure()
    {
        var (sys, s, t1, _) = Setup();
        var d = sys.Context.CloneDesign();
        d.Rules.Add(new RuleDef { Name = "منع", TableId = t1.Id, Triggers = [RuleTrigger.BeforeSave],
            Branches = [new RuleBranch { Condition = ConditionNode.Compare("Item", CompareOp.Equals, "ممنوع"), Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "ممنوع" }] }] });
        sys.Context.SaveDesign(d, s);
        using (sys)
        {
            var a = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" });
            var b = sys.Records.Save(s, t1, null, new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 2, ["Type"] = "وارد" });
            // bulk-set Item to the blocked value on both → the whole batch must roll back
            Assert.Throws<ValidationFailedException>(() => sys.Records.BulkUpdate(s, t1, [a.Id, b.Id], "Item", "ممنوع"));
            Assert.Equal("أ", sys.Records.Get(s, t1, a.Id)!["Item"]);
            Assert.Equal("ب", sys.Records.Get(s, t1, b.Id)!["Item"]);
        }
    }

    [Fact]
    public void BulkSave_Commits_All_Records_Atomic()
    {
        var (sys, s, t1, _) = Setup();
        using (sys)
        {
            var ids = sys.Records.BulkSave(s, t1, [
                new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" },
                new Dictionary<string, object?> { ["Item"] = "ب", ["Qty"] = 2, ["Type"] = "صادر" },
            ]);
            Assert.Equal(2, ids.Count);
            Assert.Equal(2, sys.Records.Count(s, t1));
        }
    }

    [Fact]
    public void BulkSave_Rolls_Back_Whole_Batch_On_Failure()
    {
        var (sys, s, t1, _) = Setup();
        var d = sys.Context.CloneDesign();
        d.Rules.Add(new RuleDef { Name = "منع", TableId = t1.Id, Triggers = [RuleTrigger.BeforeSave],
            Branches = [new RuleBranch { Condition = ConditionNode.Compare("Item", CompareOp.Equals, "ممنوع"), Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "ممنوع" }] }] });
        sys.Context.SaveDesign(d, s);
        using (sys)
        {
            Assert.Throws<ValidationFailedException>(() => sys.Records.BulkSave(s, t1, [
                new Dictionary<string, object?> { ["Item"] = "أ", ["Qty"] = 1, ["Type"] = "وارد" },
                new Dictionary<string, object?> { ["Item"] = "ممنوع", ["Qty"] = 2, ["Type"] = "وارد" },
            ]));
            Assert.Equal(0, sys.Records.Count(s, t1));
        }
    }
}
