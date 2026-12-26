using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Platform;
using HudHud360.Reporting;
using HudHud360.Reporting.Layout;

namespace HudHud360.Tests;

/// <summary>
/// Acceptance tests of the unified report layout engine (spec §29). Layout, PDF, raster, XLSX and CSV outputs are produced and inspected for real.
/// Note: these run on the build machine; actual Windows printer output is not covered here (see docs/Reporting-Report.md).
/// </summary>
[Trait("Category", "EngineTests")]
public class ReportEngineTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();
    private int _systems;

    private (SystemServices Sys, UserSession Admin, TableDef T, SystemInfo Info) Seed(int rows = 3)
    {
        _systems++;
        var (info, sys, admin) = _env.NewSystem(_systems == 1 ? "نظام التقارير" : $"نظام التقارير {_systems}");
        var t = TestEnv.AddCustomers(sys, admin);
        for (var i = 1; i <= rows; i++)
            sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = $"عميل {i:D4}", ["Balance"] = i * 10m, ["Status"] = i % 3 == 0 ? "موقوف" : "نشط", ["Pin"] = $"PIN{i:D4}", ["Phone"] = $"77{i:D7}" });
        return (sys, admin, t, info);
    }

    private ReportLibrary Lib(SystemServices sys) => new(sys, _env.Platform.Paths.PlatformDb);
    private ReportGenerator Gen(SystemServices sys) => new(sys, Lib(sys));

    private static ReportDesignDoc Doc(ReportLayout l, TableDef? t, string name = "تصميم اختبار", DesignScope scope = DesignScope.System) =>
        new() { Name = name, Scope = scope, TableId = t?.Id, Layout = l };

    private static ReportLayout Simple(TableDef t) => ReportTemplates.Build("administrative", t, "تقرير العملاء");

    private static int PdfPages(byte[] pdf) => Regex.Matches(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page(?![s\w])").Count;

    private static string? LabelOn(PageOut p) => p.Texts.Select(x => x.Text).FirstOrDefault(x => x.StartsWith("صفحة ", StringComparison.Ordinal) || x.StartsWith("Page ", StringComparison.Ordinal));

    // ------------------------------------------------------------------ templates & design management

    [Fact]
    public void R01_All_15_templates_build_validate_lay_out_and_render_to_pdf()
    {
        var (sys, admin, t, _) = Seed(12);
        Assert.Equal(15, ReportTemplates.Catalogue.Count);
        var gen = Gen(sys);
        foreach (var (key, name, _) in ReportTemplates.Catalogue)
        {
            var neutral = ReportTemplates.Build(key, null, name);
            Assert.Empty(LayoutValidator.Errors(neutral));
            var l = ReportTemplates.Build(key, t, name);
            Assert.Empty(LayoutValidator.Errors(l));
            var r = gen.Layout(admin, new GenerateRequest { Design = Doc(l, t, name) });
            Assert.True(r.Pages.Count >= 1, key);
            Assert.Equal(12, r.RowCount);
            var pdf = PageRenderer.Pdf(r, name);
            Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
            Assert.Equal(r.Pages.Count, PdfPages(pdf));
        }
    }

    [Fact]
    public void R02_Design_is_saved_reopened_versioned_restored_and_soft_deleted()
    {
        var (sys, admin, t, _) = Seed();
        var lib = Lib(sys);
        var d = lib.Save(admin, Doc(Simple(t), t, "أرصدة"));
        Assert.Equal(1, d.Version);
        var again = lib.Get(admin, d.Id)!;
        again.Layout.Page.Paper = PaperKind.A5;
        again.Layout.Bands[0].Elements[1].X = 33.5;
        lib.Save(admin, again, "تعديل");
        var reopened = lib.Get(admin, d.Id)!;
        Assert.Equal(2, reopened.Version);
        Assert.Equal(PaperKind.A5, reopened.Layout.Page.Paper);
        Assert.Equal(33.5, reopened.Layout.Bands[0].Elements[1].X);
        Assert.Equal(2, lib.Versions(admin, d.Id).Count);
        var restored = lib.Restore(admin, d.Id, 1);
        Assert.Equal(3, restored.Version);
        Assert.Equal(PaperKind.A4, lib.Get(admin, d.Id)!.Layout.Page.Paper);
        lib.Rename(admin, d.Id, "أرصدة العملاء");
        lib.MoveToFolder(admin, d.Id, "المالية");
        Assert.Contains("المالية", lib.Folders(admin));
        Assert.Single(lib.List(admin, search: "أرصدة"));
        lib.Delete(admin, d.Id);
        Assert.Null(lib.Get(admin, d.Id));
    }

    [Fact]
    public void R03_Designer_move_resize_align_group_zorder_copy_paste_and_undo_redo()
    {
        var (_, _, t, _) = Seed(0);
        var ds = new DesignSession(Doc(Simple(t), t)) { GridMm = 0.5 };
        var band = ds.Layout.Bands.First(b => b.Kind == BandKind.Detail);
        var a = ds.Add(band.Id, ElementKind.Text, 10, 2);
        var b = ds.Add(band.Id, ElementKind.Rectangle, 60, 4);
        var c = ds.Add(band.Id, ElementKind.Ellipse, 120, 6);
        ds.Move([a.Id], 5.2, 1.1);
        Assert.Equal(15, ds.Find(a.Id)!.Value.Element.X);
        Assert.Equal(3, ds.Find(a.Id)!.Value.Element.Y);
        ds.SetBounds(b.Id, 60, 4, 55.3, 12.26);
        Assert.Equal(55.5, ds.Find(b.Id)!.Value.Element.W);
        ds.Align([a.Id, b.Id, c.Id], AlignKind.Top);
        Assert.All(new[] { a.Id, b.Id, c.Id }, id => Assert.Equal(3, ds.Find(id)!.Value.Element.Y));
        ds.Distribute([a.Id, b.Id, c.Id], horizontal: true);
        ds.Group([a.Id, b.Id]);
        var bx = ds.Find(b.Id)!.Value.Element.X;
        ds.Move([a.Id], 10, 0);                                     // moving one member moves the whole group
        Assert.Equal(bx + 10, ds.Find(b.Id)!.Value.Element.X);
        ds.Order([a.Id], ZOrder.Back);
        Assert.True(ds.Find(a.Id)!.Value.Element.Z < ds.Find(c.Id)!.Value.Element.Z);
        ds.SetLocked([c.Id], true);
        ds.Move([c.Id], 50, 0);                                     // locked elements do not move
        var cx = ds.Find(c.Id)!.Value.Element.X;
        var clip = ds.Copy([c.Id]);
        var pasted = ds.Paste(clip, band.Id);
        Assert.Single(pasted);
        Assert.Equal(cx + 3, pasted[0].X);
        ds.Update(b.Id, "تنسيق", e => { e.Style.Border = BorderStyle.Dashed; e.Style.Background = "#FFEEAA"; });
        ds.FormatPainter(b.Id, [pasted[0].Id]);
        Assert.Equal(ds.Find(b.Id)!.Value.Element.Style.Border, ds.Find(pasted[0].Id)!.Value.Element.Style.Border);
        var count = band.Elements.Count;
        Assert.True(ds.Undo());                                       // format painter
        Assert.Equal(BorderStyle.Solid, ds.Find(pasted[0].Id)!.Value.Element.Style.Border);
        Assert.True(ds.Undo());                                       // style change
        Assert.True(ds.Undo());                                       // paste
        Assert.Equal(count - 1, ds.Layout.Bands.First(x => x.Kind == BandKind.Detail).Elements.Count);
        Assert.True(ds.Redo());
        Assert.True(ds.CanRedo);
        Assert.Equal(count, ds.Layout.Bands.First(x => x.Kind == BandKind.Detail).Elements.Count);
        ds.Delete([pasted[0].Id]);
        Assert.Null(ds.Find(pasted[0].Id));
        Assert.True(ds.Dirty);
        // smart guides snap to another element's edge
        var (sx, _, guides) = ds.SmartSnap(a.Id, ds.Find(c.Id)!.Value.Element.X + 0.7, 30, 10, 5);
        Assert.Equal(ds.Find(c.Id)!.Value.Element.X, sx);
        Assert.Contains(guides, g => g.Vertical);
    }

    // ------------------------------------------------------------------ pagination & flow

    [Fact]
    public void R04_Long_table_repeats_its_header_never_clips_or_loses_rows_and_numbers_pages()
    {
        var (sys, admin, t, _) = Seed(150);
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(Simple(t), t) });
        var n = r.Pages.Count;
        Assert.True(n >= 3, $"pages {n}");
        for (var i = 0; i < n; i++)
        {
            var p = r.Pages[i];
            Assert.Contains(p.Texts, x => x.Text == "الرصيد");                 // repeated table header
            Assert.Equal($"صفحة {i + 1} من {n}", LabelOn(p));
            foreach (var row in p.Texts.Where(x => x.Text.StartsWith("عميل ", StringComparison.Ordinal)))
            {
                Assert.True(row.Y >= p.BodyTop - 0.5f && row.Y + row.H <= p.BodyBottom + 0.5f, $"row outside body on page {i + 1}");
                Assert.False(row.Overflow);
            }
        }
        Console.WriteLine("[R04] last page: " + string.Join(" | ", r.Pages[^1].Texts.Select(x => x.Text).TakeLast(14)));
        var names = r.AllText.Where(x => x.StartsWith("عميل ", StringComparison.Ordinal)).ToList();
        Assert.Equal(150, names.Count);
        Assert.Equal(150, names.Distinct().Count());                                 // each row exactly once
        Assert.Contains(r.AllText, x => x.Contains("113,250", StringComparison.Ordinal)); // grand total 10+20+…+1500
        Assert.DoesNotContain(r.Pages, p => !p.Texts.Any(x => x.Text.StartsWith("عميل ", StringComparison.Ordinal)) && p.Index < n - 1); // no blank pages
    }

    [Fact]
    public void R05_Page_total_stays_correct_when_fonts_or_margins_change()
    {
        var (sys, admin, t, _) = Seed(90);
        var gen = Gen(sys);
        var l = Simple(t);
        int Pages(ReportLayout x)
        {
            var r = gen.Layout(admin, new GenerateRequest { Design = Doc(x, t) });
            Assert.Equal($"صفحة {r.Pages.Count} من {r.Pages.Count}", LabelOn(r.Pages[^1]));
            Assert.Equal($"صفحة 1 من {r.Pages.Count}", LabelOn(r.Pages[0]));
            return r.Pages.Count;
        }
        var baseline = Pages(l);
        var table = l.AllElements.First(e => e.Kind == ElementKind.Table).Table!;
        table.FontSize = 16; table.RowHeightMm = 11;
        var bigger = Pages(l);
        Assert.True(bigger > baseline, $"{bigger} > {baseline}");
        l.Page.Margins.Top = 60; l.Page.Margins.Bottom = 60;
        Assert.True(Pages(l) > bigger);
    }

    [Fact]
    public void R06_Pagination_formats_start_number_hide_on_first_page_and_english()
    {
        var (sys, admin, t, _) = Seed(80);
        var l = Simple(t);
        l.Pagination.StartNumber = 5;
        l.Pagination.HideOnFirstPage = true;
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t) });
        Assert.True(r.Pages.Count >= 2);
        Assert.Null(LabelOn(r.Pages[0]));
        Assert.Equal($"صفحة 6 من {4 + r.Pages.Count}", LabelOn(r.Pages[1]));
        l.Pagination = new PaginationSettings { Format = "Page {page} of {pages}" };
        r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t) });
        Assert.Equal($"Page 1 of {r.Pages.Count}", LabelOn(r.Pages[0]));
    }

    [Fact]
    public void R07_Paper_size_orientation_margins_and_first_page_variant_reach_the_output()
    {
        var (sys, admin, t, _) = Seed(60);
        var l = Simple(t);
        l.Page.Paper = PaperKind.A5; l.Page.Orientation = PageOrientation.Landscape;
        l.Page.Margins = new Margins { Top = 20, Bottom = 20, Left = 30, Right = 10 };
        ReportTemplates.Rebind(l, t);
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t) });
        Assert.Equal(Units.Pt(210), r.Pages[0].WidthPt, 0.5f);
        Assert.Equal(Units.Pt(148), r.Pages[0].HeightPt, 0.5f);
        Assert.Equal(Units.Pt(30), r.Pages[0].Left, 0.5f);
        Assert.Equal(r.Pages[0].WidthPt - Units.Pt(10), r.Pages[0].Right, 0.5f);
        l.Page.Paper = PaperKind.Custom; l.Page.WidthMm = 120; l.Page.HeightMm = 250; l.Page.Orientation = PageOrientation.Portrait;
        l.Page.Margins = new Margins { Top = 10, Bottom = 10, Left = 8, Right = 8 };
        l.Page.First = new PageVariant { Orientation = PageOrientation.Landscape };
        ReportTemplates.Rebind(l, t);
        r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t) });
        Assert.Equal(Units.Pt(250), r.Pages[0].WidthPt, 0.5f);       // first page landscape
        Assert.Equal(Units.Pt(120), r.Pages[1].WidthPt, 0.5f);       // following pages portrait
        var pdf = PageRenderer.Pdf(r);
        Assert.Equal(r.Pages.Count, PdfPages(pdf));
    }

    [Fact]
    public void R08_Print_date_created_date_and_data_date_are_distinct_and_formatted()
    {
        var l = new ReportLayout { Title = "تواريخ" };
        l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, HeightMm = 30, Elements =
        [
            new LayoutElement { Kind = ElementKind.Text, W = 150, H = 8, Text = "P={print.date|yyyy-MM-dd} T={print.time}" },
            new LayoutElement { Kind = ElementKind.Text, Y = 9, W = 150, H = 8, Text = "C={created.date|yyyy-MM-dd} D={data.date|yyyy-MM-dd}" }
        ]});
        l.Formats.Use24Hour = false; l.Formats.ShowSeconds = true; l.Formats.Language = "en";
        var run = new RunContext { PrintedAt = new DateTime(2026, 3, 10, 14, 5, 9), DataAt = new DateTime(2026, 3, 9, 8, 0, 0), DesignCreatedAt = new DateTime(2020, 1, 5, 12, 0, 0, DateTimeKind.Utc), Formats = l.Formats };
        var r = new LayoutEngine(l, new FixedMeasurer(), run).Paginate();
        var text = string.Join("\n", r.AllText);
        Assert.Contains("P=2026-03-10 T=02:05:09 PM", text);
        Assert.Contains("C=2020-01-05", text);
        Assert.Contains("D=2026-03-09", text);
        Assert.False(SafeFormat.IsValid("{0}"));                  // unsafe custom formats are rejected
        Assert.Contains(LayoutValidator.Errors(new ReportLayout { Bands = [new LayoutBand { Elements = [new LayoutElement { Kind = ElementKind.Field, Format = "yyyy\"<script>\"" }] }] }), e => e.Contains("غير مسموح"));
    }

    [Fact]
    public void R09_Rtl_and_ltr_text_and_bundled_arabic_fonts_render()
    {
        var (sys, admin, t, _) = Seed(5);
        var l = Simple(t);
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t) });
        Assert.All(r.Pages[0].Texts.Where(x => x.Text.StartsWith("عميل", StringComparison.Ordinal)), x => Assert.True(x.Style.Rtl));
        Assert.Contains("Noto Naskh Arabic", r.Pages[0].Texts.First().Style.Families);
        l.Formats.Direction = TextDirection.LeftToRight;
        r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t) });
        Assert.All(r.Pages[0].Texts.Where(x => x.Text.StartsWith("عميل", StringComparison.Ordinal)), x => Assert.False(x.Style.Rtl));
        var pdf = PageRenderer.Pdf(r);                              // throws if a glyph is missing (QuestPDF glyph check)
        Assert.True(pdf.Length > 1000);
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Fonts", "NotoNaskhArabic-Regular.ttf")));
    }

    [Fact]
    public void R10_Group_header_footer_subtotals_and_keep_together_signatures_on_last_page()
    {
        var (sys, admin, t, _) = Seed(70);
        var l = ReportTemplates.Build("official", t, "رسمي");
        l.Data.Groups = [new GroupLevel { Path = "Status" }];
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t) });
        var all = r.AllText.ToList();
        Assert.Contains(all, x => x.Contains("نشط", StringComparison.Ordinal));
        Assert.Contains(all, x => x.Contains("موقوف", StringComparison.Ordinal));
        // signatures (report footer, keep-together) appear once, on the last page only
        var sigPages = r.Pages.Where(p => p.Texts.Any(x => x.Text == "المعتمِد")).Select(p => p.Index).ToList();
        Assert.Single(sigPages);
        Assert.Equal(r.Pages.Count - 1, sigPages[0]);
        Assert.Contains(all, x => x.Contains("ليست توقيعاً إلكترونياً", StringComparison.Ordinal));
        // a group header is never the last block of a page (it stays with its first record)
        foreach (var p in r.Pages.Take(r.Pages.Count - 1))
        {
            var lastBody = p.Texts.Where(x => x.Y >= p.BodyTop && x.Y + x.H <= p.BodyBottom + 0.5f).OrderBy(x => x.Y).LastOrDefault();
            Assert.False(lastBody is not null && (lastBody.Text is "نشط" or "موقوف") && lastBody.Style.Bold, $"orphan group header on page {p.Index + 1}");
        }
    }

    // ------------------------------------------------------------------ elements, images, watermark

    [Fact]
    public void R11_Images_logo_watermark_barcode_qr_chart_and_shapes_produce_primitives()
    {
        var (sys, admin, t, _) = Seed(8);
        var lib = Lib(sys);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFklEQVR4nGP8z8Dwn4GBgYGJAQoAAP//AwEBAK8d0kUAAAAASUVORK5CYII=");
        var id = lib.AddResource(admin, png, "logo.png");
        Assert.Equal(id, lib.AddResource(admin, png, "again.png"));        // content-addressed, de-duplicated
        Assert.Throws<HudHudException>(() => lib.AddResource(admin, Encoding.UTF8.GetBytes("<svg onload=alert(1)>"), "x.svg"));
        Assert.Throws<HudHudException>(() => lib.AddResource(admin, [0x89, (byte)'P', (byte)'N', (byte)'G', .. new byte[ResourceStore.MaxBytes]], "big.png"));
        var l = new ReportLayout { Title = "عناصر" };
        l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, HeightMm = 120, Elements =
        [
            new LayoutElement { Kind = ElementKind.Image, Resource = id, X = 0, Y = 0, W = 20, H = 20, Style = new ElementStyle { Opacity = 0.5 } },
            new LayoutElement { Kind = ElementKind.Barcode, Text = "HH-{param:ref}-2026", X = 25, Y = 0, W = 50, H = 12 },
            new LayoutElement { Kind = ElementKind.QrCode, Text = "{report.name}", X = 80, Y = 0, W = 20, H = 20 },
            new LayoutElement { Kind = ElementKind.Rectangle, X = 0, Y = 25, W = 30, H = 10, Style = new ElementStyle { Border = BorderStyle.Dashed, Background = "#EEEEEE", Radius = 2 } },
            new LayoutElement { Kind = ElementKind.Line, X = 0, Y = 40, W = 100, H = 0 },
            new LayoutElement { Kind = ElementKind.Checkbox, Text = "تمت المراجعة", X = 0, Y = 45, W = 50, H = 6 },
            new LayoutElement { Kind = ElementKind.Chart, X = 0, Y = 55, W = 120, H = 60, Chart = new ChartSpec { Kind = ChartKind.Pie, Category = "Status" } },
        ]});
        l.Watermarks.Add(new WatermarkDef { Text = "مسودة" });
        l.Data.TableId = t.Id;
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t), Parameters = new(StringComparer.OrdinalIgnoreCase) { ["ref"] = "A17" } });
        var items = r.Pages[0].Items;
        Assert.Contains(items, p => p is ImagePrim);
        Console.WriteLine("[R11] " + string.Join(", ", items.GroupBy(p => p.GetType().Name).Select(g => $"{g.Key}={g.Count()}")));
        Assert.True(items.OfType<SvgPrim>().Count() >= 3);        // barcode, QR, chart
        Assert.Contains(items, p => p is BoxPrim { Dash: BorderStyle.Dashed });
        Assert.Contains(items, p => p is LinePrim);
        Assert.Contains(r.Pages[0].Texts, x => x.Text == "مسودة" && x.Rotation != 0);
        Assert.True(PageRenderer.Pdf(r).Length > 1000);
        Assert.Equal(8, r.RowCount);                                // counted even without a detail band (chart pre-pass)
        // page/aggregate tokens cannot be encoded into a code drawn before pagination: warned, never silently wrong
        l.Bands[0].Elements[1].Text = "HH-{pages}";
        r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t) });
        Assert.Contains(r.Warnings, w => w.Message.Contains("الباركود", StringComparison.Ordinal));
        // a watermark that implies approval is flagged
        l.Watermarks[0].Text = "معتمد";
        Assert.Contains(LayoutValidator.Warnings(l, t), w => w.Message.Contains("توحي بالاعتماد"));
    }

    [Fact]
    public void R12_Overflow_out_of_area_and_overlap_are_reported_not_hidden()
    {
        var (_, _, t, _) = Seed(0);
        var l = new ReportLayout();
        l.Bands.Add(new LayoutBand { Kind = BandKind.ReportHeader, HeightMm = 20, Elements =
        [
            new LayoutElement { Name = "طويل", Kind = ElementKind.Text, W = 20, H = 5, Text = string.Join(" ", Enumerable.Repeat("نص طويل جداً", 40)), Style = new ElementStyle { Wrap = true } },
            new LayoutElement { Name = "خارج", Kind = ElementKind.Text, X = 180, W = 60, H = 5, Text = "خارج الحدود" },
            new LayoutElement { Name = "متداخل", Kind = ElementKind.Text, X = 5, Y = 1, W = 20, H = 5, Text = "تداخل" },
        ]});
        var warnings = LayoutValidator.Warnings(l, t);
        Assert.Contains(warnings, w => w.Kind == WarningKind.OutOfArea);
        Assert.Contains(warnings, w => w.Kind == WarningKind.Overlap);
        var r = new LayoutEngine(l, new FixedMeasurer(), new RunContext()).Paginate();
        var big = r.Pages[0].Texts.First(x => x.Text.StartsWith("نص طويل", StringComparison.Ordinal));
        Assert.True(big.Overflow);
        Assert.Contains(r.Warnings, w => w.Kind == WarningKind.Overflow);
    }

    // ------------------------------------------------------------------ outputs

    [Fact]
    public void R13_Preview_equals_output_pdf_and_raster_have_the_same_pages_as_the_layout()
    {
        var (sys, admin, t, _) = Seed(120);
        var gen = Gen(sys);
        var d = Doc(Simple(t), t);
        var preview = gen.Layout(admin, new GenerateRequest { Design = d, Purpose = OutputPurpose.Preview });
        var print = gen.Layout(admin, new GenerateRequest { Design = d, Purpose = OutputPurpose.Print });
        Assert.Equal(preview.Pages.Count, print.Pages.Count);
        for (var i = 0; i < preview.Pages.Count; i++)
        {
            var a = preview.Pages[i].Items.Select(p => $"{p.GetType().Name}|{p.X:F1}|{p.Y:F1}|{p.W:F1}|{p.H:F1}").ToList();
            var b = print.Pages[i].Items.Select(p => $"{p.GetType().Name}|{p.X:F1}|{p.Y:F1}|{p.W:F1}|{p.H:F1}").ToList();
            Assert.Equal(a, b);
        }
        Assert.Equal(preview.Pages.Count, PdfPages(PageRenderer.Pdf(preview)));
        var images = PageRenderer.Images(preview, Enumerable.Range(0, preview.Pages.Count), 48).ToList();
        Assert.Equal(preview.Pages.Count, images.Count);
        Assert.All(images, png => Assert.Equal(0x89, png[0]));
    }

    [Fact]
    public void R14_Pdf_export_writes_atomically_with_custom_file_name()
    {
        var (sys, admin, t, _) = Seed(10);
        var d = Doc(Simple(t), t, "أرصدة/العملاء");
        var name = ReportGenerator.FileName("{name}_{user}", d, "admin", "pdf");
        Assert.Equal("أرصدة_العملاء_admin.pdf", name);
        var path = Gen(sys).Export(admin, new GenerateRequest { Design = d, Purpose = OutputPurpose.Pdf }, Path.Combine(_env.Root, "out", name));
        Assert.True(File.Exists(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.part.*"));
        Assert.Equal("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(path), 0, 4));
    }

    [Fact]
    public void R15_Xlsx_export_keeps_data_types_headers_totals_and_page_setup()
    {
        var (sys, admin, t, _) = Seed(25);
        var l = Simple(t);
        l.Page.Orientation = PageOrientation.Landscape;
        var path = Gen(sys).Export(admin, new GenerateRequest { Design = Doc(l, t), Purpose = OutputPurpose.Xlsx }, Path.Combine(_env.Root, "r.xlsx"));
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheets.First();
        Assert.True(ws.RightToLeft);
        var header = ws.CellsUsed().First(c => c.GetString() == "الرصيد");
        var col = header.Address.ColumnNumber;
        var values = Enumerable.Range(header.Address.RowNumber + 1, 25).Select(r => ws.Cell(r, col)).ToList();
        Assert.All(values, v => Assert.Equal(XLDataType.Number, v.DataType));
        Assert.Equal(Enumerable.Range(1, 25).Select(i => i * 10.0), values.Select(v => v.GetDouble()).OrderBy(v => v));
        Assert.Contains(ws.CellsUsed(), c => c.GetString() == "الإجمالي");
        Assert.Contains(ws.CellsUsed(), c => c.DataType == XLDataType.Number && Math.Abs(c.GetDouble() - 3250) < 0.001);
        Assert.Equal(XLPageOrientation.Landscape, ws.PageSetup.PageOrientation);
        Assert.DoesNotContain(ws.CellsUsed(), c => c.GetString().StartsWith("PIN", StringComparison.Ordinal));   // secret field never exported
    }

    [Theory]
    [InlineData("utf-8-bom", ',')]
    [InlineData("utf-8", ';')]
    [InlineData("utf-16", '\t')]
    [InlineData("windows-1256", '|')]
    public void R16_Csv_export_uses_explicit_encoding_and_delimiter_and_neutralises_formulas(string encoding, char delimiter)
    {
        var (sys, admin, t, _) = Seed(3);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "=HYPERLINK(\"http://x\")", ["Balance"] = 5m });
        var o = new CsvOptions { Encoding = encoding, Delimiter = delimiter };
        var path = Gen(sys).Export(admin, new GenerateRequest { Design = Doc(Simple(t), t), Purpose = OutputPurpose.Csv }, Path.Combine(_env.Root, "r.csv"), o);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(encoding == "utf-8-bom", bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        var text = o.Resolve().GetString(bytes).TrimStart('\uFEFF');
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length > 1 ? text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries) : text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length);                              // header + 4 rows, data only (no totals/titles)
        Assert.Contains(delimiter.ToString(), lines[0]);
        Assert.Contains("الرصيد", lines[0]);
        Assert.Contains(lines, x => x.Contains("'=HYPERLINK", StringComparison.Ordinal));
        Assert.DoesNotContain("PIN0001", text);
        Assert.Throws<HudHudException>(() => Gen(sys).Export(admin, new GenerateRequest { Design = Doc(Simple(t), t), Purpose = OutputPurpose.Csv }, Path.Combine(_env.Root, "bad.csv"), new CsvOptions { Delimiter = 'x' }));
        Assert.False(File.Exists(Path.Combine(_env.Root, "bad.csv")));
        Assert.False(File.Exists(Path.Combine(_env.Root, "bad.part.csv")));
    }

    [Fact]
    public void R17_Export_errors_leave_no_partial_files_and_cancellation_stops_generation()
    {
        var (sys, admin, t, _) = Seed(30);
        var gen = Gen(sys);
        var d = Doc(Simple(t), t);
        var blocker = Path.Combine(_env.Root, "file-not-dir");
        File.WriteAllText(blocker, "x");
        Assert.ThrowsAny<IOException>(() => gen.Export(admin, new GenerateRequest { Design = d, Purpose = OutputPurpose.Pdf }, Path.Combine(blocker, "r.pdf")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => gen.Layout(admin, new GenerateRequest { Design = d }, cts.Token));
        var target = Path.Combine(_env.Root, "c.xlsx");
        Assert.ThrowsAny<OperationCanceledException>(() => gen.Export(admin, new GenerateRequest { Design = d, Purpose = OutputPurpose.Xlsx }, target, ct: cts.Token));
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(Path.Combine(_env.Root, "c.part.xlsx")));
    }

    // ------------------------------------------------------------------ legacy, import/export, templates

    [Fact]
    public void R18_Legacy_report_is_backed_up_before_conversion_and_stays_untouched()
    {
        var (sys, admin, t, _) = Seed(6);
        var rep = new ReportDef { Name = "تقرير قديم", TableId = t.Id, Title = "قديم", Columns = [new ReportColumn { Path = "Name" }, new ReportColumn { Path = "Balance", Aggregate = AggregateKind.Sum }], GroupBy = "Status", Landscape = true };
        var design = sys.Context.CloneDesign();
        design.Reports.Add(rep);
        sys.Context.SaveDesign(design, admin);
        var before = HudHud360.Core.Common.Json.Serialize(sys.Context.Design.Reports.First(x => x.Id == rep.Id));
        var lib = Lib(sys);
        var migrated = lib.MigrateLegacy(admin, rep.Id);
        Assert.Equal(rep.Id, migrated.Layout.MigratedFrom);
        Assert.Equal(PageOrientation.Landscape, migrated.Layout.Page.Orientation);
        var backups = Directory.GetFiles(Path.Combine(sys.Context.Paths.Reports, "_layout-backup"), $"{rep.Id}_*.json");
        Assert.Single(backups);
        Assert.True(File.Exists(backups[0] + ".sha256"));
        Assert.Equal(before, HudHud360.Core.Common.Json.Serialize(sys.Context.Design.Reports.First(x => x.Id == rep.Id)));
        Assert.Equal(migrated.Id, lib.MigrateLegacy(admin, rep.Id).Id);                // idempotent
        // the classic engine still runs the old definition
        Assert.Equal(6, ReportDataBuilder.Build(sys, admin, rep).RowCount);
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = migrated });
        Assert.Equal(6, r.RowCount);
        Assert.Contains(r.AllText, x => x == "موقوف" || x.Contains("موقوف", StringComparison.Ordinal));
    }

    [Fact]
    public void R19_Design_package_round_trips_with_images_and_rejects_tampering()
    {
        var (sys, admin, t, _) = Seed(2);
        var lib = Lib(sys);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFklEQVR4nGP8z8Dwn4GBgYGJAQoAAP//AwEBAK8d0kUAAAAASUVORK5CYII=");
        var l = Simple(t);
        l.Bands[0].Elements.Add(new LayoutElement { Kind = ElementKind.Image, Resource = lib.AddResource(admin, png, "p.png"), W = 10, H = 10 });
        var d = lib.Save(admin, Doc(l, t, "للتصدير"));
        var file = lib.Export(admin, d.Id, Path.Combine(_env.Root, "d.hhreport"));
        var imported = lib.Import(admin, file, DesignScope.System);
        Assert.NotEqual(d.Id, imported.Id);
        Assert.Equal(d.Layout.Bands.Count, imported.Layout.Bands.Count);
        File.WriteAllText(file, File.ReadAllText(file).Replace("للتصدير", "معدّل", StringComparison.Ordinal));
        var ex = Assert.Throws<HudHudException>(() => lib.Import(admin, file, DesignScope.System));
        Assert.Equal(ErrorCategory.Integrity, ex.Category);
    }

    [Fact]
    public void R20_Admin_controls_template_visibility_and_saved_print_preferences_are_per_user_and_report()
    {
        var (sys, admin, t, _) = Seed(1);
        var lib = Lib(sys);
        lib.SetTemplateVisible(admin, "archive", false);
        Assert.Contains("archive", lib.HiddenTemplates());
        lib.SetTemplateVisible(admin, "archive", true);
        Assert.DoesNotContain("archive", lib.HiddenTemplates());
        var d = lib.Save(admin, Doc(Simple(t), t));
        lib.SavePrintPrefs(admin, d.Id, new PrintPreferences { PrinterName = "HP LaserJet", Copies = 3, Duplex = "TwoSidedLongEdge", Range = "2-4" });
        var p = lib.PrintPrefs(admin, d.Id);
        Assert.Equal(("HP LaserJet", 3, "2-4"), (p.PrinterName, p.Copies, p.Range));
        // a report without its own preferences starts from the user's last-used settings (print:*), not from another user's
        var fallback = lib.PrintPrefs(admin, "another");
        Assert.Equal(("HP LaserJet", 3), (fallback.PrinterName, fallback.Copies));
        lib.SetOrganization(admin, "الجهة المختبرة");
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(ReportTemplates.Build("official", t), t) });
        Assert.Contains(r.AllText, x => x == "الجهة المختبرة");
    }

    [Fact]
    public void R21_Conditional_rules_and_visibility_conditions_are_validated_and_applied()
    {
        var (sys, admin, t, _) = Seed(6);
        var l = Simple(t);
        var table = l.AllElements.First(e => e.Kind == ElementKind.Table).Table!;
        table.RowRules.Add(new ConditionalRule { Name = "موقوف", When = new ConditionNode { Kind = ConditionKind.Expression, Expression = "[Status] = \"موقوف\"" }, Color = "#C00000", Bold = true });
        Assert.Empty(LayoutValidator.Errors(l));
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(l, t) });
        var stopped = r.Pages[0].Texts.First(x => x.Text == "عميل 0003");
        Assert.True(stopped.Style.Bold);
        Assert.StartsWith("#C00000", stopped.Style.Color, StringComparison.OrdinalIgnoreCase);
        Assert.False(r.Pages[0].Texts.First(x => x.Text == "عميل 0001").Style.Bold);
        table.RowRules[0].When = new ConditionNode { Kind = ConditionKind.Expression, Expression = "System.IO.File.Delete(\"x\"" };
        Assert.NotEmpty(LayoutValidator.Errors(l));
        Assert.Throws<HudHudException>(() => Lib(sys).Save(admin, Doc(l, t)));
    }

    [Fact]
    public void R22_Big_data_streams_with_progress_within_a_time_budget()
    {
        var (sys, admin, t, _) = Seed(3000);
        var progress = new List<ReportProgress>();
        var sw = global::System.Diagnostics.Stopwatch.StartNew();
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(Simple(t), t) }, progress: progress.Add);
        var layoutMs = sw.ElapsedMilliseconds;
        Assert.Equal(3000, r.RowCount);
        Assert.True(r.Pages.Count > 50);
        Assert.Contains(progress, p => p.Rows >= 1000);              // batches of 1000 are reported while reading
        Assert.Equal($"صفحة {r.Pages.Count} من {r.Pages.Count}", LabelOn(r.Pages[^1]));
        sw.Restart();
        using var ms = new MemoryStream();
        PageRenderer.Pdf(r, ms);
        var pdfMs = sw.ElapsedMilliseconds;
        Console.WriteLine($"[R22] 3000 rows → {r.Pages.Count} pages; layout {layoutMs} ms; pdf {pdfMs} ms; {ms.Length / 1024} KB");
        Assert.True(layoutMs < 60_000 && pdfMs < 60_000);
    }

    [Fact]
    public void R23_Print_ranges_are_validated_and_print_rasters_match_the_selected_pages()
    {
        Assert.Equal([0, 1, 2, 4], PageRange.Parse("1-3, 5", 10));
        Assert.Equal([7, 8, 9], PageRange.Parse("8-", 10));
        Assert.Equal([3], PageRange.Parse("current", 10, 3));
        Assert.Equal(10, PageRange.Parse("الكل", 10).Count);
        Assert.Equal([1, 0], PageRange.Parse("2،1، 2", 10));
        Assert.Throws<HudHudException>(() => PageRange.Parse("0-2", 10));
        Assert.Throws<HudHudException>(() => PageRange.Parse("5-3", 10));
        Assert.Throws<HudHudException>(() => PageRange.Parse("11", 10));
        Assert.Throws<HudHudException>(() => PageRange.Parse("a-b", 10));
        var (sys, admin, t, _) = Seed(100);
        var r = Gen(sys).Layout(admin, new GenerateRequest { Design = Doc(Simple(t), t), Purpose = OutputPurpose.Print });
        Assert.True(r.Pages.Count >= 3);
        var folder = Path.Combine(_env.Root, "spool");
        var pages = PageRange.Parse("1,3", r.Pages.Count);
        var steps = new List<int>();
        var files = PrintRaster.RenderToFiles(r, pages, 96, folder, CancellationToken.None, (i, _) => steps.Add(i));
        Assert.Equal(2, files.Count);
        Assert.Equal([1, 2], steps);
        Assert.All(files, f => Assert.Equal(0x89, File.ReadAllBytes(f)[0]));
        var head = File.ReadAllBytes(files[0]);
        var width = (head[16] << 24) | (head[17] << 16) | (head[18] << 8) | head[19];   // PNG IHDR width
        Assert.InRange(width, (int)(r.Pages[0].WidthPt * 96 / 72) - 2, (int)(r.Pages[0].WidthPt * 96 / 72) + 2);
        PrintRaster.Cleanup(folder);
        Assert.False(Directory.Exists(folder));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PrintRaster.RenderToFiles(r, pages, 96, folder, cts.Token));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void R24_Pdf_of_selected_pages_comes_from_the_same_layout_and_designer_reset_clears_history()
    {
        var (sys, admin, t, _) = Seed(100);
        var doc = Lib(sys).Save(admin, Doc(Simple(t), t));
        var gen = Gen(sys);
        var r = gen.Layout(admin, new GenerateRequest { Design = doc, Purpose = OutputPurpose.Pdf });
        Assert.True(r.Pages.Count >= 3);
        var all = gen.ExportPdf(admin, doc, r, Path.Combine(_env.Root, "pdf", "all.pdf"));
        var two = gen.ExportPdf(admin, doc, r, Path.Combine(_env.Root, "pdf", "two.pdf"), [0, 2]);
        static int PageCount(string f) => Regex.Matches(Encoding.Latin1.GetString(File.ReadAllBytes(f)), @"/Type\s*/Page(?![s\w])").Count;
        Assert.Equal("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(all), 0, 4));
        Assert.Equal(r.Pages.Count, PageCount(all));
        Assert.Equal(2, PageCount(two));
        Assert.Empty(Directory.GetFiles(Path.Combine(_env.Root, "pdf"), "*.part.*"));

        var ds = new DesignSession(doc);
        var band = ds.Layout.Bands[0].Id;
        ds.Add(band, ElementKind.Text, 5, 2);
        Assert.True(ds.CanUndo && ds.Dirty);
        var changed = 0;
        ds.Changed += () => changed++;
        ds.Reset(Lib(sys).Get(admin, doc.Id)!);
        Assert.False(ds.CanUndo || ds.CanRedo || ds.Dirty);
        Assert.Equal(1, changed);
    }
}
