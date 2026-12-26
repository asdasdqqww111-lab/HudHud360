using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Engines;
using HudHud360.Engines.Design;
using HudHud360.Engines.Platform;
using HudHud360.Office.Documents;
using HudHud360.Office.Formulas;
using HudHud360.Office.Sheets;
using HudHud360.Reporting;
using HudHud360.Security;

// ---------------------------------------------------------------------------------------------------------------------
// HudHud 360 engine benchmarks. Everything runs on real engines and a real temporary data root; nothing is simulated.
// Each measurement is the median of N repetitions (first, cold run reported separately where relevant).
// UI-only scenarios (WPF startup, drag-drop) cannot be measured here and are reported as "Not Run".
// ---------------------------------------------------------------------------------------------------------------------

if (args.Contains("--inventory")) { InventoryBench.Run(args); return; }
var scale = Arg("--scale", 1);
var outFile = ArgS("--out", "benchmark-results.md");
var reps = Arg("--reps", 3);
var root = Path.Combine(Path.GetTempPath(), "hh360bench", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var results = new List<(string Area, string Scenario, string Size, string Result)>();
var proc = Process.GetCurrentProcess();
long peakWs = 0;
void Sample() { proc.Refresh(); peakWs = Math.Max(peakWs, proc.WorkingSet64); }

void Add(string area, string scenario, string size, string result)
{
    Sample();
    results.Add((area, scenario, size, result));
    Console.WriteLine($"{area,-14} {scenario,-52} {size,-22} {result}");
}

static double Ms(Action a) { var sw = Stopwatch.StartNew(); a(); sw.Stop(); return sw.Elapsed.TotalMilliseconds; }
double Median(Func<double> run) { var l = Enumerable.Range(0, reps).Select(_ => run()).OrderBy(x => x).ToList(); return l[l.Count / 2]; }
static string F(double ms) => ms >= 1000 ? $"{ms / 1000:0.00} ث" : $"{ms:0.0} م.ث";
static string Mb(long b) => $"{b / 1024.0 / 1024:0.0} م.ب";

Console.WriteLine($"HudHud 360 benchmarks – scale {scale}, reps {reps}");
Console.WriteLine($"{RuntimeInformation.OSDescription} | {RuntimeInformation.ProcessArchitecture} | {Environment.ProcessorCount} CPU | .NET {Environment.Version}");
try
{
    PasswordHasher.Iterations = PasswordHasher.DefaultIterations; // production cost (600k) – measured as part of login
    PdfRenderer.Initialize();

    // ---------------------------------------------------------------- platform
    PlatformService? platform = null;
    var tInit = Ms(() => platform = new PlatformService(new PlatformPaths(root), new KeyFileProtector(Path.Combine(root, "keys", "bench.key"))));
    Add("المنصة", "تهيئة المنصة (إنشاء Platform.db والترحيلات) – بارد", "", F(tInit));
    // 1.3: first-run setup of the platform administrator, then a measured platform sign-in (PBKDF2 at production cost)
    platform!.Security.SetupFirstAdmin("owner", "مالك المنصة", "Admin@12345");
    HudHud360.Engines.Security.PlatformSession ps = null!;
    var tLogin = Ms(() => ps = platform!.Security.Login("owner", "Admin@12345"));
    Add("الأمان", "تسجيل دخول المنصة (PBKDF2-SHA256 ‏310,000 تكرار)", "", F(tLogin));
    platform.Security.Reauthenticate(ps, "Admin@12345");   // restore (sensitive) is measured below
    SystemInfo info = null!;
    var tCreate = Ms(() => info = platform!.CreateSystem(ps, new NewSystemRequest { Name = "قياس الأداء" }));
    Add("المنصة", "إنشاء نظام جديد فارغ", "", F(tCreate));

    SystemServices Open() { SystemServices? s = null; s = platform!.Open(ps, info.SystemId, new ExportService(() => s!)); return s; }
    var tOpenCold = Ms(() => Open().Dispose());
    var tOpen = Median(() => Ms(() => Open().Dispose()));
    Add("المنصة", "فتح نظام (أول مرة / الوسيط)", "", $"{F(tOpenCold)} / {F(tOpen)}");

    var sys = Open();
    UserSession admin = null!;
    var tIssue = Ms(() => admin = platform!.Security.IssueSystemSession(ps, sys));
    Add("الأمان", "فتح جلسة داخل النظام (تحقق التخصيص والأدوار)", "", F(tIssue));

    // ---------------------------------------------------------------- schema + data
    var d = sys.Context.CloneDesign();
    var cust = DesignOps.AddTable(d, "العملاء", "Customers");
    DesignOps.AddField(d, cust, "الهاتف", FieldType.Phone, name: "Phone");
    DesignOps.AddField(d, cust, "المدينة", FieldType.SingleChoice, name: "City", choices: ["صنعاء", "عدن", "تعز", "الحديدة", "إب"]);
    DesignOps.Scaffold(d, cust);
    var ord = DesignOps.AddTable(d, "الطلبات", "Orders");
    DesignOps.AddField(d, ord, "المبلغ", FieldType.Money, name: "Amount");
    DesignOps.AddField(d, ord, "التاريخ", FieldType.Date, name: "OrderDate");
    var rel = DesignOps.AddField(d, ord, "العميل", FieldType.Relation, name: "Customer");
    rel.Settings.RelationTableId = cust.Id;
    DesignOps.Scaffold(d, ord);
    var tSchema = Ms(() => sys.Context.SaveDesign(d, admin));
    Add("التصميم", "حفظ تصميم وتطبيق ترحيل (جدولان + حقول)", "", F(tSchema));
    cust = sys.Context.Design.Table("Customers")!; ord = sys.Context.Design.Table("Orders")!;

    var nCust = 500 * scale; var nOrd = 5000 * scale;
    var rnd = new Random(42);
    var cities = new[] { "صنعاء", "عدن", "تعز", "الحديدة", "إب" };
    var custIds = new List<long>(nCust);
    var tCust = Ms(() =>
    {
        for (var i = 0; i < nCust; i++)
            custIds.Add(sys.Records.Save(admin, cust, null, new Dictionary<string, object?> { ["Name"] = $"عميل {i:D5}", ["Phone"] = $"77{rnd.Next(1000000, 9999999)}", ["City"] = cities[i % 5] }).Id);
    });
    Add("البيانات", "إضافة سجلات عبر طبقة الخدمة (تحقق+قواعد+تدقيق)", $"{nCust:N0} عميل", $"{F(tCust)}  ({nCust / (tCust / 1000):N0} سجل/ث)");
    var tOrd = Ms(() =>
    {
        for (var i = 0; i < nOrd; i++)
            sys.Records.Save(admin, ord, null, new Dictionary<string, object?> { ["Name"] = $"طلب {i:D6}", ["Amount"] = Math.Round(rnd.NextDouble() * 1000, 2), ["OrderDate"] = new DateTime(2026, 1, 1).AddDays(i % 330).ToString("yyyy-MM-dd"), ["Customer"] = custIds[rnd.Next(custIds.Count)] });
    });
    Add("البيانات", "إضافة سجلات مع علاقة", $"{nOrd:N0} طلب", $"{F(tOrd)}  ({nOrd / (tOrd / 1000):N0} سجل/ث)");

    var tPage = Median(() => Ms(() => sys.Records.List(admin, new HudHud360.Data.Records.RecordQuery { Table = ord, Limit = 50, IncludeLookups = true })));
    Add("البيانات", "عرض صفحة 50 سجلاً مع أسماء العلاقات", $"من {nOrd:N0}", F(tPage));
    var tSearch = Median(() => Ms(() => sys.Records.List(admin, new HudHud360.Data.Records.RecordQuery { Table = ord, Limit = 50, SearchText = "طلب 0012" })));
    Add("البحث", "بحث نصي في جدول (LIKE على كل الحقول)", $"{nOrd:N0} سجل", F(tSearch));
    var tFilter = Median(() => Ms(() => sys.Records.List(admin, new HudHud360.Data.Records.RecordQuery { Table = ord, Limit = 50, Filter = ConditionNode.Compare("Amount", CompareOp.GreaterThan, "900") })));
    Add("البحث", "تصفية رقمية (المبلغ > 900)", $"{nOrd:N0} سجل", F(tFilter));
    var tGlobal = Median(() => Ms(() => sys.Search.Global(admin, "عميل 0042")));
    Add("البحث", "بحث شامل عبر كل الجداول", $"{nCust + nOrd:N0} سجل", F(tGlobal));
    var oneId = custIds[custIds.Count / 2];
    var tUpdate = Median(() => Ms(() => sys.Records.Save(admin, cust, oneId, new Dictionary<string, object?> { ["Phone"] = $"77{rnd.Next(1000000, 9999999)}" })));
    Add("البيانات", "تعديل سجل واحد (مع تدقيق)", "", F(tUpdate));

    var q = new QueryDef
    {
        TableId = ord.Id,
        Joins = [new QueryJoin { Alias = "c", TableId = cust.Id, RelationFieldId = rel.Id, Kind = JoinKind.Inner }],
        Columns = [new QueryColumn { Alias = "c", Field = "City" }, new QueryColumn { Field = "Amount", Aggregate = QueryAggregate.Sum }, new QueryColumn { Field = "id", Aggregate = QueryAggregate.Count }]
    };
    var tJoin = Median(() => Ms(() => sys.Queries.Run(admin, q)));
    Add("الاستعلامات", "استعلام ربط + تجميع (مبيعات حسب المدينة)", $"{nOrd:N0}×{nCust:N0}", F(tJoin));

    // ---------------------------------------------------------------- reports
    var exp = new ExportService(() => sys);
    var outDir = Path.Combine(root, "out"); Directory.CreateDirectory(outDir);
    foreach (var fmt in new[] { "csv", "xlsx", "pdf" })
    {
        var path = Path.Combine(outDir, "orders." + fmt);
        var t = Median(() => Ms(() => exp.ExportTable(admin, ord, fmt, path)));
        Add("التقارير", $"تصدير جدول كامل {fmt.ToUpperInvariant()}", $"{nOrd:N0} صف", $"{F(t)}  ({Mb(new FileInfo(path).Length)})");
    }

    // ---------------------------------------------------------------- spreadsheet engine
    var rows = 10_000 * scale;
    Workbook wb = null!;
    var tBuild = Ms(() =>
    {
        wb = new Workbook();
        var sh = wb.Sheets[0];
        for (var r = 0; r < rows; r++)
        {
            wb.SetNoRecalc(sh, new CellRef(r, 0), (r + 1).ToString(CultureInfo.InvariantCulture));
            wb.SetNoRecalc(sh, new CellRef(r, 1), (rnd.NextDouble() * 100).ToString("0.00", CultureInfo.InvariantCulture));
            wb.SetNoRecalc(sh, new CellRef(r, 2), $"=A{r + 1}*B{r + 1}");
            wb.SetNoRecalc(sh, new CellRef(r, 3), r == 0 ? "=C1" : $"=D{r}+C{r + 1}"); // running total: a 10k-deep dependency chain
            wb.SetNoRecalc(sh, new CellRef(r, 4), $"=IF(C{r + 1}>5000,\"كبير\",\"صغير\")");
        }
        wb.SetNoRecalc(sh, new CellRef(0, 6), $"=SUM(C1:C{rows})");
        wb.SetNoRecalc(sh, new CellRef(1, 6), $"=COUNTIF(E1:E{rows},\"كبير\")");
        wb.SetNoRecalc(sh, new CellRef(2, 6), $"=VLOOKUP({rows / 2},A1:C{rows},3,FALSE)");
        wb.RecalculateAll();
    });
    var cells = rows * 5 + 3; var formulas = rows * 3 + 3;
    Add("الجداول", "بناء ورقة وحساب كامل (سلسلة تبعية بعمق الصفوف)", $"{cells:N0} خلية/{formulas:N0} صيغة", F(tBuild));
    var tRecalcAll = Median(() => Ms(() => wb.RecalculateAll()));
    Add("الجداول", "إعادة حساب كاملة", $"{formulas:N0} صيغة", F(tRecalcAll));
    var sheet = wb.Sheets[0];
    var tEditTop = Median(() => Ms(() => wb.Set(sheet, new CellRef(0, 1), (rnd.NextDouble() * 100).ToString("0.00", CultureInfo.InvariantCulture))));
    Add("الجداول", "تعديل خلية في أعلى السلسلة (يعيد حساب التابعين)", $"{wb.LastRecalcCount:N0} خلية تابعة", F(tEditTop));
    var tEditBottom = Median(() => Ms(() => wb.Set(sheet, new CellRef(rows - 1, 1), "1")));
    Add("الجداول", "تعديل خلية في أسفل السلسلة (حساب تزايدي)", $"{wb.LastRecalcCount:N0} خلية تابعة", F(tEditBottom));
    string json = "";
    var tJson = Median(() => Ms(() => json = WorkbookIO.ToJson(wb)));
    var tJsonLoad = Median(() => Ms(() => WorkbookIO.FromJson(json)));
    Add("الجداول", "حفظ/فتح بالصيغة الأصلية JSON", $"{Mb(Encoding.UTF8.GetByteCount(json))}", $"{F(tJson)} / {F(tJsonLoad)}");
    var xlsx = Path.Combine(outDir, "big.xlsx");
    var tXlsxOut = Ms(() => WorkbookIO.ExportXlsx(wb, xlsx));
    var tXlsxIn = Ms(() => WorkbookIO.ImportXlsx(xlsx));
    Add("الجداول", "تصدير/استيراد XLSX", $"{cells:N0} خلية ({Mb(new FileInfo(xlsx).Length)})", $"{F(tXlsxOut)} / {F(tXlsxIn)}");

    // ---------------------------------------------------------------- documents
    var paras = 5_000 * scale;
    var doc = new DocModel { Title = "مستند طويل" };
    for (var i = 0; i < paras; i++)
    {
        if (i % 50 == 0) doc.Blocks.Add(DocBlock.P($"الفصل {i / 50 + 1}", ParaStyle.Heading1));
        doc.Blocks.Add(new DocBlock { Runs = [new DocRun { Text = $"الفقرة {i + 1}: نص عربي تجريبي لقياس أداء محرك المستندات مع " }, new DocRun { Text = "تنسيق عريض", Bold = true }, new DocRun { Text = " ونص عادي بعده." }] });
        if (i % 200 == 0) doc.Blocks.Add(new DocBlock { Kind = BlockKind.Table, Rows = Enumerable.Range(0, 10).Select(r => Enumerable.Range(0, 4).Select(c => new List<DocBlock> { DocBlock.P($"{r},{c}") }).ToList()).ToList() });
    }
    var docx = Path.Combine(outDir, "long.docx");
    var tDocOut = Ms(() => doc.ExportDocx(docx));
    var tDocIn = Ms(() => DocModel.ImportDocx(docx));
    string djson = "";
    var tDocJson = Ms(() => djson = doc.ToJson());
    var tDocJsonIn = Ms(() => DocModel.FromJson(djson));
    Add("المستندات", "تصدير/استيراد DOCX", $"{doc.Blocks.Count:N0} كتلة ({doc.WordCount():N0} كلمة)", $"{F(tDocOut)} / {F(tDocIn)}");
    Add("المستندات", "حفظ/فتح بالصيغة الأصلية JSON", $"{Mb(Encoding.UTF8.GetByteCount(djson))}", $"{F(tDocJson)} / {F(tDocJsonIn)}");
    var tSaveDoc = Ms(() => sys.Office.SaveDocument(admin, null, "مستند طويل", doc));
    Add("المستندات", "حفظ مستند في مخزن النظام (ذري + تدقيق)", "", F(tSaveDoc));

    // ---------------------------------------------------------------- backup / restore
    sys.Dispose(); HudHud360.Data.Sqlite.SqliteDb.ReleaseAll();
    HudHud360.Data.Platform.BackupRecord bk = null!;
    var tBackup = Ms(() => bk = platform!.Backup(ps, info.SystemId));
    Add("النسخ", "نسخة احتياطية كاملة (قاعدة+مرفقات+مستندات، تحقق SHA-256)", $"{nCust + nOrd:N0} سجل", $"{F(tBackup)}  ({Mb(new FileInfo(bk.Path).Length)})");
    var tVerify = Ms(() => platform!.VerifyBackup(ps, bk.Path));
    Add("النسخ", "التحقق من سلامة نسخة", "", F(tVerify));
    var tRestore = Ms(() => platform!.Restore(ps, info.SystemId, bk.Path));
    Add("النسخ", "استعادة (مع نسخة أمان قبلها)", "", F(tRestore));
    var check = Open();
    var count = check.Records.Count(platform!.Security.IssueSystemSession(ps, check), check.Context.Design.Table("Orders")!);
    check.Dispose(); HudHud360.Data.Sqlite.SqliteDb.ReleaseAll();
    Add("النسخ", "التحقق بعد الاستعادة (عدد الطلبات)", "", count == nOrd ? $"✔ {count:N0}" : $"✘ {count:N0} ≠ {nOrd:N0}");

    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    proc.Refresh();
    Add("الذاكرة", "ذروة مجموعة العمل للعملية أثناء القياس", "", Mb(Math.Max(peakWs, proc.PeakWorkingSet64)));
    Add("الذاكرة", "الذاكرة المُدارة بعد GC في النهاية", "", Mb(GC.GetTotalMemory(true)));
    Add("الواجهة", "زمن بدء تطبيق WPF وفتح المدير", "", "Not Run (لا يوجد Windows)");
    Add("الواجهة", "السحب والإفلات في مصمم الشاشات", "", "Not Run (لا يوجد Windows)");
}
finally
{
    HudHud360.Data.Sqlite.SqliteDb.ReleaseAll();
    try { Directory.Delete(root, true); }
    catch (IOException ex) { Console.Error.WriteLine("تعذر حذف المجلد المؤقت: " + ex.Message); }
}

var md = new StringBuilder();
md.AppendLine($"# نتائج قياس الأداء – {DateTime.Now:yyyy-MM-dd HH:mm}");
md.AppendLine();
md.AppendLine($"- البيئة: {RuntimeInformation.OSDescription}، {RuntimeInformation.ProcessArchitecture}، {Environment.ProcessorCount} معالج، ‎.NET {Environment.Version}");
md.AppendLine($"- المقياس: {scale}، التكرارات: {reps} (القيمة = الوسيط)، الإعداد: {BuildConfig.Name}");
md.AppendLine($"- الأمر: `dotnet run -c Release --project tests/HudHud360.Benchmarks -- --scale {scale} --reps {reps}`");
md.AppendLine();
md.AppendLine("| المجال | السيناريو | الحجم | النتيجة |");
md.AppendLine("|---|---|---|---|");
foreach (var r in results) md.AppendLine($"| {r.Area} | {r.Scenario} | {r.Size} | {r.Result} |");
File.WriteAllText(outFile, md.ToString());
Console.WriteLine("\nكُتبت النتائج في " + Path.GetFullPath(outFile));

int Arg(string name, int def) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var v) && v > 0 ? v : def; }
string ArgS(string name, string def) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : def; }

static class BuildConfig
{
#if DEBUG
    public const string Name = "Debug (الأرقام غير ممثلة – استخدم -c Release)";
#else
    public const string Name = "Release";
#endif
}
