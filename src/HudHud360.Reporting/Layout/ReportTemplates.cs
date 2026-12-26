using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using HudHud360.Core.Common;

namespace HudHud360.Reporting.Layout;

/// <summary>Converts legacy <see cref="ReportDef"/> definitions to the unified layout (the original is never modified).</summary>
public static class LegacyConverter
{
    public static ReportLayout Convert(ReportDef r, TableDef t, DisplayOptions? disp = null)
    {
        var l = new ReportLayout
        {
            Title = r.Title, Subtitle = r.Subtitle, MigratedFrom = r.Id,
            Page = new PageSetup { Orientation = r.Landscape ? PageOrientation.Landscape : PageOrientation.Portrait, Margins = new Margins { Top = 10, Right = 10, Bottom = 10, Left = 10 } },
            Formats = new FormatSettings { Direction = r.RightToLeft ? TextDirection.RightToLeft : TextDirection.LeftToRight, DateFormat = disp?.DateFormat ?? "yyyy/MM/dd", Language = disp?.Language ?? "ar" },
            Data = new LayoutData
            {
                TableId = t.Id, ReportId = r.Id, Filter = r.Filter, Sort = [.. r.Sort.Select(x => new SortSpec { Path = x.Path, Descending = x.Descending })], IncludeArchived = r.IncludeArchived,
                Groups = r.GroupBy is null ? [] : [new GroupLevel { Path = r.GroupBy }]
            }
        };
        var body = ReportTemplates.BodyWidth(l);
        var rtl = r.RightToLeft;
        var header = new LayoutBand { Kind = BandKind.PageHeader, Name = "رأس الصفحة", HeightMm = 26 };
        if (r.ShowLogo) header.Elements.Add(new LayoutElement { Kind = ElementKind.Logo, Name = "الشعار", X = rtl ? body - 22 : 0, Y = 1, W = 22, H = 18, Resource = "logo" });
        header.Elements.Add(ReportTemplates.Text("العنوان", "{report.title}", rtl ? 0 : 26, 1, body - 26, 9, 15, true, HAlign.Start));
        header.Elements.Add(ReportTemplates.Text("الفرعي/النظام", string.IsNullOrWhiteSpace(r.Subtitle) ? "{system}" : "{report.subtitle} — {system}", rtl ? 0 : 26, 10, body - 26 - 50, 6, 9, false, HAlign.Start, muted: true));
        if (r.ShowPrintDate) header.Elements.Add(ReportTemplates.Text("تاريخ الطباعة", "طُبع: {print.datetime} — {user.full}", rtl ? 0 : body - 70, 16, 70, 5, 8, false, rtl ? HAlign.Start : HAlign.End, muted: true));
        if (!string.IsNullOrWhiteSpace(r.HeaderText)) header.Elements.Add(ReportTemplates.Text("نص الرأس", r.HeaderText!, rtl ? 26 : 0, 16, body - 26 - 72, 5, 8, false, HAlign.Start));
        header.Elements.Add(ReportTemplates.Line(0, 23, body, "#B08A1E", 0.6));
        l.Bands.Add(header);
        l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, Name = "وصف التصفية", HeightMm = 6, Elements = [ReportTemplates.Text("التصفية", "{filter}", 0, 0, body, 5, 8, false, HAlign.Start, muted: true)] });
        var detail = new LayoutBand { Kind = BandKind.Detail, Name = "التفاصيل", HeightMm = 22 };
        var cols = (r.Columns.Count > 0 ? r.Columns : ReportDataBuilder.DefaultColumns(t)).Select(c => new TableColumnSpec
        {
            Path = c.Path, Header = c.Header, Width = c.Width <= 0 ? 1 : c.Width, Format = SafeFormat.IsValid(c.Format) ? c.Format : null, Aggregate = c.Aggregate,
            Align = ReportTemplates.IsNumericPath(t, c.Path) ? HAlign.End : HAlign.Start
        }).ToList();
        detail.Elements.Add(new LayoutElement { Kind = ElementKind.Table, Name = "الجدول", X = 0, Y = 0, W = body, H = 22, Table = new TableSpec { Columns = cols, ShowGrandTotals = r.ShowGrandTotals, FontSize = 9 } });
        l.Bands.Add(detail);
        if (r.Signatures.Count > 0 || !string.IsNullOrWhiteSpace(r.FooterText))
        {
            var footer = new LayoutBand { Kind = BandKind.ReportFooter, Name = "التواقيع", HeightMm = r.Signatures.Count > 0 ? 34 : 10, KeepTogether = true };
            var n = r.Signatures.Count;
            for (var i = 0; i < n; i++)
            {
                var w = body / n;
                footer.Elements.Add(new LayoutElement { Kind = ElementKind.Signature, Name = r.Signatures[i], X = rtl ? body - (i + 1) * w + 2 : i * w + 2, Y = 6, W = w - 4, H = 26, Signature = new SignatureSpec { Label = r.Signatures[i], Role = SignatureRole.Custom } });
            }
            if (!string.IsNullOrWhiteSpace(r.FooterText)) footer.Elements.Add(ReportTemplates.Text("نص التذييل", r.FooterText!, 0, 0, body, 5, 8, false, HAlign.Center, muted: true));
            l.Bands.Add(footer);
        }
        var pf = new LayoutBand { Kind = BandKind.PageFooter, Name = "تذييل الصفحة", HeightMm = 9 };
        pf.Elements.Add(ReportTemplates.Line(0, 1, body, "#D9D9D9", 0.4));
        if (r.ShowPageNumbers) pf.Elements.Add(new LayoutElement { Kind = ElementKind.PageNumber, Name = "رقم الصفحة", X = 0, Y = 2.5, W = body, H = 5, Style = new ElementStyle { Align = HAlign.Center, FontSize = 8 } });
        l.Bands.Add(pf);
        return l;
    }
}

