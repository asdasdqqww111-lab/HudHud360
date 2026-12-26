using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClosedXML.Excel;
using HudHud360.Office.Formulas;
using HudHud360.Core.Common;

namespace HudHud360.Office.Sheets;

/// <summary>
/// Native JSON format (.hhsheet.json, format 2) and XLSX import/export with a compatibility report.
/// Formulas are stored as typed (Excel syntax). Macros are never imported or executed.
/// </summary>
public static class WorkbookIO
{
    public const int CurrentFormat = 2;

    private sealed class FileDto
    {
        public int Format { get; set; } = CurrentFormat;
        public List<SheetDto> Sheets { get; set; } = [];
        public List<PivotDef>? Pivots { get; set; }
    }
    private sealed class SheetDto
    {
        public string Name { get; set; } = "";
        public bool Rtl { get; set; } = true;
        public Dictionary<int, double>? Widths { get; set; }
        public Dictionary<int, double>? Heights { get; set; }
        public List<int>? HiddenRows { get; set; }
        public List<int>? HiddenCols { get; set; }
        public int FrozenRows { get; set; }
        public int FrozenCols { get; set; }
        public bool Gridlines { get; set; } = true;
        public List<CellRange>? Merges { get; set; }
        public List<ConditionalRule>? Conditional { get; set; }
        public List<ValidationRule>? Validations { get; set; }
        public SheetFilter? Filter { get; set; }
        public List<ChartDef>? Charts { get; set; }
        public PageSetup? Page { get; set; }
        public SheetProtection? Protection { get; set; }
        public List<CellDto> Cells { get; set; } = [];
    }
    private sealed class CellDto
    {
        public int R { get; set; }
        public int C { get; set; }
        public string? I { get; set; }
        public CellStyle? S { get; set; }
        public string? N { get; set; }
    }

    private static readonly JsonSerializerOptions Opts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    // ================================================================ JSON
    public static string ToJson(Workbook wb) => JsonSerializer.Serialize(new FileDto
    {
        Pivots = wb.Pivots.Count == 0 ? null : wb.Pivots,
        Sheets = wb.Sheets.Select(s => new SheetDto
        {
            Name = s.Name, Rtl = s.RightToLeft,
            Widths = s.ColumnWidths.Count == 0 ? null : new(s.ColumnWidths),
            Heights = s.RowHeights.Count == 0 ? null : new(s.RowHeights),
            HiddenRows = s.HiddenRows.Count == 0 ? null : s.HiddenRows.Order().ToList(),
            HiddenCols = s.HiddenCols.Count == 0 ? null : s.HiddenCols.Order().ToList(),
            FrozenRows = s.FrozenRows, FrozenCols = s.FrozenCols, Gridlines = s.ShowGridlines,
            Merges = s.Merges.Count == 0 ? null : s.Merges,
            Conditional = s.ConditionalRules.Count == 0 ? null : s.ConditionalRules,
            Validations = s.Validations.Count == 0 ? null : s.Validations,
            Filter = s.Filter, Charts = s.Charts.Count == 0 ? null : s.Charts,
            Page = s.PageSetup, Protection = s.Protection.IsProtected ? s.Protection : null,
            Cells = s.UsedCells.OrderBy(c => c.Key.Row).ThenBy(c => c.Key.Col)
                .Select(c => new CellDto { R = c.Key.Row, C = c.Key.Col, I = c.Value.Input, S = c.Value.Style is { IsEmpty: false } st ? st : null, N = c.Value.Note }).ToList()
        }).ToList()
    }, Opts);

