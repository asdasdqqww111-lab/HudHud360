using HudHud360.Domain.Logic;

namespace HudHud360.Domain.Layouts;

// ============================================================================
// Unified report layout model (1.4). ONE model is shared by the visual designer, the preview,
// the PDF renderer, Windows printing and the XLSX/CSV exporters. All geometry is in millimetres,
// relative to the top-left (RTL designs mirror nothing automatically: what you place is what prints).
// The model is data only: no executable code, no SQL. Expressions/conditions are validated by the engine.
// ============================================================================

public enum PaperKind { A3, A4, A5, Letter, Legal, Custom }
public enum PageOrientation { Portrait, Landscape }

/// <summary>Kinds of band. Page-level bands (Background, PageHeader, PageFooter) repeat per page; the others flow.</summary>
public enum BandKind { Background, PageHeader, ReportHeader, GroupHeader, Detail, GroupFooter, ReportFooter, PageFooter, Custom }

/// <summary>On which pages a band / element / watermark appears.</summary>
public enum PageScope { All, First, NotFirst, Last, NotLast, Odd, Even }

public enum ElementKind
{
    Text, Field, Table, Image, Logo, Rectangle, Ellipse, Line, Frame, Icon, Chart,
    Signature, Stamp, Checkbox, Barcode, QrCode, PageNumber
}

public enum HAlign { Start, Center, End, Justify }
public enum VAlign { Top, Middle, Bottom }
public enum TextDirection { Auto, RightToLeft, LeftToRight }
public enum BorderStyle { None, Solid, Dashed, Dotted }
public enum ImageFit { Contain, Cover, Stretch, None }
public enum ChartKind { Bar, Line, Pie, Area, Comparison, Kpi, StatCards }
public enum SignatureRole { Preparer, Reviewer, Approver, Custom }
public enum TableSource { Rows, GroupSummary }
public enum ParameterKind { Text, Number, Date, DateRange, Choice, CurrentUser }
public enum DesignScope { Global, System, Personal }

public sealed class ReportLayout
{
    /// <summary>Model format; bump when the shape changes so stored designs can be migrated forward.</summary>
    public const int CurrentFormat = 1;
    public int Format { get; set; } = CurrentFormat;
    public string Title { get; set; } = "";
    public string? Subtitle { get; set; }
    public PageSetup Page { get; set; } = new();
    public ReportTheme Theme { get; set; } = new();
    public PaginationSettings Pagination { get; set; } = new();
    public FormatSettings Formats { get; set; } = new();
    public LayoutData Data { get; set; } = new();
    public List<LayoutBand> Bands { get; set; } = [];
    public List<WatermarkDef> Watermarks { get; set; } = [];
    /// <summary>Signature/approval workflow metadata (display only; an image is never a cryptographic signature).</summary>
    public ApprovalInfo Approval { get; set; } = new();
    /// <summary>Set when this layout was produced from a legacy <see cref="ReportDef"/> (id of that report).</summary>
    public string? MigratedFrom { get; set; }

    public LayoutBand? Band(string id) => Bands.FirstOrDefault(b => b.Id == id);
    public IEnumerable<LayoutElement> AllElements => Bands.SelectMany(b => b.Elements);
}

public sealed class Margins
{
    public double Top { get; set; } = 15;
    public double Right { get; set; } = 12;
    public double Bottom { get; set; } = 15;
    public double Left { get; set; } = 12;
    public Margins Clone() => new() { Top = Top, Right = Right, Bottom = Bottom, Left = Left };
}

public sealed class PageSetup
{
    public PaperKind Paper { get; set; } = PaperKind.A4;
    /// <summary>Only used when <see cref="Paper"/> is Custom (portrait dimensions, mm).</summary>
    public double WidthMm { get; set; } = 210;
    public double HeightMm { get; set; } = 297;
    public PageOrientation Orientation { get; set; } = PageOrientation.Portrait;
    public Margins Margins { get; set; } = new();
    /// <summary>Swap left/right margins on even pages (book binding).</summary>
    public bool Mirror { get; set; }
    /// <summary>Extra inner zone (mm) the preview warns about: printers often cannot print the outer 3–5 mm.</summary>
    public double SafeAreaMm { get; set; } = 4;
    /// <summary>Optional overrides for the first / last page (margins and orientation).</summary>
    public PageVariant? First { get; set; }
    public PageVariant? Last { get; set; }
}

public sealed class PageVariant
{
    public PageOrientation? Orientation { get; set; }
    public Margins? Margins { get; set; }
}