/// <summary>Built-in, editable, domain-neutral templates. Fields are chosen by type (numbers, dates, choices), never by name or domain.</summary>
public static class ReportTemplates
{
    public static readonly IReadOnlyList<(string Key, string Name, string Description)> Catalogue =
    [
        ("official", "تقرير رسمي", "ترويسة رسمية، رمز مرجعي وQR، جدول، تواقيع المُعِد والمراجِع والمعتمِد وموضع الختم في الصفحة الأخيرة"),
        ("administrative", "تقرير إداري", "عنوان ووصف التصفية وجدول مع الإجماليات وتوقيع المُعِد"),
        ("detailed", "تقرير تفصيلي", "بطاقة لكل سجل تعرض كل الحقول المسموحة بتسميات وقيم"),
        ("summary", "تقرير ملخص", "جدول ملخص لكل مجموعة مع العدد والمجاميع ومؤشر رئيسي"),
        ("statistical", "تقرير إحصائي", "مخطط أعمدة ومخطط دائري وبطاقات إحصائية وجدول ملخص"),
        ("followup", "تقرير متابعة", "جدول مجمّع حسب حقل اختيار مع أعداد كل مجموعة وصفوف متناوبة"),
        ("achievement", "تقرير إنجاز", "مؤشرات أداء ومخطط أعمدة وجدول تفصيلي"),
        ("inventory", "تقرير جرد", "جدول مجمّع بمجاميع فرعية وإجمالي للحقول الرقمية"),
        ("movement", "تقرير حركة", "حركة مرتبة حسب التاريخ مع بداية ونهاية الفترة"),
        ("records", "تقرير سجلات", "سجل واحد في كل صفحة مع الصورة إن وُجدت"),
        ("comparison", "تقرير مقارنة", "مخطط مقارنة بين حقلين رقميين وجدول ملخص"),
        ("archive", "تقرير أرشيفي", "جدول مضغوط أفقي بكل الحقول وعلامة «نسخة أرشيفية»"),
        ("operations", "تقرير تشغيلي", "أشرطة رأس وتذييل للمجموعات مع مجاميع فرعية"),
        ("executive", "ملخص تنفيذي", "صفحة واحدة: مؤشرات وبطاقات ومخطط وأهم الأرقام"),
        ("multisection", "تقرير متعدد الأقسام", "قسم ملخص، قسم مخططات، ثم قسم تفصيلي في صفحة جديدة، ثم التواقيع"),
    ];

    public static double BodyWidth(ReportLayout l)
    {
        var (w, _) = Units.PageMm(l.Page, l.Page.Orientation);
        return Math.Round(w - l.Page.Margins.Left - l.Page.Margins.Right, 1);
    }

    public static bool IsNumericPath(TableDef t, string path) =>
        path.StartsWith('=') || t.Field(path) is { } f && FieldTypeInfo.IsNumeric(f.Type) && f.Type is not (FieldType.Rating or FieldType.Duration);

    public static LayoutElement Text(string name, string text, double x, double y, double w, double h, double size, bool bold, HAlign align, bool muted = false, string? color = null) => new()
    {
        Kind = ElementKind.Text, Name = name, Text = text, X = x, Y = y, W = w, H = h,
        Style = new ElementStyle { FontSize = size, Bold = bold, Align = align, Color = color ?? (muted ? "#6B6B6B" : null), Wrap = true }
    };

