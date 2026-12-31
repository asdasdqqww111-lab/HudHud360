using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;
using HudHud360.Engines;
using HudHud360.Engines.Design;
using HudHud360.Engines.Operations;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.Tests;

/// <summary>
/// Complex operations studio rework acceptance tests (real SQLite temp systems):
/// non-throwing analyzer diagnostics, faithful explainer, 7-stage wizard builder producing
/// engine-valid operations (compute/condition/save/office), visual condition expressions,
/// help topics + isolated lessons, persisted studio preferences, button-builder mapping to
/// real action steps, and backward compatibility with minimal stored definitions.
/// </summary>
[Trait("Category", "EngineTests")]
public sealed class OperationStudioReworkTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private static OperationVariable Var(string name, T type = T.Decimal, S scope = S.Input, string def = "", bool nullable = false) =>
        new() { Name = name, Type = type, Scope = scope, Default = def, Nullable = nullable };

    private static ComplexOperation Flow(params OperationNode[] nodes)
    {
        var op = new ComplexOperation { Name = "عملية اختبار", Status = OperationStatus.Draft, Nodes = [new() { Kind = K.Start, Name = "البداية" }, .. nodes] };
        for (int i = 0; i < op.Nodes.Count - 1; i++)
            if (op.Nodes[i].Next == "" && op.Nodes[i].Kind is not (K.End or K.Return or K.Break or K.Continue or K.Stop or K.Switch or K.If))
                op.Nodes[i].Next = op.Nodes[i + 1].Id;
        return op;
    }

    private static TableDef AddTable(SystemServices sys, UserSession admin, string display, string name)
    {
        var d = sys.Context.CloneDesign();
        var t = DesignOps.AddTable(d, display, name);
        DesignOps.Scaffold(d, t);
        sys.Context.SaveDesign(d, admin);
        return sys.Context.Design.Table(name)!;
    }

    private void SaveOps(SystemServices sys, UserSession admin, params ComplexOperation[] ops)
    {
        var d = sys.Context.CloneDesign();
        d.ComplexOperations.AddRange(ops);
        sys.Context.SaveDesign(d, admin);
    }

    // ---------- Analyzer ----------

    [Fact]
    public void Analyzer_flags_unlinked_broken_and_incomplete_steps()
    {
        var (_, sys, _) = _env.NewSystem();
        var orphan = new OperationNode { Kind = K.Set, Name = "خطوة يتيمة", Expression = "1", Target = "X" };
        var broken = new OperationNode { Kind = K.Set, Name = "وصلة مكسورة", Expression = "1", Target = "Y", Next = "no-such-id" };
        var ret = new OperationNode { Kind = K.Return, Name = "إرجاع", Expression = "true" };
        var op = Flow(broken, ret);
        op.Nodes.Add(orphan);
        op.Variables = [Var("Amount")];

        var issues = OperationAnalyzer.Analyze(op, sys.Context.Design);
        Assert.Contains(issues, i => i.Code == "broken-link" && i.NodeId == broken.Id);
        Assert.Contains(issues, i => i.Code == "unlinked-step" && i.NodeId == orphan.Id);
        Assert.Equal(OperationHealth.NeedsFix, OperationAnalyzer.HealthOf(op, sys.Context.Design));
        var brokenIssue = issues.First(i => i.Code == "broken-link");
        Assert.False(string.IsNullOrWhiteSpace(brokenIssue.FixHint));
    }

    [Fact]
    public void Analyzer_flags_missing_start_bad_expression_and_missing_table()
    {
        var (_, sys, _) = _env.NewSystem();
        var op = new ComplexOperation
        {
            Name = "مكسورة",
            Nodes =
            [
                new() { Kind = K.Set, Name = "معادلة خاطئة", Expression = "[غير_موجود] +", Target = "Z" },
                new() { Kind = K.Read, Name = "قراءة وهمية", Reference = "لا يوجد هكذا جدول", Target = "Rows" }
            ]
        };
        var issues = OperationAnalyzer.Analyze(op, sys.Context.Design);
        Assert.Contains(issues, i => i.Code == "no-start");
        Assert.Contains(issues, i => i.Code == "no-exit" && i.Severity == OperationDiagnosticSeverity.Warning);
        Assert.Contains(issues, i => i.Code == "bad-expression");
        Assert.Contains(issues, i => i.Code == "table-missing");
    }

    [Fact]
    public void Analyzer_flags_write_without_idempotency_and_bad_field()
    {
        var (_, sys, admin) = _env.NewSystem();
        var table = AddTable(sys, admin, "الطلبات", "OrdersX");
        var create = new OperationNode { Kind = K.Create, Name = "حفظ", Reference = table.Id };
        create.Bindings["حقل_غير_موجود"] = "\"x\"";
        var op = Flow(create, new() { Kind = K.Return, Name = "تم", Expression = "true" });
        var issues = OperationAnalyzer.Analyze(op, sys.Context.Design);
        Assert.Contains(issues, i => i.Code == "idempotency-required");
        Assert.Contains(issues, i => i.Code == "field-missing");
        op.IdempotencyKey = "\"k\"";
        create.Bindings.Clear(); create.Bindings["Name"] = "\"x\"";
        var clean = OperationAnalyzer.Analyze(op, sys.Context.Design);
        Assert.DoesNotContain(clean, i => i.Severity == OperationDiagnosticSeverity.Error);
    }

    [Fact]
    public void Analyzer_clean_operation_is_healthy()
    {
        var (_, sys, _) = _env.NewSystem();
        var set = new OperationNode { Kind = K.Set, Name = "حساب", Expression = "[Amount] * 2", Target = "Double" };
        var op = Flow(set, new() { Kind = K.Return, Name = "إرجاع", Expression = "[Double]" });
        op.Variables = [Var("Amount")];
        Assert.DoesNotContain(OperationAnalyzer.Analyze(op, sys.Context.Design), i => i.Severity == OperationDiagnosticSeverity.Error);
        Assert.Equal(OperationHealth.Healthy, OperationAnalyzer.HealthOf(op, sys.Context.Design));
    }

    // ---------- Explainer ----------

    [Fact]
    public void Explainer_describes_only_what_exists()
    {
        var (_, sys, admin) = _env.NewSystem();
        var table = AddTable(sys, admin, "المنتجات", "ProductsX");
        var read = new OperationNode { Kind = K.Read, Name = "جلب المنتجات", Reference = table.Id, Target = "Rows" };
        var cond = new OperationNode { Kind = K.If, Name = "هل المبلغ كبير؟", Expression = "[Amount] > 1000" };
        var set = new OperationNode { Kind = K.Set, Name = "مضاعفة", Expression = "[Amount] * 2", Target = "Double" };
        var ret = new OperationNode { Kind = K.Return, Name = "النتيجة", Expression = "[Double]" };
        var end = new OperationNode { Kind = K.End, Name = "نهاية" };
        var op = Flow(read, cond, set, ret);
        op.Nodes.Add(end);
        cond.Next = set.Id; cond.Alternate = end.Id;
        op.Description = "هدف الاختبار: مضاعفة المبلغ للكميات الكبيرة";
        op.Variables = [Var("Amount")];

        var ex = OperationExplainer.Explain(op, sys.Context.Design);
        Assert.Contains("هدف الاختبار", ex.Goal);
        Assert.Contains(ex.Inputs, s => s.Contains("Amount"));
        Assert.Contains(ex.Tables, s => s.Contains("المنتجات"));
        Assert.Contains(ex.Conditions, s => s.Contains("1000"));
        Assert.Contains(ex.Formulas, s => s.Contains("[Double]"));
        Assert.Contains(ex.Steps, s => s.Contains("جلب المنتجات"));
        Assert.Contains("مضاعفة", ex.Narrative);
        Assert.DoesNotContain("اختراع", ex.Narrative);
    }

    [Fact]
    public void Explainer_and_analyzer_survive_empty_and_nullish_definitions()
    {
        var (_, sys, _) = _env.NewSystem();
        var empty = new ComplexOperation { Name = "فارغة" };
        var ex = OperationExplainer.Explain(empty, sys.Context.Design);
        Assert.Empty(ex.Steps);
        Assert.Equal(OperationHealth.NeedsFix, OperationAnalyzer.HealthOf(empty, sys.Context.Design));

        var nullish = new ComplexOperation
        {
            Name = "مشوهة",
            Nodes =
            [
                new() { Kind = K.Start, Name = "ب" },
                new() { Kind = K.Return, Name = "ر", Expression = "true", Bindings = null!, Cases = null!, ParallelOperations = null!, AwaitBranch = null! }
            ]
        };
        var issues = OperationAnalyzer.Analyze(nullish, sys.Context.Design); // must not throw
        Assert.NotEmpty(issues);
        var ex2 = OperationExplainer.Explain(nullish, sys.Context.Design); // must not throw
        Assert.NotEmpty(ex2.Narrative);
    }

    // ---------- Wizard ----------

    [Fact]
    public async Task Wizard_compute_builds_valid_operation_and_previews()
    {
        var (_, sys, admin) = _env.NewSystem();
        var spec = new OperationWizardSpec
        {
            Name = "إجمالي بسيط", Description = "كمية في سعر", Category = "مالي",
            Inputs = [new() { Name = "Quantity", Type = T.Decimal }, new() { Name = "UnitPrice", Type = T.Decimal }],
            Logic = [new() { Kind = WizardStepKind.Compute, Name = "حساب الإجمالي", Expression = "[Quantity] * [UnitPrice]", TargetVariable = "Total" }],
            Output = WizardOutputKind.ReturnValue, OutputExpression = "[Total]"
        };
        Assert.Empty(OperationWizard.ValidateSpec(spec));
        var op = OperationWizard.Build(spec, sys.Context.Design);
        sys.Operations.Validate(op);
        var result = await sys.Operations.PreviewAsync(admin, op, ComplexOperationsEngine.ParseInputs("""{"Quantity":5,"UnitPrice":12}"""));
        Assert.Equal(60m, result.Outputs["Result"]);
    }

    [Fact]
    public async Task Wizard_condition_and_save_record_end_to_end()
    {
        var (_, sys, admin) = _env.NewSystem();
        var table = AddTable(sys, admin, "طلبات المعالج", "WizardOrders");
        var spec = new OperationWizardSpec
        {
            Name = "حفظ طلب كبير", Description = "يحفظ الطلبات فوق 1000 فقط",
            Inputs = [new() { Name = "Title", Type = T.String }, new() { Name = "Amount", Type = T.Decimal }],
            Logic =
            [
                new() { Kind = WizardStepKind.Condition, Name = "مبلغ كبير؟", Field = "Amount", Operator = CompareOp.GreaterThan, Value = "1000", Value2 = "" },
                new() { Kind = WizardStepKind.SaveRecord, Name = "حفظ الطلب", TableId = table.Id, Field = "Name", Value = "[Title]" }
            ],
            Output = WizardOutputKind.ReturnValue, OutputExpression = "true"
        };
        var op = OperationWizard.Build(spec, sys.Context.Design);
        op.Status = OperationStatus.Published;
        sys.Operations.Validate(op);
        Assert.False(string.IsNullOrWhiteSpace(op.IdempotencyKey));
        SaveOps(sys, admin, op);

        var small = await sys.Operations.RunAsync(admin, op.OperationId, ComplexOperationsEngine.ParseInputs("""{"Title":"صغير","Amount":10}"""));
        Assert.Equal(false, small.Outputs["Result"]);

        var big = await sys.Operations.RunAsync(admin, op.OperationId, ComplexOperationsEngine.ParseInputs("""{"Title":"كبير","Amount":1500}"""));
        Assert.Equal(true, big.Outputs["Result"]);
        var saved = sys.Queries.Run(admin, new QueryDef { Name = "q", TableId = table.Id, Limit = 100, Columns = [new() { Alias = "t", Field = SystemColumns.Id }, new() { Alias = "t", Field = "Name" }] });
        Assert.Single(saved.Rows);
        Assert.Equal("كبير", Convert.ToString(saved.Rows[0][1]));
    }

    [Fact]
    public async Task Wizard_word_output_validates_and_previews_without_writing()
    {
        var (_, sys, admin) = _env.NewSystem();
        var spec = new OperationWizardSpec
        {
            Name = "خطاب عميل", Description = "مستند Word من قالب",
            Inputs = [new() { Name = "CustomerName", Type = T.String }],
            Output = WizardOutputKind.WordDocument,
            WordTitle = "خطاب", WordTemplate = "أهلًا {CustomerName}"
        };
        var op = OperationWizard.Build(spec, sys.Context.Design);
        sys.Operations.Validate(op);
        var result = await sys.Operations.PreviewAsync(admin, op, ComplexOperationsEngine.ParseInputs("""{"CustomerName":"سارة"}"""));
        Assert.True(result.Outputs.TryGetValue("Result", out var path) && Convert.ToString(path)!.EndsWith(".docx"));
    }

    [Fact]
    public void Wizard_stage_validation_blocks_incomplete_answers()
    {
        var spec = new OperationWizardSpec();
        Assert.Contains(OperationWizard.ValidateStage(spec, 1), e => e.Contains("اسم"));
        spec.Name = "x";
        spec.Logic.Add(new() { Kind = WizardStepKind.SaveRecord, Name = "حفظ ناقص" });
        Assert.NotEmpty(OperationWizard.ValidateStage(spec, 4));
        Assert.Throws<HudHudException>(() => OperationWizard.Build(spec));
        Assert.Equal(7, OperationWizard.StageCount);
        Assert.Equal("تعريف العملية", OperationWizard.StageTitle(1));
    }

    // ---------- Condition expressions ----------

    [Fact]
    public void Condition_builder_produces_evaluable_safe_expressions()
    {
        var gt = ConditionNode.Compare("Amount", CompareOp.GreaterThan, "1000");
        var nameNotEmpty = ConditionNode.Compare("Name", CompareOp.IsNotEmpty, null);
        var group = ConditionNode.All(gt, nameNotEmpty);
        var expr = ConditionExpression.ToExpression(group);
        Assert.False(string.IsNullOrWhiteSpace(expr));
        Assert.True(Convert.ToBoolean(HudHudExpressionLanguage.Evaluate(expr!, new Dictionary<string, object?> { ["Amount"] = 1500m, ["Name"] = "x" })));
        Assert.False(Convert.ToBoolean(HudHudExpressionLanguage.Evaluate(expr!, new Dictionary<string, object?> { ["Amount"] = 5m, ["Name"] = "x" })));

        var between = ConditionExpression.ToExpression(ConditionNode.Compare("Age", CompareOp.Between, "18", "30"));
        Assert.True(Convert.ToBoolean(HudHudExpressionLanguage.Evaluate(between!, new Dictionary<string, object?> { ["Age"] = 25m })));

        var inList = ConditionExpression.ToExpression(ConditionNode.Compare("Status", CompareOp.In, "نشط, موقوف"));
        Assert.True(Convert.ToBoolean(HudHudExpressionLanguage.Evaluate(inList!, new Dictionary<string, object?> { ["Status"] = "نشط" })));

        var evil = ConditionNode.Compare("Name", CompareOp.Equals, "x\" OR \"1\"=\"1");
        var evilExpr = ConditionExpression.ToExpression(evil);
        HudHudExpressionLanguage.Check(evilExpr!); // quoted literal, must parse as one string
        Assert.False(Convert.ToBoolean(HudHudExpressionLanguage.Evaluate(evilExpr!, new Dictionary<string, object?> { ["Name"] = "x" })));
    }

    // ---------- Help & lessons ----------

    [Fact]
    public void Help_topics_cover_required_questions_and_contexts()
    {
        foreach (var id in new[] { "welcome", "start", "create-op", "add-screen", "add-card", "add-button", "link-button", "formula", "condition", "link-table", "export-doc", "test-op", "fix-errors", "develop-existing", "modes", "publish" })
        {
            var topic = OperationHelp.Get(id);
            Assert.True(topic is not null, $"missing help topic {id}");
            Assert.False(string.IsNullOrWhiteSpace(topic!.Body));
            Assert.False(string.IsNullOrWhiteSpace(topic.ToolHint));
        }
        Assert.Contains(OperationHelp.ForNode(K.Set), t => t.Id == "formula");
        Assert.Contains(OperationHelp.ForNode(K.CreateWord), t => t.Id == "export-doc");
        Assert.Contains(OperationHelp.ForAction(ActionType.RunComplexOperation), t => t.Id == "link-button");
        Assert.NotEmpty(OperationHelp.Search("معادلة"));
    }

    [Fact]
    public void Lessons_run_on_isolated_draft_and_can_be_skipped_and_restarted()
    {
        var (_, sys, _) = _env.NewSystem();
        var design = sys.Context.Design;
        var lesson = OperationLessons.Get("first-operation");
        Assert.NotNull(lesson);
        var runner = new LessonRunner(lesson!);
        Assert.DoesNotContain(design.ComplexOperations, o => o.OperationId == runner.Draft.OperationId); // isolated: not saved anywhere

        var guard = 0;
        while (!runner.Finished && guard++ < 20)
        {
            if (runner.CurrentStep is { ApplyKind: not "" } && !runner.IsCurrentSatisfied(design))
                Assert.True(runner.ApplyCurrent());
            if (!runner.Advance(design)) runner.Skip();
        }
        Assert.True(runner.Finished);
        Assert.DoesNotContain(OperationAnalyzer.Analyze(runner.Draft, design), i => i.Severity == OperationDiagnosticSeverity.Error);

        runner.Restart();
        Assert.Equal(0, runner.StepIndex);
        Assert.False(runner.Tested);
        Assert.True(runner.Skip());
        Assert.Equal(1, runner.StepIndex);
    }

    [Fact]
    public void Condition_lesson_wires_both_branches()
    {
        var (_, sys, _) = _env.NewSystem();
        var runner = new LessonRunner(OperationLessons.Get("condition-branch")!);
        var guard = 0;
        while (!runner.Finished && guard++ < 20)
        {
            if (runner.CurrentStep is { ApplyKind: not "" } && !runner.IsCurrentSatisfied(sys.Context.Design))
                Assert.True(runner.ApplyCurrent());
            if (!runner.Advance(sys.Context.Design)) runner.Skip();
        }
        Assert.Contains(runner.Draft.Nodes, n => n.Kind == K.If && !string.IsNullOrWhiteSpace(n.Next) && !string.IsNullOrWhiteSpace(n.Alternate));
        Assert.DoesNotContain(OperationAnalyzer.Analyze(runner.Draft, sys.Context.Design), i => i.Code == "unlinked-step");
    }

    // ---------- Preferences ----------

    [Fact]
    public void Preferences_round_trip_and_clamp()
    {
        var root = Directory.CreateTempSubdirectory("hh-op-prefs-").FullName;
        try
        {
            var prefs = new OperationStudioPreferences { AdvancedMode = true, AutoSave = false, FontScale = 5, LastOperationId = "op1" };
            prefs.CompletedLessons.Add("first-operation");
            prefs.Save(root);
            var loaded = OperationStudioPreferences.Load(root);
            Assert.True(loaded.AdvancedMode);
            Assert.False(loaded.AutoSave);
            Assert.Equal(1.4, loaded.FontScale); // clamped
            Assert.Equal("op1", loaded.LastOperationId);
            Assert.Contains("first-operation", loaded.CompletedLessons);

            File.WriteAllText(OperationStudioPreferences.FilePath(root), "{broken json");
            var fallback = OperationStudioPreferences.Load(root); // never throws
            Assert.False(fallback.AdvancedMode);
        }
        finally { Directory.Delete(root, true); }
    }

    // ---------- Button builder ----------

    [Fact]
    public void Button_builder_maps_choices_to_real_action_steps()
    {
        var spec = new OperationButtonSpec
        {
            ButtonName = "RunOp", ButtonText = "احسب", ActionChoiceId = "run-operation",
            OperationId = "op-123", OperationArgs = "Amount = [Total]", Message = "تم الحساب", ShowResult = true
        };
        Assert.Empty(OperationButtonBuilder.Validate(spec));
        var button = OperationButtonBuilder.BuildButton(spec);
        Assert.Equal(ComponentType.Button, button.Type);
        Assert.Equal("احسب", button.Text);
        var clicks = button.Events["Click"];
        Assert.Equal(ActionType.RunComplexOperation, clicks[0].Type);
        Assert.Equal("op-123", clicks[0].Params["OperationId"]);
        Assert.Equal(ActionType.ShowMessage, clicks[1].Type);

        var del = OperationButtonBuilder.BuildActions(new OperationButtonSpec { ActionChoiceId = "delete-record", TableId = "t1" });
        Assert.Equal(ActionType.Delete, del[0].Type);
        Assert.Equal("true", del[0].Params["Confirm"]);

        Assert.NotEmpty(OperationButtonBuilder.Validate(new OperationButtonSpec { ActionChoiceId = "run-operation", ButtonText = "x" }));
        Assert.Contains(OperationButtonBuilder.ActionChoices, c => c.Id == "run-operation");
    }

    // ---------- Backward compatibility ----------

    [Fact]
    public void Minimal_stored_operation_still_validates_and_explains()
    {
        var (_, sys, admin) = _env.NewSystem();
        // Minimal legacy shape: only the fields an old stored definition would carry.
        const string legacyJson = """
            {"operationId":"legacy-op-1","name":"عملية قديمة","status":"Published","version":1,"maxSteps":5000,"timeoutMs":30000,"maxRows":1000,
             "variables":[{"name":"N","type":"Decimal","scope":"Input"}],
             "nodes":[
               {"id":"s1","kind":"Start","name":"البداية","next":"r1"},
               {"id":"r1","kind":"Return","name":"إرجاع","expression":"[N] * 2","target":"Result"}]}
            """;
        var op = Json.Deserialize<ComplexOperation>(legacyJson);
        Assert.Equal(OperationStatus.Published, op.Status);
        sys.Operations.Validate(op); // old definitions still compile
        SaveOps(sys, admin, op);
        var ex = OperationExplainer.Explain(op, sys.Context.Design);
        Assert.Equal("عملية قديمة", op.Name);
        Assert.Contains(ex.Steps, s => s.Contains("إرجاع"));
    }
}