public sealed class ReportTheme
{
    public string Name { get; set; } = "افتراضي";
    public string FontFamily { get; set; } = "Noto Naskh Arabic";
    public double FontSize { get; set; } = 10;
    public string Primary { get; set; } = "#1E1F22";
    public string Accent { get; set; } = "#B08A1E";
    public string Text { get; set; } = "#1E1F22";
    public string Muted { get; set; } = "#6B6B6B";
    public string TableHeaderBackground { get; set; } = "#1E1F22";
    public string TableHeaderText { get; set; } = "#FFFFFF";
    public string AlternateRow { get; set; } = "#F7F3E6";
    public string GridLine { get; set; } = "#D9D9D9";
    public string? LogoResourceId { get; set; }
}

public sealed class PaginationSettings
{
    /// <summary>Format of {page.label}: tokens {page} and {pages}.</summary>
    public string Format { get; set; } = "صفحة {page} من {pages}";
    public int StartNumber { get; set; } = 1;
    public bool HideOnFirstPage { get; set; }
}

public sealed class FormatSettings
{
    public string Language { get; set; } = "ar";
    public TextDirection Direction { get; set; } = TextDirection.RightToLeft;
    public string DateFormat { get; set; } = "yyyy/MM/dd";
    public bool Use24Hour { get; set; } = true;
    public bool ShowSeconds { get; set; }
    /// <summary>"ar" (Arabic digits/separators per culture) or "en" / "invariant".</summary>
    public string NumberCulture { get; set; } = "en";
    public string? CurrencySymbol { get; set; }
    public int Decimals { get; set; } = 2;
}

/// <summary>Data side of a layout: one source table, columns, safe visual filter, sort, groups and run-time parameters. No SQL.</summary>
public sealed class LayoutData
{
    public string? TableId { get; set; }
    /// <summary>Optional legacy report (keeps the report-level run right and the original definition).</summary>
    public string? ReportId { get; set; }
    public ConditionNode? Filter { get; set; }
    public List<SortSpec> Sort { get; set; } = [];
    public List<GroupLevel> Groups { get; set; } = [];
    public List<ReportParameter> Parameters { get; set; } = [];
    public bool IncludeArchived { get; set; }
    public int MaxRows { get; set; } = 100_000;
}

public sealed class GroupLevel
{
    public string Path { get; set; } = "";
    public bool Descending { get; set; }
    public bool StartOnNewPage { get; set; }
    public bool RepeatHeaderOnNewPage { get; set; } = true;
    /// <summary>Row shown inside tables for this group (key + count) and subtotal row.</summary>
    public bool ShowHeaderRow { get; set; } = true;
    public bool ShowSubtotals { get; set; } = true;
}

public sealed class ReportParameter
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public ParameterKind Kind { get; set; } = ParameterKind.Text;
    /// <summary>Field the parameter filters (direct field name). Empty = display-only parameter.</summary>
    public string? Field { get; set; }
    public CompareOp Op { get; set; } = CompareOp.Equals;
    public bool Required { get; set; }
    public string? Default { get; set; }
    public List<string> Choices { get; set; } = [];
}

public sealed class LayoutBand
{
    public string Id { get; set; } = Ids.New();
    public BandKind Kind { get; set; } = BandKind.Detail;
    public string Name { get; set; } = "";
    public double HeightMm { get; set; } = 20;
    public bool Visible { get; set; } = true;
    public PageScope Pages { get; set; } = PageScope.All;
    /// <summary>Group level (0-based) for group header/footer bands.</summary>
    public int GroupLevel { get; set; }
    /// <summary>Grow when a growable element needs more room (elements below shift down).</summary>
    public bool CanGrow { get; set; } = true;
    public bool KeepTogether { get; set; } = true;
    public bool StartOnNewPage { get; set; }
    /// <summary>Repeat on each page (report header / custom bands); page bands always repeat.</summary>
    public bool RepeatOnEveryPage { get; set; }
    public ConditionNode? VisibleWhen { get; set; }
    public string? Background { get; set; }
    public List<LayoutElement> Elements { get; set; } = [];
    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Kind.ToString() : Name;
}

public sealed class LayoutElement
{
    public string Id { get; set; } = Ids.New();
    public ElementKind Kind { get; set; } = ElementKind.Text;
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 40;
    public double H { get; set; } = 8;
    public double Rotation { get; set; }
    public int Z { get; set; }
    public bool Locked { get; set; }
    public bool Hidden { get; set; }
    /// <summary>Elements sharing a group id move/select together in the designer.</summary>
    public string? GroupId { get; set; }
    public PageScope Pages { get; set; } = PageScope.All;
    /// <summary>Text grows downwards instead of being cut (the band grows with it).</summary>
    public bool CanGrow { get; set; }
    public ElementStyle Style { get; set; } = new();
    public ConditionNode? VisibleWhen { get; set; }
    public List<ConditionalRule> Rules { get; set; } = [];