    public static LayoutElement Line(double x, double y, double w, string color, double width) => new()
    {
        Kind = ElementKind.Line, Name = "خط", X = x, Y = y, W = w, H = 0, Style = new ElementStyle { BorderColor = color, BorderWidth = width, Border = BorderStyle.Solid }
    };

    private static IEnumerable<FieldDef> Usable(TableDef t) =>
        t.OrderedFields.Where(f => f.Type is not (FieldType.Secret or FieldType.Signature or FieldType.Image or FieldType.File or FieldType.RichText));

    private static List<TableColumnSpec> Columns(TableDef? t, int max, bool totals)
    {
        if (t is null) return [];
        return Usable(t).Where(f => f.Type != FieldType.LongText).Take(max).Select(f => new TableColumnSpec
        {
            Path = f.Name, Header = f.DisplayName, Width = f.Type is FieldType.ShortText ? 1.4 : 1,
            Align = IsNumericPath(t, f.Name) ? HAlign.End : HAlign.Start,
            Aggregate = totals && IsNumericPath(t, f.Name) && f.Type is not FieldType.AutoNumber ? AggregateKind.Sum : AggregateKind.None
        }).ToList();
    }

    private static FieldDef? FirstOf(TableDef? t, params FieldType[] types) => t?.OrderedFields.FirstOrDefault(f => types.Contains(f.Type));
    private static FieldDef? Numeric(TableDef? t, int skip = 0) => t?.OrderedFields.Where(f => FieldTypeInfo.IsNumeric(f.Type) && f.Type is not (FieldType.AutoNumber or FieldType.Rating or FieldType.Duration)).Skip(skip).FirstOrDefault();

    private static LayoutBand PageHeader(double body, bool formal, bool rtl = true)
    {
        var b = new LayoutBand { Kind = BandKind.PageHeader, Name = "رأس الصفحة", HeightMm = formal ? 30 : 22 };
        b.Elements.Add(new LayoutElement { Kind = ElementKind.Logo, Name = "الشعار", X = rtl ? body - 20 : 0, Y = 1, W = 20, H = 17, Resource = "logo" });
        if (formal)
        {
            b.Elements.Add(Text("الجهة", "{org}", rtl ? body - 90 : 22, 1, 68, 6, 10, true, HAlign.Start));
            b.Elements.Add(Text("النظام", "{system}", rtl ? body - 90 : 22, 7, 68, 5, 8, false, HAlign.Start, muted: true));
            b.Elements.Add(Text("العنوان", "{report.title}", body / 2 - 45, 9, 90, 9, 15, true, HAlign.Center));
            b.Elements.Add(Text("المرجع", "المرجع: {report.name}\nالتاريخ: {print.date}", rtl ? 18 : body - 62, 2, 44, 11, 8, false, HAlign.Start));
            b.Elements.Add(new LayoutElement { Kind = ElementKind.QrCode, Name = "رمز QR", X = rtl ? 0 : body - 16, Y = 1, W = 16, H = 16, Text = "{report.name} | {print.datetime} | {user}" });
            b.Elements.Add(Line(0, 27, body, "#B08A1E", 0.8));
        }
        else
        {
            b.Elements.Add(Text("العنوان", "{report.title}", rtl ? 0 : 23, 1, body - 23, 9, 15, true, HAlign.Start));
            b.Elements.Add(Text("العنوان الفرعي", "{report.subtitle}", rtl ? 60 : 23, 10, body - 83, 6, 9, false, HAlign.Start, muted: true));
            b.Elements.Add(Text("تاريخ الطباعة", "{print.date} {print.time}", rtl ? 0 : body - 58, 10, 58, 6, 8, false, rtl ? HAlign.Start : HAlign.End, muted: true));
            b.Elements.Add(Line(0, 19, body, "#B08A1E", 0.6));
        }
        return b;
    }

    private static LayoutBand PageFooter(double body, string? legal = null)
    {
        var b = new LayoutBand { Kind = BandKind.PageFooter, Name = "تذييل الصفحة", HeightMm = legal is null ? 9 : 13 };
        b.Elements.Add(Line(0, 1, body, "#D9D9D9", 0.4));
        b.Elements.Add(new LayoutElement { Kind = ElementKind.PageNumber, Name = "رقم الصفحة", X = body / 2 - 25, Y = 2.5, W = 50, H = 5, Style = new ElementStyle { Align = HAlign.Center, FontSize = 8 } });
        b.Elements.Add(Text("طُبع بواسطة", "طُبع بواسطة {user.full}", body - 60, 2.5, 60, 5, 7, false, HAlign.Start, muted: true));
        b.Elements.Add(Text("تاريخ البيانات", "البيانات حتى: {data.datetime}", 0, 2.5, 60, 5, 7, false, HAlign.End, muted: true));
        if (legal is not null) b.Elements.Add(Text("نص قانوني", legal, 0, 7.5, body, 5, 6.5, false, HAlign.Center, muted: true));
        return b;
    }

