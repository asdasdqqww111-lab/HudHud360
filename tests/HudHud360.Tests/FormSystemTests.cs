using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using HudHud360.Data.Records;

namespace HudHud360.Tests;

/// <summary>Form-system engine tests: focus order (§7), live conditions, design analysis, publish/restore/diff, persistence.</summary>
public sealed class FormSystemTests
{
    private static (SystemDesign D, TableDef T) NewTable(params (string Name, FieldType Type)[] fields)
    {
        var d = new SystemDesign();
        var t = DesignOps.AddTable(d, "T", "T");
        foreach (var (n, ty) in fields) DesignOps.AddField(d, t, n, ty, name: n);
        return (d, t);
    }

    private static FormDef NewForm(TableDef t, params string[] fieldNames)
    {
        var f = new FormDef { TableId = t.Id };
        var s = new FormSection { Title = "S", Columns = 2 };
        foreach (var n in fieldNames) s.Fields.Add(new FormFieldDef { FieldId = t.Field(n)!.Id });
        f.Sections.Add(s);
        return f;
    }

    private static FormFieldDef FF(FormDef f, TableDef t, string name) =>
        f.AllFields.First(x => x.FieldId == t.Field(name)!.Id);

    // ---------------------------------------------------------------- focus order
    [Fact]
    public void FocusOrder_explicit_tabindex_first_then_automatic()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText), ("B", FieldType.ShortText), ("C", FieldType.ShortText), ("D", FieldType.ShortText));
        var f = NewForm(t, "Name", "A", "B", "C", "D");
        FF(f, t, "B").TabIndex = 2;
        FF(f, t, "C").TabIndex = 1;
        Assert.Equal(["C", "B", "Name", "A", "D"], FormFocusOrder.Compute(f, t));
    }

    [Fact]
    public void FocusOrder_excludes_hidden_readonly_and_hideinforms()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText), ("B", FieldType.ShortText), ("C", FieldType.ShortText));
        t.Field("C")!.Settings.HideInForms = true;
        var f = NewForm(t, "Name", "A", "B", "C");
        FF(f, t, "A").Hidden = true;
        FF(f, t, "B").ReadOnly = true;
        Assert.Equal(["Name"], FormFocusOrder.Compute(f, t));
    }

    [Fact]
    public void FocusOrder_steps_come_first_in_step_order()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText), ("B", FieldType.ShortText));
        var f = new FormDef { TableId = t.Id, Steps = ["الأولى", "الثانية"] };
        var second = new FormSection { Title = "2", Step = 1 };
        second.Fields.Add(new FormFieldDef { FieldId = t.Field("B")!.Id });
        var first = new FormSection { Title = "1", Step = 0 };
        first.Fields.Add(new FormFieldDef { FieldId = t.Field("A")!.Id });
        f.Sections.Add(second); f.Sections.Add(first); // layout order is reversed on purpose
        Assert.Equal(["A", "B"], FormFocusOrder.Compute(f, t));
    }

    [Fact]
    public void FocusOrder_duplicate_field_appears_once()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText));
        var f = NewForm(t, "Name", "A", "A");
        Assert.Equal(["Name", "A"], FormFocusOrder.Compute(f, t));
    }

    // ---------------------------------------------------------------- Enter behavior
    [Fact]
    public void Enter_multiline_field_inserts_newline()
    {
        var (_, t) = NewTable(("Notes", FieldType.LongText), ("A", FieldType.ShortText));
        var f = NewForm(t, "Name", "Notes", "A");
        var order = FormFocusOrder.Compute(f, t);
        Assert.Equal(FormEnterAction.InsertNewline,
            FormFocusOrder.Enter(f, FF(f, t, "Notes"), t.Field("Notes"), "Notes", order));
    }

    [Fact]
    public void Enter_nextfield_at_last_stays_and_wrap_cycles()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText), ("B", FieldType.ShortText));
        var f = NewForm(t, "Name", "A", "B");
        var order = FormFocusOrder.Compute(f, t);
        Assert.Equal(FormEnterAction.MoveNext, FormFocusOrder.Enter(f, FF(f, t, "A"), t.Field("A"), "A", order));
        Assert.Equal(FormEnterAction.Stay, FormFocusOrder.Enter(f, FF(f, t, "B"), t.Field("B"), "B", order));
        f.EnterBehavior = FormEnterBehavior.Wrap;
        Assert.Equal(FormEnterAction.WrapToFirst, FormFocusOrder.Enter(f, FF(f, t, "B"), t.Field("B"), "B", order));
    }

    [Fact]
    public void Enter_per_field_override_beats_form_behavior()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText), ("B", FieldType.ShortText));
        var f = NewForm(t, "Name", "A", "B");
        f.EnterBehavior = FormEnterBehavior.Stay;
        FF(f, t, "A").EnterBehavior = FormFieldEnterBehavior.NextField;
        var order = FormFocusOrder.Compute(f, t);
        Assert.Equal(FormEnterAction.MoveNext, FormFocusOrder.Enter(f, FF(f, t, "A"), t.Field("A"), "A", order));
        Assert.Equal(FormEnterAction.Stay, FormFocusOrder.Enter(f, FF(f, t, "B"), t.Field("B"), "B", order));
    }

    [Fact]
    public void Enter_never_saves_by_itself()
    {
        // The engine has no Save action at all: every outcome is navigation or newline.
        foreach (FormEnterAction a in Enum.GetValues<FormEnterAction>())
            Assert.NotEqual("Save", a.ToString());
    }

    // ---------------------------------------------------------------- live conditions
    [Fact]
    public void Conditions_visible_enabled_required_follow_values()
    {
        var (_, t) = NewTable(("Kind", FieldType.SingleChoice), ("Company", FieldType.ShortText), ("Amount", FieldType.Decimal));
        var f = NewForm(t, "Name", "Kind", "Company", "Amount");
        FF(f, t, "Company").VisibleWhen = "[Kind] = \"شركة\"";
        FF(f, t, "Amount").EnabledWhen = "[Kind] = \"شركة\"";
        FF(f, t, "Company").RequiredWhen = "[Kind] = \"شركة\"";

        var individual = FormConditions.Evaluate(f, t, new Dictionary<string, object?> { ["Kind"] = "فرد" });
        Assert.Contains("Company", individual.HiddenFields);
        Assert.Contains("Amount", individual.DisabledFields);
        Assert.DoesNotContain("Company", individual.RequiredFields);

        var company = FormConditions.Evaluate(f, t, new Dictionary<string, object?> { ["Kind"] = "شركة" });
        Assert.DoesNotContain("Company", company.HiddenFields);
        Assert.DoesNotContain("Amount", company.DisabledFields);
        Assert.Contains("Company", company.RequiredFields);
    }

    [Fact]
    public void Conditions_broken_expression_fails_open()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText));
        var f = NewForm(t, "Name", "A");
        FF(f, t, "A").VisibleWhen = "[A} ==";
        FF(f, t, "A").EnabledWhen = "(((";
        var state = FormConditions.Evaluate(f, t, new Dictionary<string, object?> { ["A"] = "x" });
        Assert.DoesNotContain("A", state.HiddenFields);
        Assert.DoesNotContain("A", state.DisabledFields);
    }

    // ---------------------------------------------------------------- analyzer
    [Fact]
    public void Analyzer_required_hidden_field_is_error()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText));
        t.Field("A")!.Required = true;
        var f = NewForm(t, "Name", "A");
        FF(f, t, "A").Hidden = true;
        var r = FormAnalyzer.Analyze(f, t);
        Assert.Contains(r.Errors, e => e.Code == "RequiredHidden");
    }

    [Fact]
    public void Analyzer_required_readonly_is_error_but_computed_is_fine()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText), ("Total", FieldType.Calculated));
        t.Field("A")!.Required = true;
        var f = NewForm(t, "Name", "A", "Total");
        FF(f, t, "A").ReadOnly = true;
        FF(f, t, "Total").ReadOnly = true;
        FF(f, t, "Total").Required = true;
        var r = FormAnalyzer.Analyze(f, t);
        Assert.Contains(r.Errors, e => e.Code == "RequiredReadOnly" && e.FieldId == t.Field("A")!.Id);
        Assert.DoesNotContain(r.Errors, e => e.FieldId == t.Field("Total")!.Id);
    }

    [Fact]
    public void Analyzer_flags_deleted_duplicate_invalid_and_unknown()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText));
        var f = NewForm(t, "Name", "A", "A");
        f.Sections[0].Fields.Add(new FormFieldDef { FieldId = "ghost-field" });
        FF(f, t, "A").VisibleWhen = "[Nope] = 1";
        var r = FormAnalyzer.Analyze(f, t);
        Assert.Contains(r.Issues, i => i.Code == "DuplicateField");
        Assert.Contains(r.Issues, i => i.Code == "DeletedField");
        Assert.Contains(r.Issues, i => i.Code == "FieldVisibleWhenUnknownVar");
        FF(f, t, "A").VisibleWhen = "[A} == 1";
        Assert.Contains(FormAnalyzer.Analyze(f, t).Issues, i => i.Code == "FieldVisibleWhen" && i.Severity == FormIssueSeverity.Error);
    }

    [Fact]
    public void Analyzer_missing_table_is_single_error_and_clean_form_has_no_errors()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText));
        var f = NewForm(t, "Name", "A");
        Assert.False(FormAnalyzer.Analyze(f, t).HasErrors);
        var orphan = FormAnalyzer.Analyze(f, null);
        Assert.True(orphan.HasErrors);
        Assert.Single(orphan.Issues);
    }

    [Fact]
    public void Analyzer_step_out_of_range_warns()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText));
        var f = NewForm(t, "Name", "A");
        f.Steps = ["واحدة"];
        f.Sections[0].Step = 5;
        Assert.Contains(FormAnalyzer.Analyze(f, t).Issues, i => i.Code == "StepOutOfRange");
    }

    // ---------------------------------------------------------------- publisher
    [Fact]
    public void Publisher_versions_increment_and_snapshots_stay_frozen()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText));
        var f = NewForm(t, "Name", "A");
        f.Title = "الأول";
        var versions = new List<FormVersionSnapshot>();
        var v1 = FormPublisher.Publish(versions, f, "tester", "أول نشر");
        Assert.Equal(1, v1.Version);
        FF(f, t, "A").Label = "تسمية معدّلة";
        f.Title = "الثاني";
        var v2 = FormPublisher.Publish(versions, f, "tester");
        Assert.Equal(2, v2.Version);
        Assert.Equal("الأول", v1.Snapshot.Title);
        Assert.Null(v1.Snapshot.AllFields.First(x => x.FieldId == t.Field("A")!.Id).Label);
        var restored = FormPublisher.Restore(v1);
        restored.Title = "معدّل بعد الاستعادة";
        Assert.Equal("الأول", v1.Snapshot.Title); // restore returns a deep clone
    }

    [Fact]
    public void Publisher_diff_reports_changes_and_empty_when_same()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText), ("B", FieldType.ShortText), ("C", FieldType.ShortText));
        var a = NewForm(t, "Name", "A", "B");
        var b = NewForm(t, "Name", "A", "B", "C");
        FF(b, t, "B").Label = "بي";
        FF(b, t, "B").Hidden = true;
        FF(b, t, "C").Label = "سي";
        var lines = FormPublisher.Diff(a, b);
        Assert.Contains(lines, l => l.Contains("مضاف") && l.Contains("سي"));
        Assert.Contains(lines, l => l.Contains("بي") && l.Contains("مخفي"));
        var shrunk = NewForm(t, "Name", "A");
        Assert.Contains(FormPublisher.Diff(b, shrunk), l => l.Contains("محذوف"));
        Assert.Empty(FormPublisher.Diff(a, Json.DeepClone(a)));
    }

    // ---------------------------------------------------------------- preview + persistence
    [Fact]
    public void Preview_simulated_values_apply_fixed_and_expression_defaults()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText), ("B", FieldType.ShortText));
        var f = NewForm(t, "Name", "A", "B");
        FF(f, t, "A").DefaultValue = "ثابت";
        FF(f, t, "B").DefaultValue = "=[A]";
        var values = FormPreview.SimulatedValues(f, t);
        Assert.Equal("ثابت", values["A"]);
        Assert.Equal("ثابت", values["B"]);
    }

    [Fact]
    public void Persistence_roundtrip_new_properties_and_legacy_json()
    {
        var (_, t) = NewTable(("A", FieldType.ShortText));
        var f = NewForm(t, "Name", "A");
        f.Enabled = false;
        f.EnterBehavior = FormEnterBehavior.Wrap;
        f.Density = FormDensity.Compact;
        f.Background = "#112233";
        FF(f, t, "A").TabIndex = 7;
        FF(f, t, "A").EnabledWhen = "[Name] <> \"\"";
        FF(f, t, "A").RequiredWhen = "[A] = \"x\"";
        FF(f, t, "A").HelpText = "مساعدة";
        FF(f, t, "A").EnterBehavior = FormFieldEnterBehavior.Stay;

        var back = Json.Deserialize<FormDef>(Json.Serialize(f))!;
        Assert.False(back.Enabled);
        Assert.Equal(FormEnterBehavior.Wrap, back.EnterBehavior);
        Assert.Equal(FormDensity.Compact, back.Density);
        Assert.Equal("#112233", back.Background);
        var bf = back.AllFields.First(x => x.FieldId == t.Field("A")!.Id);
        Assert.Equal(7, bf.TabIndex);
        Assert.Equal("[Name] <> \"\"", bf.EnabledWhen);
        Assert.Equal("[A] = \"x\"", bf.RequiredWhen);
        Assert.Equal("مساعدة", bf.HelpText);
        Assert.Equal(FormFieldEnterBehavior.Stay, bf.EnterBehavior);

        // legacy shape (written before these properties existed) must still load with safe defaults
        const string legacy = """{"id":"f1","name":"F","title":"قديم","tableId":"t1","presentation":"Dialog","rightToLeft":true,"allowDrafts":true,"width":640,"steps":[],"sections":[{"id":"s1","title":"ق","columns":2,"step":0,"collapsed":false,"fields":[{"fieldId":"a1","columnSpan":1,"autoComplete":true}]}],"childRelationIds":[],"afterSave":[],"showAttachments":true}""";
        var old = Json.Deserialize<FormDef>(legacy)!;
        Assert.True(old.Enabled);
        Assert.Equal(FormEnterBehavior.NextField, old.EnterBehavior);
        Assert.Equal(FormDensity.Comfortable, old.Density);
        Assert.Null(old.Background);
        Assert.Equal(FormFieldEnterBehavior.Inherit, old.Sections[0].Fields[0].EnterBehavior);
    }

    [Fact]
    public void Integration_form_design_survives_save_and_reopen()
    {
        using var env = new TestEnv();
        var (info, sys, user) = env.NewSystem();
        var t0 = TestEnv.AddCustomers(sys, user);
        sys.Records.Save(user, t0, null, new Dictionary<string, object?> { ["Name"] = "سجل" });

        var d = sys.Context.CloneDesign();
        var t = d.Table(t0.Id)!;
        var form = DesignOps.GenerateForm(d, t);
        FF(form, t, "Phone").EnabledWhen = "[Status] = \"نشط\"";
        FF(form, t, "Balance").TabIndex = 1;
        form.Density = FormDensity.Compact;
        var versions = new List<FormVersionSnapshot>();
        FormPublisher.Publish(versions, form, user.UserName, "إصدار اختبار");
        d.FormVersions.AddRange(versions);
        sys.Context.SaveDesign(d, user);

        var (sys2, _) = env.Open(info.SystemId);
        var reopened = sys2.Context.Design.Forms.FirstOrDefault(x => x.Id == form.Id);
        Assert.NotNull(reopened);
        Assert.Equal(FormDensity.Compact, reopened!.Density);
        Assert.Equal("[Status] = \"نشط\"", FF(reopened, t, "Phone").EnabledWhen);
        Assert.Equal(1, FF(reopened, t, "Balance").TabIndex);
        Assert.Single(sys2.Context.Design.FormVersions);
        Assert.Equal(1, sys2.Context.Design.FormVersions[0].Version);
        // previously saved record data is untouched by design changes
        Assert.Single(sys2.Records.List(user, new RecordQuery { Table = t }).Rows);
    }
}
