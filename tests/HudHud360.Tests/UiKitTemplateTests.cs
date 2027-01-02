using HudHud360.Core.Common;
using HudHud360.Domain.Ui;

namespace HudHud360.Tests;

/// <summary>
/// HudHud UI Kit form-template persistence: the designer default (<see cref="FormDef.LayoutTemplate"/>)
/// must survive design serialization exactly (it drives Runtime layout), and every template value must
/// round-trip by name so saved designs stay readable across versions.
/// </summary>
[Trait("Category", "UITests")]
public class UiKitTemplateTests
{
    [Fact]
    public void FormDef_defaults_to_the_classic_template()
    {
        Assert.Equal(FormLayoutTemplate.Classic, new FormDef().LayoutTemplate);
    }

    [Theory]
    [InlineData(FormLayoutTemplate.Classic)]
    [InlineData(FormLayoutTemplate.Cards)]
    [InlineData(FormLayoutTemplate.Wizard)]
    [InlineData(FormLayoutTemplate.CompactEntry)]
    [InlineData(FormLayoutTemplate.QuickEntry)]
    [InlineData(FormLayoutTemplate.Tabs)]
    [InlineData(FormLayoutTemplate.Dense)]
    [InlineData(FormLayoutTemplate.Document)]
    [InlineData(FormLayoutTemplate.Finance)]
    public void Every_layout_template_round_trips_through_design_json(FormLayoutTemplate template)
    {
        var form = new FormDef
        {
            Name = "نموذج",
            TableId = "t1",
            LayoutTemplate = template,
            Sections = [new FormSection { Title = "قسم", Fields = [new FormFieldDef { FieldId = "f1" }] }]
        };
        var json = Json.Serialize(form, false);
        var back = Json.Deserialize<FormDef>(json);
        Assert.Equal(template, back.LayoutTemplate);
        Assert.Equal("f1", back.Sections.Single().Fields.Single().FieldId);
    }

    [Fact]
    public void Legacy_design_json_without_the_template_reads_as_classic()
    {
        // Designs saved before the UI Kit (1.4.0) have no LayoutTemplate member; they must keep
        // rendering exactly as they did (classic sections) instead of breaking.
        const string legacyJson = """{"id":"form-1","name":"قديم","tableId":"t1","presentation":0,"sections":[{"id":"s1","title":"قسم","columns":2,"step":0,"collapsed":false,"fields":[{"fieldId":"f1"}]}]}""";
        var back = Json.Deserialize<FormDef>(legacyJson);
        Assert.Equal(FormLayoutTemplate.Classic, back.LayoutTemplate);
        Assert.Equal("t1", back.TableId);
    }
}