    private static LayoutBand Signatures(double body, bool stamp, PageScope pages = PageScope.All)
    {
        var b = new LayoutBand { Kind = BandKind.ReportFooter, Name = "التواقيع والاعتماد", HeightMm = 38, KeepTogether = true, Pages = pages };
        var roles = new[] { (SignatureRole.Preparer, "المُعِد"), (SignatureRole.Reviewer, "المراجِع"), (SignatureRole.Approver, "المعتمِد") };
        var slots = stamp ? 4 : 3;
        var w = body / slots;
        for (var i = 0; i < roles.Length; i++)
            b.Elements.Add(new LayoutElement { Kind = ElementKind.Signature, Name = roles[i].Item2, X = body - (i + 1) * w + 2, Y = 4, W = w - 4, H = 30, Signature = new SignatureSpec { Role = roles[i].Item1, Label = roles[i].Item2, Date = "التاريخ: ........" } });
        if (stamp) b.Elements.Add(new LayoutElement { Kind = ElementKind.Stamp, Name = "الختم", X = 6, Y = 6, W = w - 12, H = 26, Text = "موضع الختم" });
        b.Elements.Add(Text("تنبيه", "التواقيع والأختام المعروضة صور للعرض فقط وليست توقيعاً إلكترونياً موثقاً.", 0, 34, body, 4, 6, false, HAlign.Center, muted: true));
        return b;
    }

    private static LayoutBand TableBand(double body, TableDef? t, int max, bool totals, double fontSize = 9, string name = "التفاصيل")
    {
        var b = new LayoutBand { Kind = BandKind.Detail, Name = name, HeightMm = 16 };
        b.Elements.Add(new LayoutElement { Kind = ElementKind.Table, Name = "الجدول", X = 0, Y = 0, W = body, H = 16, Table = new TableSpec { Columns = Columns(t, max, totals), FontSize = fontSize } });
        return b;
    }

    private static LayoutBand Charts(double body, TableDef? t, BandKind kind, bool pie, bool cards)
    {
        var b = new LayoutBand { Kind = kind, Name = "المخططات", HeightMm = cards ? 92 : 68, KeepTogether = true };
        var cat = FirstOf(t, FieldType.SingleChoice, FieldType.Relation, FieldType.Boolean) ?? FirstOf(t, FieldType.ShortText);
        var num = Numeric(t);
        double y = 0;
        if (cards)
        {
            b.Elements.Add(new LayoutElement { Kind = ElementKind.Chart, Name = "بطاقات", X = 0, Y = 0, W = body, H = 22, Chart = new ChartSpec { Kind = ChartKind.StatCards, Category = cat?.Name, Aggregate = AggregateKind.Count, MaxCategories = 4 } });
            y = 25;
        }
        var w = pie ? body / 2 - 3 : body;
        b.Elements.Add(new LayoutElement { Kind = ElementKind.Chart, Name = "مخطط أعمدة", X = pie ? body / 2 + 3 : 0, Y = y, W = w, H = 64, Chart = new ChartSpec { Kind = ChartKind.Bar, Category = cat?.Name, Value = num?.Name, Aggregate = num is null ? AggregateKind.Count : AggregateKind.Sum, Caption = cat is null ? "العدد" : $"حسب {cat.DisplayName}" } });
        if (pie) b.Elements.Add(new LayoutElement { Kind = ElementKind.Chart, Name = "مخطط دائري", X = 0, Y = y, W = w, H = 64, Chart = new ChartSpec { Kind = ChartKind.Pie, Category = cat?.Name, Aggregate = AggregateKind.Count, Caption = "التوزيع" } });
        return b;
    }

    private static LayoutBand SummaryTable(double body, TableDef? t, BandKind kind, string groupPath)
    {
        var b = new LayoutBand { Kind = kind, Name = "جدول الملخص", HeightMm = 16 };
        var cols = new List<TableColumnSpec> { new() { Path = groupPath, Header = t?.Field(groupPath)?.DisplayName ?? "المجموعة", Width = 2 }, new() { Path = groupPath, Header = "العدد", Aggregate = AggregateKind.Count, Align = HAlign.End } };
        if (t is not null) cols.AddRange(t.OrderedFields.Where(f => IsNumericPath(t, f.Name) && f.Type != FieldType.AutoNumber).Take(3).Select(f => new TableColumnSpec { Path = f.Name, Header = "مجموع " + f.DisplayName, Aggregate = AggregateKind.Sum, Align = HAlign.End }));
        b.Elements.Add(new LayoutElement { Kind = ElementKind.Table, Name = "ملخص", X = 0, Y = 0, W = body, H = 16, Table = new TableSpec { Source = TableSource.GroupSummary, Columns = cols, ShowCount = false, FontSize = 9 } });
        return b;
    }

