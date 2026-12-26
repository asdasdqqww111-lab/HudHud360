using HudHud360.Domain.Logic;

namespace HudHud360.Domain.Ui;

public enum FormPresentation { Dialog, SidePanel, Page }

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
    public int ColumnSpan { get; set; } = 1;
    public bool AutoComplete { get; set; } = true;
}