    /// <summary>Text template: literal text with tokens such as {field:Name}, {print.date}, {page.label}.</summary>
    public string? Text { get; set; }
    /// <summary>Field path for Field/Image/Checkbox/Barcode/QrCode elements bound to data.</summary>
    public string? Binding { get; set; }
    /// <summary>Safe display format (validated whitelist) for dates/numbers.</summary>
    public string? Format { get; set; }
    /// <summary>Image resource id (stored inside HudHud), "logo" for the system logo, or empty with a Binding to an image field.</summary>
    public string? Resource { get; set; }
    public ImageFit Fit { get; set; } = ImageFit.Contain;
    public TableSpec? Table { get; set; }
    public ChartSpec? Chart { get; set; }
    public SignatureSpec? Signature { get; set; }

    public LayoutElement Clone()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(this);
        var c = System.Text.Json.JsonSerializer.Deserialize<LayoutElement>(json)!;
        c.Id = Ids.New();
        return c;
    }
    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? $"{Kind}" : Name;
}

public sealed class ElementStyle
{
    public string? FontFamily { get; set; }
    public double? FontSize { get; set; }
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public bool Strike { get; set; }
    public string? Color { get; set; }
    public string? Background { get; set; }
    /// <summary>0..1</summary>
    public double Opacity { get; set; } = 1;
    public HAlign Align { get; set; } = HAlign.Start;
    public VAlign VAlign { get; set; } = VAlign.Middle;
    public TextDirection Direction { get; set; } = TextDirection.Auto;
    public double LineHeight { get; set; } = 1.15;
    public double LetterSpacing { get; set; }
    public double Padding { get; set; } = 0.8;
    public BorderStyle Border { get; set; } = BorderStyle.None;
    public double BorderWidth { get; set; } = 0.3;
    public string? BorderColor { get; set; }
    public double Radius { get; set; }
    public bool Shadow { get; set; }
    public bool Wrap { get; set; } = true;
    public int MaxLines { get; set; }

    public ElementStyle Clone() => (ElementStyle)MemberwiseClone();
}

/// <summary>Visual conditional rule: when <see cref="When"/> is true for the current record, apply the overrides.</summary>
public sealed class ConditionalRule
{
    public string Name { get; set; } = "";
    public ConditionNode? When { get; set; }
    public string? Color { get; set; }
    public string? Background { get; set; }
    public bool? Bold { get; set; }
    public bool Hide { get; set; }
}

public sealed class TableSpec
{
    public TableSource Source { get; set; } = TableSource.Rows;
    public List<TableColumnSpec> Columns { get; set; } = [];
    public bool RepeatHeader { get; set; } = true;
    public bool ShowHeader { get; set; } = true;
    public double HeaderHeightMm { get; set; } = 8;
    public double RowHeightMm { get; set; } = 6.5;
    public bool AlternateRows { get; set; } = true;
    public bool Borders { get; set; } = true;
    /// <summary>Rows are never split across pages unless taller than a page.</summary>
    public bool AllowRowSplit { get; set; }
    public bool ShowGrandTotals { get; set; } = true;
    public bool ShowCount { get; set; } = true;
    public string? HeaderBackground { get; set; }
    public string? HeaderColor { get; set; }
    public double? FontSize { get; set; }
    public List<ConditionalRule> RowRules { get; set; } = [];
}

public sealed class TableColumnSpec
{
    public string Path { get; set; } = "";
    public string? Header { get; set; }
    /// <summary>Relative width weight.</summary>
    public double Width { get; set; } = 1;
    public bool Visible { get; set; } = true;
    public HAlign Align { get; set; } = HAlign.Start;
    public string? Format { get; set; }
    public AggregateKind Aggregate { get; set; } = AggregateKind.None;
    public bool Wrap { get; set; } = true;
    /// <summary>Merge consecutive equal cells in this column (vertical merge within a page).</summary>
    public bool MergeRepeated { get; set; }
}