    /// <summary>Builds a template for a table (or a data-neutral template when <paramref name="t"/> is null, e.g. for global templates).</summary>
    public static ReportLayout Build(string key, TableDef? t, string? title = null)
    {
        var l = new ReportLayout { Title = title ?? (t is null ? Catalogue.First(c => c.Key == key).Name : $"{Catalogue.First(c => c.Key == key).Name} — {t.DisplayName}") };
        l.Data.TableId = t?.Id;
        if (key is "archive") { l.Page.Orientation = PageOrientation.Landscape; l.Page.Margins = new Margins { Top = 8, Right = 8, Bottom = 8, Left = 8 }; }
        var body = BodyWidth(l);
        var choice = FirstOf(t, FieldType.SingleChoice, FieldType.Relation, FieldType.Boolean);
        var date = FirstOf(t, FieldType.Date, FieldType.DateTime);
        switch (key)
        {
            case "official":
                l.Bands.Add(PageHeader(body, formal: true));
                l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, Name = "الموضوع", HeightMm = 12, Elements = [Text("الموضوع", "{report.subtitle}", 0, 0, body, 6, 10, true, HAlign.Start), Text("التصفية", "{filter}", 0, 6, body, 5, 8, false, HAlign.Start, muted: true)] });
                l.Bands.Add(TableBand(body, t, 7, totals: true));
                l.Bands.Add(Signatures(body, stamp: true));
                l.Bands.Add(PageFooter(body, "وثيقة صادرة من النظام. أي تعديل يدوي عليها يُبطلها."));
                break;
            case "administrative":
            case "followup":
            case "inventory":
            case "operations":
                l.Bands.Add(PageHeader(body, formal: false));
                l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, Name = "التصفية", HeightMm = 7, Elements = [Text("التصفية", "{filter}", 0, 0, body, 6, 8, false, HAlign.Start, muted: true)] });
                if (key != "administrative" && choice is not null) l.Data.Groups.Add(new GroupLevel { Path = choice.Name, ShowHeaderRow = key != "operations" });
                if (key == "operations" && choice is not null)
                {
                    l.Bands.Add(new LayoutBand { Kind = BandKind.GroupHeader, Name = "رأس المجموعة", HeightMm = 9, Elements = [new LayoutElement { Kind = ElementKind.Text, Name = "المجموعة", Text = choice.DisplayName + ": {group.key} ({group.count})", X = 0, Y = 1, W = body, H = 7, Style = new ElementStyle { Bold = true, FontSize = 11, Background = "#FBF5E3", Padding = 1.5 } }] });
                    l.Bands.Add(new LayoutBand { Kind = BandKind.GroupFooter, Name = "تذييل المجموعة", HeightMm = 6, Elements = [Text("عدد المجموعة", "عدد سجلات {group.key}: {group.count}", 0, 0.5, body, 5, 8, false, HAlign.End, muted: true)] });
                }
                l.Bands.Add(TableBand(body, t, key == "inventory" ? 6 : 7, totals: key is "inventory" or "administrative" or "operations"));
                if (key == "administrative") l.Bands.Add(new LayoutBand { Kind = BandKind.ReportFooter, Name = "المُعِد", HeightMm = 30, Elements = [new LayoutElement { Kind = ElementKind.Signature, Name = "المُعِد", X = body - 62, Y = 2, W = 60, H = 26, Signature = new SignatureSpec { Role = SignatureRole.Preparer, PersonName = "{user.full}", Date = "{print.date}" } }] });
                l.Bands.Add(PageFooter(body));
                break;
            case "detailed":
            case "records":
            {
                l.Bands.Add(PageHeader(body, formal: false));
                var fields = t is null ? [] : Usable(t).Take(key == "records" ? 18 : 12).ToList();
                var rowH = 6.5; var colW = body / 2;
                var detail = new LayoutBand { Kind = BandKind.Detail, Name = key == "records" ? "سجل في كل صفحة" : "بطاقة السجل", StartOnNewPage = key == "records", KeepTogether = true };
                var img = FirstOf(t, FieldType.Image);
                var x0 = 0.0;
                if (key == "records" && img is not null) { detail.Elements.Add(new LayoutElement { Kind = ElementKind.Image, Name = img.DisplayName, Binding = img.Name, X = 0, Y = 2, W = 45, H = 45, Style = new ElementStyle { Border = BorderStyle.Solid, BorderColor = "#D9D9D9" } }); x0 = 0; colW = (body - 50) / 2; }
                for (var i = 0; i < fields.Count; i++)
                {
                    var col = i % 2; var row = i / 2;
                    var x = body - (col + 1) * colW;
                    detail.Elements.Add(Text("تسمية " + fields[i].DisplayName, fields[i].DisplayName, x + colW * 0.62, 2 + row * rowH, colW * 0.38, rowH - 0.5, 8, true, HAlign.Start, muted: true));
                    detail.Elements.Add(new LayoutElement { Kind = ElementKind.Field, Name = fields[i].DisplayName, Binding = fields[i].Name, X = x, Y = 2 + row * rowH, W = colW * 0.62 - 1, H = rowH - 0.5, CanGrow = true, Style = new ElementStyle { FontSize = 9 } });
                }
                detail.HeightMm = Math.Max(key == "records" && img is not null ? 50 : 10, 4 + Math.Ceiling(fields.Count / 2.0) * rowH);
                detail.Elements.Add(new LayoutElement { Kind = ElementKind.Frame, Name = "إطار", X = x0, Y = 0.5, W = body, H = detail.HeightMm - 1.5, Style = new ElementStyle { BorderColor = "#D9D9D9", BorderWidth = 0.3, Radius = 1.5 } });
                l.Bands.Add(detail);
                l.Bands.Add(PageFooter(body));
                break;
            }
            case "summary":
            case "statistical":
            case "comparison":
            case "achievement":
            case "executive":
            {
                l.Bands.Add(PageHeader(body, formal: false));
                if (choice is not null) l.Data.Groups.Add(new GroupLevel { Path = choice.Name });
                if (key is "summary" or "executive" or "achievement")
                    l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, Name = "المؤشر الرئيسي", HeightMm = 30, Elements = [new LayoutElement { Kind = ElementKind.Chart, Name = "مؤشر", X = body - 60, Y = 2, W = 60, H = 26, Chart = new ChartSpec { Kind = ChartKind.Kpi, Value = Numeric(t)?.Name, Aggregate = Numeric(t) is null ? AggregateKind.Count : AggregateKind.Sum, Caption = Numeric(t) is { } nf ? "إجمالي " + nf.DisplayName : "عدد السجلات" } }, Text("الوصف", "عدد السجلات: {count}\n{filter}", 0, 4, body - 64, 22, 10, false, HAlign.Start)] });
                if (key is "statistical" or "achievement" or "executive") l.Bands.Add(Charts(body, t, BandKind.ReportHeader, pie: key != "achievement", cards: key is "statistical" or "executive"));
                if (key == "comparison")
                {
                    var n1 = Numeric(t); var n2 = Numeric(t, 1);
                    l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, Name = "مقارنة", HeightMm = 72, Elements = [new LayoutElement { Kind = ElementKind.Chart, Name = "مقارنة", X = 0, Y = 2, W = body, H = 66, Chart = new ChartSpec { Kind = ChartKind.Comparison, Category = choice?.Name, Value = n1?.Name, Value2 = n2?.Name, Aggregate = AggregateKind.Sum, Caption = n1 is null ? "اختر حقلين رقميين" : $"{n1.DisplayName} مقابل {n2?.DisplayName ?? "—"}" } }] });
                }
                if (choice is not null) l.Bands.Add(SummaryTable(body, t, BandKind.ReportFooter, choice.Name));
                if (key == "achievement") l.Bands.Add(TableBand(body, t, 6, totals: true));
                l.Bands.Add(PageFooter(body));
                break;
            }
            case "movement":
                l.Bands.Add(PageHeader(body, formal: false));
                l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, Name = "الفترة", HeightMm = 8, Elements = [Text("الفترة", "الفترة من {period.start} إلى {period.end}", 0, 1, body, 6, 10, true, HAlign.Start)] });
                if (date is not null)
                {
                    l.Data.Sort.Add(new SortSpec { Path = date.Name });
                    l.Data.Parameters.Add(new ReportParameter { Name = "period", Label = "الفترة", Kind = ParameterKind.DateRange, Field = date.Name });
                }
                l.Bands.Add(TableBand(body, t, 7, totals: true));
                l.Bands.Add(PageFooter(body));
                break;
            case "archive":
                l.Bands.Add(PageHeader(body, formal: false));
                l.Bands.Add(TableBand(body, t, 14, totals: false, fontSize: 7));
                l.Watermarks.Add(new WatermarkDef { Text = "نسخة أرشيفية", Opacity = 0.10, FontSize = 54 });
                l.Bands.Add(PageFooter(body));
                break;
            case "multisection":
                l.Bands.Add(PageHeader(body, formal: true));
                if (choice is not null) l.Data.Groups.Add(new GroupLevel { Path = choice.Name, ShowHeaderRow = true });
                l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, Name = "القسم 1: الملخص", HeightMm = 18, Elements = [Text("عنوان القسم", "1. الملخص", 0, 0, body, 7, 12, true, HAlign.Start, color: "#B08A1E"), Text("ملخص", "عدد السجلات: {count} — {filter}", 0, 8, body, 8, 9, false, HAlign.Start)] });
                l.Bands.Add(Charts(body, t, BandKind.Custom, pie: true, cards: false));
                var d = TableBand(body, t, 7, totals: true, name: "القسم 2: التفاصيل");
                d.StartOnNewPage = true;
                l.Bands.Add(d);
                l.Bands.Add(Signatures(body, stamp: false));
                l.Bands.Add(PageFooter(body));
                break;
            default:
                return Build("administrative", t, title);
        }
        return l;
    }

    /// <summary>Quick report: opens straight in the designer with sensible defaults.</summary>
    public static ReportLayout Quick(TableDef t) => Build("administrative", t, t.DisplayName);

    /// <summary>Adapts a (global, data-neutral) layout to a table: missing paths are dropped, empty tables get default columns, charts get a category.</summary>
    public static void Rebind(ReportLayout l, TableDef t)
    {
        l.Data.TableId = t.Id;
        bool Exists(string p) => p.StartsWith('=') || p == SystemColumns.Id || t.Field(p.Split('.')[0]) is not null;
        foreach (var e in l.AllElements)
        {
            if (e.Table is { } ts)
            {
                ts.Columns.RemoveAll(c => !Exists(c.Path));
                if (ts.Columns.Count == 0) ts.Columns = ts.Source == TableSource.GroupSummary ? [] : Columns(t, 7, totals: true);
            }
            if (e.Binding is { } b && !Exists(b)) e.Binding = null;
            if (e.Chart is { } ch)
            {
                if (ch.Category is null || !Exists(ch.Category)) ch.Category = FirstOf(t, FieldType.SingleChoice, FieldType.Relation, FieldType.Boolean)?.Name;
                if (ch.Value is not null && !Exists(ch.Value)) { ch.Value = Numeric(t)?.Name; if (ch.Value is null) ch.Aggregate = AggregateKind.Count; }
            }
        }
        l.Data.Groups.RemoveAll(g => !Exists(g.Path));
        l.Data.Sort.RemoveAll(s => !Exists(s.Path));
    }
}

