using HudHud360.Domain.Logic;

namespace HudHud360.Domain.Ui;

public enum FormPresentation { Dialog, SidePanel, Page }

/// <summary>What Enter does in a form run: advance to the next focusable field, stay put, or wrap to the first field at the end.</summary>
public enum FormEnterBehavior { NextField, Stay, Wrap }

/// <summary>Per-field Enter override; Inherit uses the form-level behavior.</summary>
public enum FormFieldEnterBehavior { Inherit, NextField, Stay, Wrap }

/// <summary>Visual density of the runtime form.</summary>
public enum FormDensity { Comfortable, Compact }

/// <summary>
/// Runtime layout template of the form (HudHud UI Kit layout engine).
/// Classic = sections as group boxes in a multi-column grid; Cards = elevated card sections;
/// Wizard = one section per step (auto steps from sections when <see cref="FormDef.Steps"/> is empty);
/// CompactEntry = compact density single column; QuickEntry = single column with immediate focus;
/// Tabs = each section is a free-navigation tab; Dense = many columns with inline labels for
/// data-heavy tables; Document = centered single-column document layout (records/letters);
/// Finance = classic sections plus a live totals strip for Money/Decimal fields.
/// A per-user runtime override (preference <c>formtemplate:&lt;tableId&gt;</c>) wins over this default.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum FormLayoutTemplate { Classic, Cards, Wizard, CompactEntry, QuickEntry, Tabs, Dense, Document, Finance }

public sealed class FormDef
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string TableId { get; set; } = "";
    public FormPresentation Presentation { get; set; } = FormPresentation.Dialog;
    public bool RightToLeft { get; set; } = true;
    public bool AllowDrafts { get; set; } = true;
    public double Width { get; set; } = 640;
    public List<string> Steps { get; set; } = [];
    public List<FormSection> Sections { get; set; } = [];
    /// <summary>Relations whose child records are shown as sub-grids inside the form (edit/view mode).</summary>
    public List<string> ChildRelationIds { get; set; } = [];
    public List<ActionStep> AfterSave { get; set; } = [];
    public bool ShowAttachments { get; set; } = true;
    /// <summary>Disabled forms stay editable in the designer but are skipped when the runtime picks a default form for a table.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Default Enter-key behavior for the whole form (per-field overrides win).</summary>
    public FormEnterBehavior EnterBehavior { get; set; } = FormEnterBehavior.NextField;
    public FormDensity Density { get; set; } = FormDensity.Comfortable;
    /// <summary>UI-Kit layout template applied by the runtime form (designer default; per-user override wins).</summary>
    public FormLayoutTemplate LayoutTemplate { get; set; } = FormLayoutTemplate.Classic;
    /// <summary>Optional background: a hex color like #F4F6FA or a theme resource key like Hh.Surface. Invalid values are ignored at runtime.</summary>
    public string? Background { get; set; }

    public IEnumerable<FormFieldDef> AllFields => Sections.SelectMany(s => s.Fields);
    public override string ToString() => string.IsNullOrWhiteSpace(Title) ? Name : Title;
}

public sealed class FormSection
{
    public string Id { get; set; } = Ids.New();
    public string Title { get; set; } = "";
    public int Columns { get; set; } = 2;
    /// <summary>Zero-based step index for multi-step forms.</summary>
    public int Step { get; set; }
    public bool Collapsed { get; set; }
    public string? VisibleWhen { get; set; }
    public List<FormFieldDef> Fields { get; set; } = [];
}

public sealed class FormFieldDef
{
    public string FieldId { get; set; } = "";
    public string? Label { get; set; }
    public bool ReadOnly { get; set; }
    public bool Hidden { get; set; }
    public bool? Required { get; set; }
    public string? DefaultValue { get; set; }
    public string? VisibleWhen { get; set; }
    /// <summary>Safe expression; the field is disabled (read-only) when it does not hold. Evaluated live against current form values.</summary>
    public string? EnabledWhen { get; set; }
    /// <summary>Safe expression; the field is marked required (asterisk) while it holds. Service-layer validation remains authoritative on save.</summary>
    public string? RequiredWhen { get; set; }
    /// <summary>Form-local help text shown under the field; overrides the table field's help text when set.</summary>
    public string? HelpText { get; set; }
    /// <summary>Explicit focus order (Tab/Enter). 0 = automatic (layout order). Positive values come first, ascending; duplicates keep layout order after them.</summary>
    public int TabIndex { get; set; }
    public FormFieldEnterBehavior EnterBehavior { get; set; } = FormFieldEnterBehavior.Inherit;
    public int ColumnSpan { get; set; } = 1;
    public bool AutoComplete { get; set; } = true;
}

/// <summary>
/// A frozen copy of a form design: references are by FormDef.Id; the snapshot is a deep
/// clone so later design edits never mutate a published version. Owned by Domain so
/// SystemDesign persistence/undo stays layer-clean (Engines.FormPublisher manages them).
/// </summary>
public sealed record FormVersionSnapshot(string FormId, int Version, FormDef Snapshot, DateTime PublishedAt, string PublishedBy, string? Note);