public sealed class ChartSpec
{
    public ChartKind Kind { get; set; } = ChartKind.Bar;
    /// <summary>Category field (grouping key).</summary>
    public string? Category { get; set; }
    /// <summary>Value field; empty = count of records.</summary>
    public string? Value { get; set; }
    public AggregateKind Aggregate { get; set; } = AggregateKind.Count;
    /// <summary>Second value field for comparison charts.</summary>
    public string? Value2 { get; set; }
    public int MaxCategories { get; set; } = 12;
    public bool ShowValues { get; set; } = true;
    public bool ShowLegend { get; set; } = true;
    public List<string> Palette { get; set; } = ["#B08A1E", "#1E1F22", "#4F7CAC", "#7FA650", "#C8553D", "#8E6C8A", "#2A9D8F", "#E9C46A"];
    public string? Caption { get; set; }
}

public sealed class SignatureSpec
{
    public SignatureRole Role { get; set; } = SignatureRole.Preparer;
    public string Label { get; set; } = "";
    public string? PersonName { get; set; }
    public string? JobTitle { get; set; }
    /// <summary>Date token or literal, e.g. {print.date}.</summary>
    public string? Date { get; set; }
    public bool ShowLine { get; set; } = true;
    /// <summary>Optional signature/stamp image resource id. Display only — not a cryptographic signature.</summary>
    public string? ImageResource { get; set; }
}

public sealed class WatermarkDef
{
    public string? Text { get; set; }
    public string? ImageResource { get; set; }
    public double FontSize { get; set; } = 60;
    public string Color { get; set; } = "#B0B0B0";
    public double Opacity { get; set; } = 0.18;
    public double Rotation { get; set; } = -35;
    /// <summary>Centre position as a fraction of the page (0..1).</summary>
    public double CenterX { get; set; } = 0.5;
    public double CenterY { get; set; } = 0.5;
    public double WidthMm { get; set; } = 160;
    public double HeightMm { get; set; } = 40;
    public PageScope Pages { get; set; } = PageScope.All;
    public bool InFront { get; set; }
}

public sealed class ApprovalInfo
{
    /// <summary>Display status: "draft", "reviewed", "approved"… shown by {approval.status}. Never implies a verified signature.</summary>
    public string? Status { get; set; }
    public string? PreparedBy { get; set; }
    public string? ReviewedBy { get; set; }
    public string? ApprovedBy { get; set; }
}

/// <summary>Stored design document (global / system / personal) wrapping a layout plus its management metadata.</summary>
public sealed class ReportDesignDoc
{
    public string Id { get; set; } = Ids.New();
    public DesignScope Scope { get; set; } = DesignScope.System;
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Folder { get; set; } = "";
    /// <summary>Owner user id (personal designs) or platform account id (global templates).</summary>
    public string? OwnerId { get; set; }
    public string? ReportId { get; set; }
    public string? TableId { get; set; }
    public bool IsDefault { get; set; }
    public bool IsTemplate { get; set; }
    /// <summary>Built-in template key (domain-neutral catalogue) when created from one.</summary>
    public string? TemplateKey { get; set; }
    /// <summary>Global templates: platform account ids allowed to use it; "*" = everyone. Ignored for other scopes.</summary>
    public List<string> SharedWith { get; set; } = [];
    public bool Visible { get; set; } = true;
    public int Version { get; set; } = 1;
    public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public ReportLayout Layout { get; set; } = new();
    /// <summary>Global templates only: images embedded as base64 (content-addressed ids), copied into a system when the template is used.</summary>
    public Dictionary<string, string>? EmbeddedResources { get; set; }
    public override string ToString() => Name;
}

/// <summary>Saved print preferences (per user and per report design).</summary>
public sealed class PrintPreferences
{
    public string? PrinterName { get; set; }
    public int Copies { get; set; } = 1;
    public bool Collate { get; set; } = true;
    /// <summary>"all", "current", or a range list such as "1-3,5".</summary>
    public string Range { get; set; } = "all";
    public bool Color { get; set; } = true;
    /// <summary>"OneSided", "TwoSidedLongEdge", "TwoSidedShortEdge".</summary>
    public string Duplex { get; set; } = "OneSided";
    public string? PaperSource { get; set; }
    public string? PaperSize { get; set; }
    public int Dpi { get; set; } = 300;
    public PageOrientation? Orientation { get; set; }
    public bool FitToPrintableArea { get; set; }
    /// <summary>Extra print offset in mm (positive = right/down) to compensate a printer's mechanical shift.</summary>
    public double OffsetXMm { get; set; }
    public double OffsetYMm { get; set; }
    /// <summary>Export file name pattern: {name} {title} {date} {time} {user}.</summary>
    public string? FileNamePattern { get; set; }
    /// <summary>Default export folder (shown to the user when saving).</summary>
    public string? ExportFolder { get; set; }
}