/// <summary>Design validation: errors block saving; warnings are shown in the designer/preview.</summary>
public static class LayoutValidator
{
    public static IEnumerable<string> Errors(ReportLayout l)
    {
        if (l.Format > ReportLayout.CurrentFormat) yield return $"التصميم أُنشئ بإصدار أحدث من {Brand.Name}.";
        var (pw, ph) = Units.PageMm(l.Page, l.Page.Orientation);
        var m = l.Page.Margins;
        if (m.Left < 0 || m.Right < 0 || m.Top < 0 || m.Bottom < 0) yield return "الهوامش لا تكون سالبة.";
        if (m.Left + m.Right >= pw - 20 || m.Top + m.Bottom >= ph - 20) yield return "الهوامش أكبر من الورقة.";
        if (l.Bands.Count > 200) yield return "عدد الأشرطة كبير جداً (الحد 200).";
        if (l.AllElements.Count() > 5000) yield return "عدد العناصر كبير جداً (الحد 5000).";
        foreach (var b in l.Bands)
        {
            if (b.HeightMm < 0 || b.HeightMm > 2000) yield return $"ارتفاع الشريط «{b}» غير صالح.";
            foreach (var e in b.Elements)
            {
                if (e.W < 0 || e.H < 0 || e.W > 5000 || e.H > 5000) yield return $"أبعاد العنصر «{e}» غير صالحة.";
                if (!SafeFormat.IsValid(e.Format)) yield return $"تنسيق العنصر «{e}» غير مسموح: «{e.Format}».";
                if (e.Table is { } t) foreach (var c in t.Columns.Where(c => !SafeFormat.IsValid(c.Format))) yield return $"تنسيق العمود «{c.Header ?? c.Path}» غير مسموح.";
                foreach (var err in ConditionErrors(e.VisibleWhen).Concat(e.Rules.SelectMany(r => ConditionErrors(r.When)))) yield return $"«{e}»: {err}";
                if (e.Table is { } tt) foreach (var err in tt.RowRules.SelectMany(r => ConditionErrors(r.When))) yield return $"«{e}»: {err}";
                foreach (var c in e.Table?.Columns ?? []) if (c.Path.StartsWith('=') && !ExpressionParser.TryParse(c.Path[1..], out _, out var pe)) yield return $"تعبير العمود «{c.Header ?? c.Path}» غير صالح: {pe}";
            }
            foreach (var err in ConditionErrors(b.VisibleWhen)) yield return $"«{b}»: {err}";
        }
        foreach (var err in ConditionErrors(l.Data.Filter)) yield return "التصفية: " + err;
        if (!SafeFormat.IsDate(l.Formats.DateFormat)) yield return "تنسيق التاريخ غير مسموح.";
    }

