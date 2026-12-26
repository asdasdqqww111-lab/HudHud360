using HudHud360.Office.Documents;
using HudHud360.Office.Presentations;
using HudHud360.Office.Sheets;

// OfficeSmoke: generates one real file of each Office format through the production code paths
// (PowerPointService, DocModel DOCX export, Workbook XLSX export) so an external validator
// (tools/verification/verify_office_files.py, python-pptx/python-docx/openpyxl) can check them
// independently of HudHud360 code. Usage: OfficeSmoke <output-dir>
var dir = args.Length > 0 ? args[0] : "office-sample";
Directory.CreateDirectory(dir);
var exit = 0;
try
{
    var pptx = Path.Combine(dir, "sample.pptx");
    PowerPointService.Create(pptx, "تقرير التحقق", [
        new PowerPointService.SlideSpec("الملخص", ["سطر أول للتحقق", "سطر ثانٍ للتحقق"]),
        new PowerPointService.SlideSpec("البيانات الرقمية", ["القيمة الأولى", "القيمة الثانية"]),
    ]);
    Console.WriteLine($"PPTX {pptx} {new FileInfo(pptx).Length} bytes");

    var docx = Path.Combine(dir, "sample.docx");
    var doc = new DocModel { Title = "تقرير التحقق" };
    doc.Blocks.Add(DocBlock.P("تقرير التحقق", ParaStyle.Title));
    doc.Blocks.Add(DocBlock.P("عنوان رئيسي للتحقق", ParaStyle.Heading1));
    doc.Blocks.Add(DocBlock.P("فقرة تحقق مستقلة من محتوى المستند"));
    doc.ExportDocx(docx);
    Console.WriteLine($"DOCX {docx} {new FileInfo(docx).Length} bytes");

    var xlsx = Path.Combine(dir, "sample.xlsx");
    var wb = new Workbook();
    var sheet = wb.Sheets[0].Name; // the default sheet created by Workbook() («ورقة1»)
    wb.Set(sheet, "A1", "Name");
    wb.Set(sheet, "B1", "Balance");
    wb.Set(sheet, "A2", "Customer");
    wb.Set(sheet, "B2", "42");
    wb.Set(sheet, "A3", "Supplier");
    wb.Set(sheet, "B3", "7");
    WorkbookIO.ExportXlsx(wb, xlsx);
    Console.WriteLine($"XLSX {xlsx} {new FileInfo(xlsx).Length} bytes");
}
catch (Exception ex)
{
    Console.Error.WriteLine("OfficeSmoke FAILED: " + ex);
    exit = 1;
}
return exit;