    public static Workbook FromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<FileDto>(json, Opts) ?? throw new InvalidDataException("ملف جدول غير صالح.");
        if (dto.Format > CurrentFormat) throw new InvalidDataException($"الملف أُنشئ بإصدار أحدث من {Brand.Name}.");
        var wb = new Workbook(withDefaultSheet: false);
        var protections = new List<(Sheet, SheetProtection)>();
        foreach (var s in dto.Sheets)
        {
            var sheet = wb.AddSheet(s.Name);
            sheet.RightToLeft = s.Rtl;
            if (s.Widths is not null) foreach (var (k, v) in s.Widths) sheet.ColumnWidths[k] = v;
            if (s.Heights is not null) foreach (var (k, v) in s.Heights) sheet.RowHeights[k] = v;
            if (s.HiddenRows is not null) sheet.HiddenRows.UnionWith(s.HiddenRows);
            if (s.HiddenCols is not null) sheet.HiddenCols.UnionWith(s.HiddenCols);
            sheet.FrozenRows = s.FrozenRows; sheet.FrozenCols = s.FrozenCols; sheet.ShowGridlines = s.Gridlines;
            if (s.Merges is not null) sheet.Merges.AddRange(s.Merges);
            if (s.Conditional is not null) sheet.ConditionalRules.AddRange(s.Conditional);
            if (s.Validations is not null) sheet.Validations.AddRange(s.Validations);
            sheet.Filter = s.Filter;
            if (s.Charts is not null) sheet.Charts.AddRange(s.Charts);
            if (s.Page is not null) sheet.PageSetup = s.Page;
            foreach (var c in s.Cells)
            {
                var r = new CellRef(c.R, c.C);
                wb.SetRaw(sheet, r, c.I);
                if (c.S is not null || c.N is not null)
                {
                    if (sheet.Get(r) is not { } cell) sheet.Cells[r] = cell = new Cell();
                    cell.Style = c.S; cell.Note = c.N;
                }
            }
            if (s.Protection is { IsProtected: true } p) protections.Add((sheet, p));
        }
        if (dto.Pivots is not null) wb.Pivots.AddRange(dto.Pivots);
        if (wb.Sheets.Count == 0) wb.AddSheet();
        wb.RecalculateAll();
        foreach (var s in wb.Sheets) wb.ApplyFilter(s);
        foreach (var (s, p) in protections) s.Protection = p; // last: loading must not be blocked by protection
        return wb;
    }

    // ================================================================ XLSX export
    public static CompatibilityReport ExportXlsx(Workbook wb, string path)
    {
        var rep = new CompatibilityReport();
        int merges = 0, validations = 0, rules = 0, notes = 0, charts = 0, skippedRules = 0;
        using var x = new XLWorkbook();
        foreach (var s in wb.Sheets)
        {
            var ws = x.Worksheets.Add(s.Name);
            ws.RightToLeft = s.RightToLeft;
            ws.ShowGridLines = s.ShowGridlines;
            foreach (var (k, w) in s.ColumnWidths) ws.Column(k + 1).Width = w;
            foreach (var (k, h) in s.RowHeights) ws.Row(k + 1).Height = h;
            foreach (var r in s.HiddenRows) ws.Row(r + 1).Hide();
            foreach (var c in s.HiddenCols) ws.Column(c + 1).Hide();
            foreach (var (r, c) in s.UsedCells)
            {
                var xc = ws.Cell(r.Row + 1, r.Col + 1);
                if (c.IsFormula) xc.FormulaA1 = FormulaShift.Canonical(c.Input!)[1..];
                else switch (c.Value)
                {
                    case double d: xc.Value = d; break;
                    case bool b: xc.Value = b; break;
                    case string t: xc.Value = t; break;
                }
                if (c.Style is { } st) ApplyStyle(xc.Style, st);
                if (c.Note is { } note) { xc.CreateComment().AddText(note); notes++; }
            }
            foreach (var m in s.Merges) { ws.Range(Addr(m)).Merge(); merges++; }
            if (s.FrozenRows > 0 || s.FrozenCols > 0) ws.SheetView.Freeze(s.FrozenRows, s.FrozenCols);
            foreach (var v in s.Validations) { ExportValidation(ws, v, rep); validations++; }
            foreach (var rule in s.ConditionalRules) { if (ExportRule(ws, rule)) rules++; else skippedRules++; }
            if (s.Filter is { } f)
            {
                ws.Range(Addr(f.Range)).SetAutoFilter();
                if (f.Columns.Count > 0) rep.Warnings.Add($"«{s.Name}»: معايير التصفية لا تُصدَّر، يُصدَّر نطاق التصفية فقط (كل الصفوف ظاهرة في Excel).");
            }
            ExportPage(ws, s.PageSetup);
            if (s.Protection.IsProtected)
            {
                var allowed = XLSheetProtectionElements.SelectEverything;
                if (s.Protection.AllowFormatting) allowed |= XLSheetProtectionElements.FormatEverything;
                if (s.Protection.AllowSortFilter) allowed |= XLSheetProtectionElements.Sort | XLSheetProtectionElements.AutoFilter;
                ws.Protect(allowed);
                if (s.Protection.PasswordHash is not null) rep.Warnings.Add($"«{s.Name}»: الورقة محمية في Excel لكن بدون كلمة المرور (كلمة مرور هدهد لا يمكن تحويلها).");
            }
            charts += s.Charts.Count;
        }
        x.SaveAs(path);

        rep.Supported.Add($"{wb.Sheets.Count} ورقة بالقيم والصيغ والتنسيقات (خط، لون، تعبئة، حدود، محاذاة، التفاف، تنسيق الأرقام)");
        if (merges > 0) rep.Supported.Add($"{merges} نطاق مدمج");
        if (validations > 0) rep.Supported.Add($"{validations} قاعدة تحقق من البيانات");
        if (rules > 0) rep.Supported.Add($"{rules} قاعدة تنسيق شرطي");
        if (notes > 0) rep.Supported.Add($"{notes} ملاحظة خلية");
        rep.Supported.Add("عرض الأعمدة وارتفاع الصفوف والإخفاء والتجميد واتجاه الورقة وإعداد الصفحة");
        if (skippedRules > 0) rep.Warnings.Add($"{skippedRules} قاعدة تنسيق شرطي لم تُصدَّر (قيمة غير صالحة).");
        if (charts > 0) rep.Warnings.Add($"{charts} رسم بياني لا يُصدَّر إلى XLSX في هذا الإصدار؛ يبقى محفوظاً في ملف {Brand.Name}.");
        if (wb.Pivots.Count > 0) rep.Warnings.Add($"{wb.Pivots.Count} جدول محوري يُصدَّر كقيم ثابتة (ليس جدولاً محورياً قابلاً للتحديث في Excel).");
        return rep;
    }

    private static string Addr(CellRange r) => r.ToString();

    private static void ApplyStyle(IXLStyle xs, CellStyle st)
    {
        xs.Font.Bold = st.Bold; xs.Font.Italic = st.Italic;
        if (st.Underline) xs.Font.Underline = XLFontUnderlineValues.Single;
        if (st.Strike) xs.Font.Strikethrough = true;
        if (st.FontSize is { } fs) xs.Font.FontSize = fs;
        if (!string.IsNullOrWhiteSpace(st.FontName)) xs.Font.FontName = st.FontName;
        if (Hex(st.Color) is { } col) xs.Font.FontColor = XLColor.FromHtml(col);
        if (Hex(st.Fill) is { } fill) xs.Fill.BackgroundColor = XLColor.FromHtml(fill);
        if (st.Format is { Length: > 0 } f) xs.NumberFormat.Format = ToExcelFormat(f);
        xs.Alignment.Horizontal = st.Align switch { "start" => XLAlignmentHorizontalValues.Left, "center" => XLAlignmentHorizontalValues.Center, "end" => XLAlignmentHorizontalValues.Right, _ => XLAlignmentHorizontalValues.General };
        if (st.VAlign is { } va) xs.Alignment.Vertical = va switch { "top" => XLAlignmentVerticalValues.Top, "middle" => XLAlignmentVerticalValues.Center, _ => XLAlignmentVerticalValues.Bottom };
        if (st.Wrap) xs.Alignment.WrapText = true;
        if (!string.IsNullOrEmpty(st.Border))
        {
            var bs = st.BorderWeight switch { 2 => XLBorderStyleValues.Medium, 3 => XLBorderStyleValues.Thick, _ => XLBorderStyleValues.Thin };
            var bc = Hex(st.BorderColor) is { } h ? XLColor.FromHtml(h) : XLColor.Black;
            if (st.Border.Contains('T')) { xs.Border.TopBorder = bs; xs.Border.TopBorderColor = bc; }
            if (st.Border.Contains('B')) { xs.Border.BottomBorder = bs; xs.Border.BottomBorderColor = bc; }
            if (st.Border.Contains('S')) { xs.Border.LeftBorder = bs; xs.Border.LeftBorderColor = bc; }
            if (st.Border.Contains('E')) { xs.Border.RightBorder = bs; xs.Border.RightBorderColor = bc; }
        }
        if (st.Unlocked) xs.Protection.Locked = false;
    }

    private static string? Hex(string? c) => c is { Length: 7 } && c[0] == '#' ? c : null;

    private static void ExportValidation(IXLWorksheet ws, ValidationRule v, CompatibilityReport rep)
    {
        var dv = ws.Range(Addr(v.Range)).CreateDataValidation();
        dv.IgnoreBlanks = v.AllowBlank;
        switch (v.Kind)
        {
            case ValidationKind.List:
                var joined = string.Join(",", v.Items);
                if (joined.Length > 250 || v.Items.Any(i => i.Contains(',')))
                    rep.Warnings.Add($"قائمة التحقق في {v.Range} طويلة أو تحتوي فواصل؛ قد يقصّها Excel.");
                dv.List("\"" + joined.Replace("\"", "\"\"") + "\"", true);
                break;
            case ValidationKind.WholeNumber:
                dv.WholeNumber.Between((int)Math.Max(int.MinValue, v.Min ?? int.MinValue), (int)Math.Min(int.MaxValue, v.Max ?? int.MaxValue));
                break;
            case ValidationKind.Decimal:
                dv.Decimal.Between(v.Min ?? -1e300, v.Max ?? 1e300);
                break;
            case ValidationKind.Date:
                dv.Date.Between(v.Min is { } a ? DateTime.FromOADate(a) : new DateTime(1900, 1, 1), v.Max is { } b ? DateTime.FromOADate(b) : new DateTime(9999, 12, 31));
                break;
            case ValidationKind.TextLength:
                dv.TextLength.Between((int)(v.Min ?? 0), (int)(v.Max ?? 32767));
                break;
        }
        if (!string.IsNullOrWhiteSpace(v.Message)) { dv.ErrorMessage = v.Message; dv.ShowErrorMessage = true; }
    }

    private static bool ExportRule(IXLWorksheet ws, ConditionalRule rule)
    {
        var cf = ws.Range(Addr(rule.Range)).AddConditionalFormat();
        static bool Num(string? s, out double d) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        static string Q(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var tl = new CellRef(rule.Range.Top, rule.Range.Left).ToString();
        var abs = $"${CellRef.ColName(rule.Range.Left)}${rule.Range.Top + 1}:${CellRef.ColName(rule.Range.Right)}${rule.Range.Bottom + 1}";
        IXLStyle? st = rule.Kind switch
        {
            CfKind.GreaterThan => Num(rule.Value1, out var a) ? cf.WhenGreaterThan(a) : cf.WhenGreaterThan(Q(rule.Value1)),
            CfKind.LessThan => Num(rule.Value1, out var a) ? cf.WhenLessThan(a) : cf.WhenLessThan(Q(rule.Value1)),
            CfKind.EqualTo => Num(rule.Value1, out var a) ? cf.WhenEquals(a) : cf.WhenEquals(Q(rule.Value1)),
            CfKind.NotEqualTo => Num(rule.Value1, out var a) ? cf.WhenNotEquals(a) : cf.WhenNotEquals(Q(rule.Value1)),
            CfKind.Between => Num(rule.Value1, out var a) && Num(rule.Value2, out var b) ? cf.WhenBetween(a, b) : null,
            CfKind.TextContains => cf.WhenContains(rule.Value1 ?? ""),
            CfKind.Blank => cf.WhenIsBlank(),
            CfKind.NotBlank => cf.WhenNotBlank(),
            CfKind.Duplicate => cf.WhenIsDuplicate(),
            CfKind.Unique => cf.WhenIsUnique(),
            CfKind.AboveAverage => cf.WhenIsTrue($"{tl}>AVERAGE({abs})"),
            CfKind.BelowAverage => cf.WhenIsTrue($"{tl}<AVERAGE({abs})"),
            CfKind.Top => cf.WhenIsTop(int.TryParse(rule.Value1, out var n) ? n : 10, XLTopBottomType.Items),
            CfKind.Bottom => cf.WhenIsBottom(int.TryParse(rule.Value1, out var n) ? n : 10, XLTopBottomType.Items),
            _ => null
        };
        if (st is null) return false;
        if (Hex(rule.Fill) is { } fill) st.Fill.BackgroundColor = XLColor.FromHtml(fill);
        if (Hex(rule.Color) is { } col) st.Font.FontColor = XLColor.FromHtml(col);
        if (rule.Bold) st.Font.Bold = true;
        return true;
    }

    private static void ExportPage(IXLWorksheet ws, PageSetup p)
    {
        var ps = ws.PageSetup;
        ps.PageOrientation = p.Landscape ? XLPageOrientation.Landscape : XLPageOrientation.Portrait;
        ps.PaperSize = p.Paper switch { "A3" => XLPaperSize.A3Paper, "A5" => XLPaperSize.A5Paper, "Letter" => XLPaperSize.LetterPaper, "Legal" => XLPaperSize.LegalPaper, _ => XLPaperSize.A4Paper };
        ps.Margins.Top = p.MarginTopMm / 25.4; ps.Margins.Bottom = p.MarginBottomMm / 25.4;
        ps.Margins.Left = p.MarginLeftMm / 25.4; ps.Margins.Right = p.MarginRightMm / 25.4;
        if (p.FitToWidth) ps.FitToPages(1, 0);
        if (p.PrintArea is { } area) ps.PrintAreas.Add(Addr(area));
        if (p.RepeatRows > 0) ps.SetRowsToRepeatAtTop(1, p.RepeatRows);
        ps.ShowGridlines = p.Gridlines;
        if (!string.IsNullOrWhiteSpace(p.Header)) ps.Header.Center.AddText(p.Header);
        if (!string.IsNullOrWhiteSpace(p.Footer)) ps.Footer.Center.AddText(p.Footer);
        if (p.PageNumbers) ps.Footer.Right.AddText(XLHFPredefinedText.PageNumber, XLHFOccurrence.AllPages);
    }

    /// <summary>.NET format → Excel number format.</summary>
    public static string ToExcelFormat(string f)
    {
        if (f.Length >= 2 && f[0] == 'N' && int.TryParse(f[1..], out var dec)) return "#,##0" + (dec > 0 ? "." + new string('0', dec) : "");
        if (f.Length >= 2 && f[0] == 'P' && int.TryParse(f[1..], out var pd)) return "0" + (pd > 0 ? "." + new string('0', pd) : "") + "%";
        if (f.Length >= 2 && f[0] == 'F' && int.TryParse(f[1..], out var fd)) return "0" + (fd > 0 ? "." + new string('0', fd) : "");
        // date tokens: .NET MM = month, mm = minutes; Excel infers minutes after h / before s
        return f.Replace("MM", "mm").Replace("HH", "hh").Replace("tt", "AM/PM").Replace("dddd", "dddd");
    }

    /// <summary>Excel number format → .NET format (first section; locale/color codes removed). Null = general/unsupported.</summary>
    public static string? FromExcelFormat(string? excel, int id)
    {
        if (string.IsNullOrWhiteSpace(excel) || excel == "General" || excel == "@")
        {
            return id switch
            {
                1 => "0", 2 => "0.00", 3 => "#,##0", 4 => "#,##0.00", 9 => "0%", 10 => "0.00%", 11 => "0.00E+00",
                14 => "yyyy/MM/dd", 15 => "d-MMM-yy", 16 => "d-MMM", 17 => "MMM-yy", 18 => "h:mm tt", 19 => "h:mm:ss tt", 20 => "HH:mm", 21 => "HH:mm:ss", 22 => "yyyy/MM/dd HH:mm",
                _ => null
            };
        }
        var s = excel.Split(';')[0];
        s = global::System.Text.RegularExpressions.Regex.Replace(s, @"\[[^\]]*\]", "", global::System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100));
        s = s.Replace("\\", "").Replace("_)", "").Replace("_(", "").Replace("*", "").Trim();
        if (s.Length == 0 || s == "General") return null;
        var isDate = s.IndexOfAny(['y', 'd', 'h', 's', 'Y', 'D', 'H', 'S']) >= 0 && !s.Contains('#') && !s.Contains('0');
        if (!isDate) return s;
        // month vs minutes: "m" after "h" or before "s" means minutes
        var sb = new StringBuilder();
        var lastWasHour = false;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (ch is 'm' or 'M')
            {
                var j = i; while (j < s.Length && s[j] is 'm' or 'M') j++;
                var run = j - i;
                var next = s[j..].TrimStart(':', ' ', '.');
                var minutes = lastWasHour || next.StartsWith('s') || next.StartsWith('S');
                sb.Append(minutes ? new string('m', Math.Min(run, 2)) : new string('M', run));
                i = j - 1; lastWasHour = false;
                continue;
            }
            if (ch is 'h' or 'H') lastWasHour = true;
            else if (char.IsLetter(ch)) lastWasHour = false;
            sb.Append(ch switch { 'Y' => 'y', 'D' => 'd', 'h' => 'H', 'S' => 's', _ => ch });
        }
        var result = sb.ToString().Replace("AM/PM", "tt").Replace("am/pm", "tt");
        if (result.Contains("tt")) result = result.Replace('H', 'h');
        return result;
    }

    // ================================================================ XLSX import
    public static Workbook ImportXlsx(string path, int maxCells = 2_000_000) => ImportXlsx(path, out _, maxCells);

    public static Workbook ImportXlsx(string path, out CompatibilityReport report, int maxCells = 2_000_000)
    {
        var rep = report = new CompatibilityReport();
        var lower = path.ToLowerInvariant();
        if (lower.EndsWith(".xlsm") || lower.EndsWith(".xltm"))
            rep.Warnings.Add("الملف يحتوي وحدات ماكرو (VBA): لا تُستورد ولا تُنفَّذ أبداً.");
        ScanPackage(path, rep);
        using var x = new XLWorkbook(path);
        var wb = new Workbook(withDefaultSheet: false);
        int count = 0, merges = 0, validations = 0, rules = 0, notes = 0, arrays = 0, themeFills = 0, styled = 0;
        var cfUnsupported = new Dictionary<string, int>();
        var protections = new List<(Sheet, SheetProtection)>();
        foreach (var ws in x.Worksheets)
        {
            var sheet = wb.AddSheet(SafeSheetName(ws.Name, wb));
            if (sheet.Name != ws.Name) rep.Warnings.Add($"اسم الورقة «{ws.Name}» عُدّل إلى «{sheet.Name}».");
            if (ws.Visibility != XLWorksheetVisibility.Visible) rep.Warnings.Add($"الورقة «{ws.Name}» كانت مخفية في Excel وتظهر هنا.");
            sheet.RightToLeft = ws.RightToLeft;
            sheet.ShowGridlines = ws.ShowGridLines;
            foreach (var xc in ws.CellsUsed(XLCellsUsedOptions.Contents | XLCellsUsedOptions.NormalFormats | XLCellsUsedOptions.Comments))
            {
                if (++count > maxCells) throw new InvalidDataException($"الملف أكبر من الحد المسموح ({maxCells:N0} خلية).");
                var r = new CellRef(xc.Address.RowNumber - 1, xc.Address.ColumnNumber - 1);
                string? input = null;
                if (xc.HasFormula)
                {
                    input = "=" + FormulaShift.Canonical(xc.FormulaA1);
                    if (xc.HasArrayFormula) arrays++;
                }
                else if (!xc.IsEmpty(XLCellsUsedOptions.Contents))
                {
                    input = xc.DataType switch
                    {
                        XLDataType.Number => xc.GetDouble().ToString("R", CultureInfo.InvariantCulture),
                        XLDataType.Boolean => xc.GetBoolean() ? "TRUE" : "FALSE",
                        XLDataType.DateTime => xc.GetDateTime().ToOADate().ToString("R", CultureInfo.InvariantCulture),
                        XLDataType.TimeSpan => xc.GetTimeSpan().TotalDays.ToString("R", CultureInfo.InvariantCulture),
                        XLDataType.Error => "'" + xc.GetError(),
                        _ => xc.GetString() is var t && (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _) || t.StartsWith('=') || t.StartsWith('\'')) ? "'" + t : xc.GetString()
                    };
                }
                if (input is not null) wb.SetRaw(sheet, r, input);
                var st = FromXlStyle(xc.Style, xc.DataType, ref themeFills);
                string? note = xc.HasComment ? xc.GetComment().Text : null;
                if (note is not null) notes++;
                if (st is not null || note is not null)
                {
                    if (sheet.Get(r) is not { } cell) sheet.Cells[r] = cell = new Cell();
                    cell.Style = st; cell.Note = note;
                    if (st is not null) styled++;
                }
            }
            // structure
            foreach (var m in ws.MergedRanges) { sheet.Merges.Add(ToRange(m.RangeAddress)); merges++; }
            sheet.FrozenRows = Math.Max(0, ws.SheetView.SplitRow);
            sheet.FrozenCols = Math.Max(0, ws.SheetView.SplitColumn);
            var lastCol = ws.LastColumnUsed(XLCellsUsedOptions.All)?.ColumnNumber() ?? 0;
            for (var c = 1; c <= Math.Min(lastCol + 5, 1000); c++)
            {
                var col = ws.Column(c);
                if (col.IsHidden) sheet.HiddenCols.Add(c - 1);
                if (Math.Abs(col.Width - ws.ColumnWidth) > 0.01) sheet.ColumnWidths[c - 1] = Math.Round(col.Width, 2);
            }
            foreach (var row in ws.RowsUsed(XLCellsUsedOptions.All))
            {
                if (row.IsHidden) sheet.HiddenRows.Add(row.RowNumber() - 1);
                if (Math.Abs(row.Height - ws.RowHeight) > 0.01) sheet.RowHeights[row.RowNumber() - 1] = Math.Round(row.Height, 2);
            }
            foreach (var dv in ws.DataValidations) if (ImportValidation(x, ws, sheet, dv, rep)) validations++;
            foreach (var cf in ws.ConditionalFormats)
            {
                if (ImportRule(sheet, cf) is { } rule) { sheet.ConditionalRules.Add(rule); rules++; }
                else { var k = cf.ConditionalFormatType.ToString(); cfUnsupported[k] = cfUnsupported.GetValueOrDefault(k) + 1; }
            }
            if (ws.AutoFilter.IsEnabled && ws.AutoFilter.Range is { } af)
            {
                sheet.Filter = new SheetFilter { Range = ToRange(af.RangeAddress) };
                if (ws.AutoFilter.HiddenRows.Any()) rep.Warnings.Add($"«{ws.Name}»: معايير التصفية لم تُنقل؛ الصفوف التي أخفتها التصفية نُقلت كصفوف مخفية.");
            }
            ImportPage(ws, sheet, rep);
            if (ws.IsProtected)
            {
                protections.Add((sheet, new SheetProtection
                {
                    IsProtected = true,
                    AllowFormatting = ws.Protection.AllowedElements.HasFlag(XLSheetProtectionElements.FormatCells),
                    AllowSortFilter = ws.Protection.AllowedElements.HasFlag(XLSheetProtectionElements.Sort)
                }));
                if (ws.IsPasswordProtected) rep.Warnings.Add($"«{ws.Name}»: الحماية نُقلت بدون كلمة مرور Excel (يمكن إلغاؤها مباشرة).");
            }
        }
        if (wb.Sheets.Count == 0) wb.AddSheet();
        wb.RecalculateAll();
        foreach (var s in wb.Sheets) wb.ApplyFilter(s);
        foreach (var (s, p) in protections) s.Protection = p;

        var names = x.DefinedNames.Where(n => !n.Name.StartsWith("_xlnm", StringComparison.OrdinalIgnoreCase)).Select(n => n.Name).ToList();
        if (names.Count > 0) rep.Warnings.Add($"{names.Count} اسم معرّف ({string.Join("، ", names.Take(5))}) غير مدعوم في الصيغ؛ الصيغ التي تستخدمها تعطي ‎#NAME?.");
        var unknown = wb.UnknownFunctions().ToList();
        if (unknown.Count > 0) rep.Warnings.Add($"دوال غير مدعومة في محرك الصيغ: {string.Join("، ", unknown.Take(15))} (الخلايا تعرض ‎#NAME? وتبقى الصيغة كما هي).");
        if (arrays > 0) rep.Warnings.Add($"{arrays} صيغة مصفوفة تُحسب كصيغة عادية وقد تختلف نتيجتها.");
        if (themeFills > 0) rep.Warnings.Add($"{themeFills} خلية بلون تعبئة من سمة Excel لم يُنقل لونها.");
        foreach (var (k, n) in cfUnsupported) rep.Warnings.Add($"{n} قاعدة تنسيق شرطي من نوع {k} غير مدعومة ولم تُنقل.");

        rep.Supported.Add($"{wb.Sheets.Count} ورقة و{count:N0} خلية (قيم وصيغ)");
        if (styled > 0) rep.Supported.Add($"تنسيقات {styled:N0} خلية");
        if (merges > 0) rep.Supported.Add($"{merges} نطاق مدمج");
        if (validations > 0) rep.Supported.Add($"{validations} قاعدة تحقق من البيانات");
        if (rules > 0) rep.Supported.Add($"{rules} قاعدة تنسيق شرطي");
        if (notes > 0) rep.Supported.Add($"{notes} تعليق/ملاحظة");
        return wb;
    }

    private static string SafeSheetName(string name, Workbook wb)
    {
        var clean = new string(name.Select(ch => ch is '!' or '\'' or '[' or ']' or '*' or '?' or '/' or '\\' or ':' ? '_' : ch).ToArray()).Trim();
        if (clean.Length == 0) clean = "ورقة";
        var candidate = clean; var i = 2;
        while (wb.Sheet(candidate) is not null) candidate = $"{clean} ({i++})";
        return candidate;
    }

    private static CellRange ToRange(IXLRangeAddress a) =>
        new(a.FirstAddress.RowNumber - 1, a.FirstAddress.ColumnNumber - 1, a.LastAddress.RowNumber - 1, a.LastAddress.ColumnNumber - 1);

    private static string? ColorHex(XLColor? c, ref int themeCount, bool countTheme)
    {
        if (c is null || !c.HasValue) return null;
        try
        {
            if (c.ColorType == XLColorType.Theme) { if (countTheme) themeCount++; return null; }
            var col = c.Color;
            if (col.A == 0) return null;
            return $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        }
        catch (InvalidOperationException) { return null; }
    }

    private static CellStyle? FromXlStyle(IXLStyle xs, XLDataType type, ref int themeFills)
    {
        var st = new CellStyle
        {
            Bold = xs.Font.Bold, Italic = xs.Font.Italic,
            Underline = xs.Font.Underline != XLFontUnderlineValues.None, Strike = xs.Font.Strikethrough,
            Wrap = xs.Alignment.WrapText,
            Unlocked = !xs.Protection.Locked
        };
        if (Math.Abs(xs.Font.FontSize - 11) > 0.01) st.FontSize = xs.Font.FontSize;
        if (!string.IsNullOrEmpty(xs.Font.FontName) && xs.Font.FontName != "Calibri") st.FontName = xs.Font.FontName;
        var none = 0;
        var fc = ColorHex(xs.Font.FontColor, ref none, false);
        if (fc is not null && fc != "#000000") st.Color = fc;
        if (xs.Fill.PatternType != XLFillPatternValues.None) st.Fill = ColorHex(xs.Fill.BackgroundColor, ref themeFills, true);
        st.Align = xs.Alignment.Horizontal switch
        {
            XLAlignmentHorizontalValues.Left => "start", XLAlignmentHorizontalValues.Center or XLAlignmentHorizontalValues.CenterContinuous => "center",
            XLAlignmentHorizontalValues.Right => "end", _ => null
        };
        st.VAlign = xs.Alignment.Vertical switch { XLAlignmentVerticalValues.Top => "top", XLAlignmentVerticalValues.Center => "middle", _ => null };
        var border = (xs.Border.TopBorder != XLBorderStyleValues.None ? "T" : "") + (xs.Border.BottomBorder != XLBorderStyleValues.None ? "B" : "")
                   + (xs.Border.LeftBorder != XLBorderStyleValues.None ? "S" : "") + (xs.Border.RightBorder != XLBorderStyleValues.None ? "E" : "");
        if (border.Length > 0)
        {
            st.Border = border;
            var bs = new[] { xs.Border.TopBorder, xs.Border.BottomBorder, xs.Border.LeftBorder, xs.Border.RightBorder }.Max(b => b switch { XLBorderStyleValues.Thick or XLBorderStyleValues.Double => 3, XLBorderStyleValues.Medium or XLBorderStyleValues.MediumDashed => 2, XLBorderStyleValues.None => 0, _ => 1 });
            st.BorderWeight = bs;
            var bc = ColorHex(xs.Border.TopBorder != XLBorderStyleValues.None ? xs.Border.TopBorderColor : xs.Border.BottomBorderColor, ref none, false);
            if (bc is not null && bc != "#000000") st.BorderColor = bc;
        }
        st.Format = FromExcelFormat(xs.NumberFormat.Format, xs.NumberFormat.NumberFormatId);
        if (st.Format is null && type == XLDataType.DateTime) st.Format = "yyyy/MM/dd";
        if (st.Format is not null)
        {
            try { _ = 12345.678.ToString(st.Format, CultureInfo.InvariantCulture); }
            catch (FormatException) { st.Format = null; }
        }
        return st.IsEmpty ? null : st;
    }

    private static bool ImportValidation(XLWorkbook x, IXLWorksheet ws, Sheet sheet, IXLDataValidation dv, CompatibilityReport rep)
    {
        var ranges = dv.Ranges.Select(r => ToRange(r.RangeAddress)).ToList();
        if (ranges.Count == 0 || dv.AllowedValues == XLAllowedValues.AnyValue) return false;
        static double? D(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        var kind = dv.AllowedValues switch
        {
            XLAllowedValues.List => ValidationKind.List, XLAllowedValues.WholeNumber => ValidationKind.WholeNumber, XLAllowedValues.Decimal => ValidationKind.Decimal,
            XLAllowedValues.Date => ValidationKind.Date, XLAllowedValues.TextLength => ValidationKind.TextLength, _ => (ValidationKind?)null
        };
        if (kind is null) { rep.Warnings.Add($"قاعدة تحقق من نوع {dv.AllowedValues} في {ranges[0]} غير مدعومة ولم تُنقل."); return false; }
        var rule = new ValidationRule { Kind = kind.Value, AllowBlank = dv.IgnoreBlanks, Message = string.IsNullOrWhiteSpace(dv.ErrorMessage) ? null : dv.ErrorMessage };
        if (kind == ValidationKind.List)
        {
            var v = dv.Value ?? "";
            if (v.StartsWith('"')) rule.Items = v.Trim('"').Split(',').Select(i => i.Trim()).Where(i => i.Length > 0).ToList();
            else
            {
                // list from a cell range: copy the current values (static) and warn
                try
                {
                    var src = v.TrimStart('=');
                    var rng = src.Contains('!') ? x.Range(src) : ws.Range(src);
                    rule.Items = rng?.CellsUsed().Select(c => c.GetFormattedString()).Where(t => t.Length > 0).Distinct().ToList() ?? [];
                    rep.Warnings.Add($"قائمة التحقق في {ranges[0]} مرتبطة بنطاق ({src})؛ نُسخت قيمها الحالية كقائمة ثابتة.");
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException)
                {
                    rep.Warnings.Add($"قائمة التحقق في {ranges[0]} تعتمد على صيغة غير مدعومة ({v}) ولم تُنقل.");
                    return false;
                }
            }
            if (rule.Items.Count == 0) return false;
        }
        else
        {
            double? a = D(dv.MinValue), b = D(dv.MaxValue);
            switch (dv.Operator)
            {
                case XLOperator.Between: rule.Min = a; rule.Max = b; break;
                case XLOperator.EqualOrGreaterThan: rule.Min = a; break;
                case XLOperator.GreaterThan: rule.Min = kind == ValidationKind.WholeNumber || kind == ValidationKind.TextLength ? a + 1 : a; break;
                case XLOperator.EqualOrLessThan: rule.Max = a; break;
                case XLOperator.LessThan: rule.Max = kind == ValidationKind.WholeNumber || kind == ValidationKind.TextLength ? a - 1 : a; break;
                case XLOperator.EqualTo: rule.Min = a; rule.Max = a; break;
                default:
                    rep.Warnings.Add($"قاعدة تحقق بمعامل {dv.Operator} في {ranges[0]} غير مدعومة ولم تُنقل.");
                    return false;
            }
            if ((dv.MinValue is { Length: > 0 } && a is null) || (dv.Operator == XLOperator.Between && b is null))
            {
                rep.Warnings.Add($"قاعدة تحقق في {ranges[0]} تعتمد على صيغة ({dv.MinValue}) ولم تُنقل.");
                return false;
            }
        }
        foreach (var r in ranges)
        {
            sheet.Validations.Add(new ValidationRule { Range = r, Kind = rule.Kind, Items = [.. rule.Items], Min = rule.Min, Max = rule.Max, AllowBlank = rule.AllowBlank, Message = rule.Message });
        }
        return true;
    }

    private static ConditionalRule? ImportRule(Sheet sheet, IXLConditionalFormat cf)
    {
        var range = cf.Range is { } r ? ToRange(r.RangeAddress) : (CellRange?)null;
        if (range is null) return null;
        string? V(int i) => cf.Values.TryGetValue(i, out var f) ? f.Value?.Trim('"') : null;
        CfKind? kind = cf.ConditionalFormatType switch
        {
            XLConditionalFormatType.CellIs => cf.Operator switch
            {
                XLCFOperator.GreaterThan => CfKind.GreaterThan, XLCFOperator.LessThan => CfKind.LessThan, XLCFOperator.Between => CfKind.Between,
                XLCFOperator.Equal => CfKind.EqualTo, XLCFOperator.NotEqual => CfKind.NotEqualTo, _ => null
            },
            XLConditionalFormatType.ContainsText => CfKind.TextContains,
            XLConditionalFormatType.IsBlank => CfKind.Blank,
            XLConditionalFormatType.NotBlank => CfKind.NotBlank,
            XLConditionalFormatType.IsDuplicate => CfKind.Duplicate,
            XLConditionalFormatType.IsUnique => CfKind.Unique,
            XLConditionalFormatType.Top10 when !cf.Percent => cf.Bottom ? CfKind.Bottom : CfKind.Top,
            XLConditionalFormatType.AboveAverage => cf.Bottom ? CfKind.BelowAverage : CfKind.AboveAverage,
            _ => null
        };
        if (kind is null) return null;
        var rule = new ConditionalRule { Range = range.Value, Kind = kind.Value, Value1 = V(1), Value2 = V(2) };
        if (kind is CfKind.Top or CfKind.Bottom && rule.Value1 is null) rule.Value1 = "10";
        // values that are formulas referring to cells are not supported
        if (kind is CfKind.GreaterThan or CfKind.LessThan or CfKind.Between or CfKind.EqualTo or CfKind.NotEqualTo
            && (rule.Value1 is null || CellRef.TryParse(rule.Value1.Replace("$", ""), out _))) return null;
        var none = 0;
        if (cf.Style.Fill.PatternType != XLFillPatternValues.None) rule.Fill = ColorHex(cf.Style.Fill.BackgroundColor, ref none, false);
        rule.Color = ColorHex(cf.Style.Font.FontColor, ref none, false);
        rule.Bold = cf.Style.Font.Bold;
        if (rule.Fill is null && rule.Color is null && !rule.Bold) rule.Fill = "#FFF2CC";
        return rule;
    }

    private static void ImportPage(IXLWorksheet ws, Sheet sheet, CompatibilityReport rep)
    {
        var ps = ws.PageSetup; var p = sheet.PageSetup;
        p.Landscape = ps.PageOrientation == XLPageOrientation.Landscape;
        p.Paper = ps.PaperSize switch { XLPaperSize.A3Paper => "A3", XLPaperSize.A5Paper => "A5", XLPaperSize.LetterPaper => "Letter", XLPaperSize.LegalPaper => "Legal", _ => "A4" };
        if (ps.Margins.Top > 0) p.MarginTopMm = Math.Round(ps.Margins.Top * 25.4, 1);
        if (ps.Margins.Bottom > 0) p.MarginBottomMm = Math.Round(ps.Margins.Bottom * 25.4, 1);
        if (ps.Margins.Left > 0) p.MarginLeftMm = Math.Round(ps.Margins.Left * 25.4, 1);
        if (ps.Margins.Right > 0) p.MarginRightMm = Math.Round(ps.Margins.Right * 25.4, 1);
        p.FitToWidth = ps.PagesWide == 1;
        if (ps.PrintAreas.FirstOrDefault() is { } area) p.PrintArea = ToRange(area.RangeAddress);
        if (ps.FirstRowToRepeatAtTop == 1 && ps.LastRowToRepeatAtTop > 0) p.RepeatRows = ps.LastRowToRepeatAtTop;
        p.Gridlines = ps.ShowGridlines;
        // ClosedXML reads header/footer text per occurrence; odd pages = the normal page header.
        var o = XLHFOccurrence.OddPages;
        var header = ps.Header.Center.GetText(o);
        var footer = ps.Footer.Center.GetText(o);
        var footerRight = ps.Footer.Right.GetText(o);
        p.Header = !string.IsNullOrWhiteSpace(header) && !header.Contains('&') ? header : null;
        p.Footer = !string.IsNullOrWhiteSpace(footer) && !footer.Contains('&') ? footer : null;
        p.PageNumbers = footerRight.Contains("&P") || footer.Contains("&P");
        var dropped = new[] { ps.Header.Left.GetText(o), ps.Header.Right.GetText(o), ps.Footer.Left.GetText(o), footerRight.Replace("&P", "") }
            .Count(t => !string.IsNullOrWhiteSpace(t))
            + (header.Length > 0 && p.Header is null ? 1 : 0) + (footer.Length > 0 && p.Footer is null && !footer.Contains("&P") ? 1 : 0);
        if (dropped > 0) rep.Warnings.Add($"«{ws.Name}»: بعض أجزاء رأس/تذييل الطباعة (يسار/يمين أو رموز تنسيق) لم تُنقل؛ نُقل النص الأوسط وترقيم الصفحات فقط.");
    }

    /// <summary>Reports package parts the importer cannot convert (charts, pivots, macros, images, …) instead of dropping them silently.</summary>
    private static void ScanPackage(string path, CompatibilityReport rep)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            int Count(string prefix) => zip.Entries.Count(e => e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
            var charts = Count("xl/charts/chart");
            var pivots = Count("xl/pivotTables/");
            var media = zip.Entries.Count(e => e.FullName.StartsWith("xl/media/", StringComparison.OrdinalIgnoreCase));
            var ext = Count("xl/externalLinks/");
            var slicers = Count("xl/slicers/");
            var tables = Count("xl/tables/");
            var threaded = Count("xl/threadedComments/");
            if (zip.GetEntry("xl/vbaProject.bin") is not null && !rep.Warnings.Any(w => w.Contains("VBA"))) rep.Warnings.Add("الملف يحتوي وحدات ماكرو (VBA): لا تُستورد ولا تُنفَّذ أبداً.");
            if (charts > 0) rep.Warnings.Add($"{charts} رسم بياني في الملف لم يُستورد (أعد إنشاءه من «رسم بياني»).");
            if (pivots > 0) rep.Warnings.Add($"{pivots} جدول محوري استُورد كقيم فقط (أعد إنشاءه من «جدول محوري» ليصبح قابلاً للتحديث).");
            if (media > 0) rep.Warnings.Add($"{media} صورة/وسائط في الملف لم تُستورد.");
            if (ext > 0) rep.Warnings.Add($"{ext} ارتباط بمصنف خارجي: الصيغ التي تعتمد عليه لن تعمل.");
            if (slicers > 0) rep.Warnings.Add($"{slicers} أداة تقسيم (Slicer) لم تُستورد.");
            if (tables > 0) rep.Warnings.Add($"{tables} جدول Excel منسق (Table) استُورد كخلايا عادية؛ المراجع المنظمة مثل Table1[Col] غير مدعومة.");
            if (threaded > 0) rep.Warnings.Add("التعليقات المتسلسلة (الحديثة) تُستورد كنص التعليق الأول فقط.");
        }
        catch (InvalidDataException)
        {
            throw new InvalidDataException("الملف ليس مصنف Excel صالحاً (XLSX).");
        }
    }
}

public static class WorkbookStyleExtensions
{
    public static void SetStyle(this Workbook wb, Sheet sheet, CellRef r, CellStyle style)
    {
        Workbook.GuardFormatting(sheet);
        if (sheet.Get(r) is { } c) { c.Style = style; return; }
        var cell = new Cell { Style = style };
        sheet.Cells[r] = cell;
    }
}