    private static readonly string[] ApprovalWords = ["معتمد", "مُعتمد", "مصادق", "موافق عليه", "approved", "certified"];
    public static bool ImpliesApproval(string text) => ApprovalWords.Any(x => text.Contains(x, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> ConditionErrors(ConditionNode? n)
    {
        if (n is null) yield break;
        if (n.Kind == ConditionKind.Expression && !ExpressionParser.TryParse(n.Expression ?? "", out _, out var err)) yield return "شرط غير صالح: " + err;
        foreach (var c in n.Children) foreach (var e in ConditionErrors(c)) yield return e;
    }

    public static List<LayoutWarning> Warnings(ReportLayout l, TableDef? t)
    {
        var w = new List<LayoutWarning>();
        var body = ReportTemplates.BodyWidth(l);
        foreach (var b in l.Bands)
        {
            var visible = b.Elements.Where(e => !e.Hidden).ToList();
            foreach (var e in visible)
            {
                var limitW = b.Kind == BandKind.Background ? Units.PageMm(l.Page, l.Page.Orientation).W : body;
                if (e.X < -0.01 || e.X + e.W > limitW + 0.5 || e.Kind != ElementKind.Line && e.Y + e.H > b.HeightMm + 0.5 || e.Y < -0.01)
                    w.Add(new LayoutWarning(WarningKind.OutOfArea, $"العنصر «{e}» يتجاوز حدود الشريط «{b}» أو مساحة الطباعة.", null, e.Id));
                foreach (var tk in Tokens.Parse(e.Text))
                {
                    if (!Tokens.Known.Contains(tk.Name)) w.Add(new LayoutWarning(WarningKind.Format, $"رمز غير معروف {tk} في «{e}».", null, e.Id));
                    else if (t is not null && tk.Arg is { } a && tk.Name is "field" or "f" or "sum" or "avg" or "min" or "max" or "countd" && !a.StartsWith('=') && t.Field(a.Split('.')[0]) is null)
                        w.Add(new LayoutWarning(WarningKind.Data, $"الحقل «{a}» غير موجود في الجدول (العنصر «{e}»).", null, e.Id));
                }
                if (e.Kind == ElementKind.Table && (e.Table?.Columns.Count(c => c.Visible) ?? 0) == 0) w.Add(new LayoutWarning(WarningKind.Data, $"الجدول «{e}» بلا أعمدة.", null, e.Id));
            }
            var texts = visible.Where(e => e.Kind is ElementKind.Text or ElementKind.Field or ElementKind.PageNumber or ElementKind.Image or ElementKind.Logo or ElementKind.Table or ElementKind.Chart or ElementKind.Barcode or ElementKind.QrCode).ToList();
            for (var i = 0; i < texts.Count; i++)
                for (var j = i + 1; j < texts.Count; j++)
                {
                    var a = texts[i]; var c = texts[j];
                    var ox = Math.Min(a.X + a.W, c.X + c.W) - Math.Max(a.X, c.X);
                    var oy = Math.Min(a.Y + a.H, c.Y + c.H) - Math.Max(a.Y, c.Y);
                    if (ox > 0.8 && oy > 0.8 && a.Pages == c.Pages) w.Add(new LayoutWarning(WarningKind.Overlap, $"تداخل بين «{a}» و«{c}» في «{b}».", null, a.Id));
                }
        }
        foreach (var wm in l.Watermarks.Where(x => !string.IsNullOrWhiteSpace(x.Text) && ImpliesApproval(x.Text!)))
            w.Add(new LayoutWarning(WarningKind.Format, $"العلامة المائية «{wm.Text}» توحي بالاعتماد: العلامة المائية نص زخرفي لا يثبت اعتماداً، والاعتماد يُسجَّل في حالة الاعتماد والتوقيعات."));
        var m = l.Page.Margins;
        if (Math.Min(Math.Min(m.Left, m.Right), Math.Min(m.Top, m.Bottom)) < l.Page.SafeAreaMm)
            w.Add(new LayoutWarning(WarningKind.OutsideSafeArea, $"أحد الهوامش أقل من المنطقة الآمنة ({l.Page.SafeAreaMm} مم): قد تقص الطابعة جزءاً من المحتوى."));
        return w;
    }
}
