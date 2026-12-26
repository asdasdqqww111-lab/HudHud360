using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Design;

namespace HudHud360.Tests;

/// <summary>Offline rule-based smart builder: parsing, type inference, relations, and applying to a real system DB.</summary>
[Trait("Category", "EngineTests")]
public class SmartBuilderTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private const string Description = """
        جدول العملاء: الاسم*، رقم الهاتف، البريد الإلكتروني، تاريخ الميلاد، الرصيد، ملاحظات
        الطلبات: رقم الطلب، تاريخ الطلب، الحالة (جديد/قيد التنفيذ/مكتمل)، الإجمالي، مدفوع
        كل عميل له عدة طلبات
        شيء غير مفهوم تماماً هنا
        """;

    [Fact]
    public void Parses_tables_fields_types_and_relations()
    {
        var p = SmartBuilder.Propose(Description, new SystemDesign());
        Assert.Equal(2, p.Tables.Count);
        var c = p.Tables.Single(t => t.Name == "العملاء");
        Assert.Equal(6, c.Fields.Count); // الاسم + 5 (the explicit الاسم* merges into the default one)
        Assert.True(c.Fields[0].Required);
        Assert.Equal(FieldType.Phone, c.Fields.Single(f => f.Name == "رقم الهاتف").Type);
        Assert.Equal(FieldType.Email, c.Fields.Single(f => f.Name == "البريد الإلكتروني").Type);
        Assert.Equal(FieldType.Date, c.Fields.Single(f => f.Name == "تاريخ الميلاد").Type);
        Assert.Equal(FieldType.Money, c.Fields.Single(f => f.Name == "الرصيد").Type);
        Assert.Equal(FieldType.LongText, c.Fields.Single(f => f.Name == "ملاحظات").Type);

        var o = p.Tables.Single(t => t.Name == "الطلبات");
        var status = o.Fields.Single(f => f.Name == "الحالة");
        Assert.Equal(FieldType.SingleChoice, status.Type);
        Assert.Equal(["جديد", "قيد التنفيذ", "مكتمل"], status.Choices);
        Assert.Equal(FieldType.AutoNumber, o.Fields.Single(f => f.Name == "رقم الطلب").Type);
        Assert.Equal(FieldType.Boolean, o.Fields.Single(f => f.Name == "مدفوع").Type);

        var r = Assert.Single(p.Relations);
        Assert.Equal(("العملاء", "الطلبات", RelationType.OneToMany), (r.Parent, r.Child, r.Type));
        Assert.Contains(p.Notes, n => n.Contains("لم أفهم"));
    }

    [Fact]
    public void Apply_creates_real_tables_after_approval_and_reuses_existing_tables()
    {
        var (_, sys, admin) = _env.NewSystem();
        var design = sys.Context.CloneDesign();
        var p = SmartBuilder.Propose(Description, design);
        var done = SmartBuilder.Apply(p, design, scaffoldUi: true);
        Assert.Contains(done, d => d.StartsWith("علاقة"));
        sys.Context.SaveDesign(design, admin.UserName, applySchema: true);

        var orders = sys.Context.Design.Tables.Single(t => t.DisplayName == "الطلبات");
        var customers = sys.Context.Design.Tables.Single(t => t.DisplayName == "العملاء");
        Assert.Contains(sys.Context.Design.Relations, x => x.FromTableId == customers.Id && x.ToTableId == orders.Id);
        Assert.Contains(sys.Context.Design.Screens, s => s.Components.Count > 0);
        var saved = sys.Records.Save(admin, customers, null, new Dictionary<string, object?> { [customers.Field(customers.DisplayFieldId!)!.Name] = "أحمد" });
        Assert.True(saved.Id > 0 && saved.Created);

        // a second description referencing an existing table adds fields to it instead of duplicating it
        var design2 = sys.Context.CloneDesign();
        var p2 = SmartBuilder.Propose("العملاء: المدينة، الرصيد", design2);
        var t = Assert.Single(p2.Tables);
        Assert.True(t.Exists);
        Assert.Single(t.Fields); // الرصيد already exists
        SmartBuilder.Apply(p2, design2, false);
        Assert.Single(design2.Tables, x => x.DisplayName == "العملاء");
    }

    [Fact]
    public void Empty_or_unknown_text_produces_no_changes()
    {
        Assert.True(SmartBuilder.Propose("", new SystemDesign()).IsEmpty);
        var p = SmartBuilder.Propose("مرحبا كيف الحال", new SystemDesign());
        Assert.True(p.IsEmpty);
        Assert.NotEmpty(p.Notes);
    }
}
