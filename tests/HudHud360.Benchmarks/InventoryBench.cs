using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Security;
using HudHud360.Engines;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Templates;
using HudHud360.Reporting;
using HudHud360.Security;
using S = HudHud360.Domain.Platform.InventorySchema;

/// <summary>
/// Warehouse template benchmark («هدهد — إدارة المخازن»): a real system created from the template in a temporary data root.
/// Master data and draft documents are bulk-inserted through the repository (seeding is not measured as a feature);
/// every measured operation goes through the real engine/services with an administrator session.
/// Usage: dotnet run -c Release --project tests/HudHud360.Benchmarks -- --inventory --items 10000 --docs 1000 --lines 100 --out docs/perf/inventory.md
/// </summary>
public static class InventoryBench
{
    private static int Arg(string[] a, string n, int d) { var i = Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? int.Parse(a[i + 1], CultureInfo.InvariantCulture) : d; }
    private static string ArgS(string[] a, string n, string d) { var i = Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? a[i + 1] : d; }
    private static double Ms(Action a) { var sw = Stopwatch.StartNew(); a(); return sw.Elapsed.TotalMilliseconds; }
    private static string F(double ms) => ms >= 1000 ? $"{ms / 1000:0.00} ث" : $"{ms:0.0} م.ث";

    public static void Run(string[] args)
    {
        int items = Arg(args, "--items", 10_000), docs = Arg(args, "--docs", 1_000), lines = Arg(args, "--lines", 100), reps = Arg(args, "--reps", 5);
        const int warehouses = 5;
        var label = ArgS(args, "--label", "");
        var outFile = ArgS(args, "--out", "inventory-benchmark.md");
        var root = Path.Combine(Path.GetTempPath(), "hh360invbench", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var rows = new List<(string Op, string Size, string Result)>();
        var proc = Process.GetCurrentProcess(); long peak = 0;
        void Add(string op, string size, string result) { proc.Refresh(); peak = Math.Max(peak, proc.WorkingSet64); rows.Add((op, size, result)); Console.WriteLine($"{op,-58} {size,-26} {result}"); }
        double Median(Func<double> f) { var l = Enumerable.Range(0, reps).Select(_ => f()).OrderBy(x => x).ToList(); return l[l.Count / 2]; }
        var rnd = new Random(42);
        Console.WriteLine($"Inventory benchmark {label} – items {items:N0}, docs {docs:N0} × {lines} lines, {warehouses} warehouses, reps {reps}");
        try
        {
            PasswordHasher.Iterations = 1000;   // login cost is measured in the main benchmark; irrelevant here
            PdfRenderer.Initialize();
            var platform = new PlatformService(new PlatformPaths(root), new KeyFileProtector(Path.Combine(root, "keys", "bench.key")));
            var ps = platform.Security.SetupFirstAdmin("owner", "مالك المنصة", "Admin@12345");
            platform.Security.Reauthenticate(ps, "Admin@12345");
            SystemInfo info = null!;
            var tCreate = Ms(() => info = platform.CreateSystem(ps, new NewSystemRequest { Name = "", TemplateId = WarehouseTemplate.Id, AdminUserName = "admin", AdminPassword = "Admin@12345" }));
            Add("إنشاء نظام من القالب (19 جدولاً، 32 علاقة، الأدوار)", "فارغ", F(tCreate));
            SystemServices sys = null!;
            sys = platform.Open(ps, info.SystemId, new ExportService(() => sys));
            var admin = platform.Security.IssueSystemSession(ps, sys);
            var inv = sys.Inventory;
            var D = sys.Context.Design;
            TableDef T(string n) => D.Table(n)!;
            var who = new UserRef(admin.User.Id, admin.UserName);
            sys.Records.Save(admin, T(S.Settings), null, new Dictionary<string, object?> { ["Name"] = "bench", ["AllowNegativeStock"] = true, ["QuantityDecimals"] = 3L, ["RequireApproval"] = false, ["EnableAlerts"] = true });

            // ---------------------------------------------------------------- seed (bulk, one transaction per table)
            var seed = Stopwatch.StartNew();
            long[] whIds = new long[warehouses]; long[] itemIds = new long[items]; long pcs, box;
            using (var c = sys.Context.Db.Open())
            using (var tx = c.BeginTransaction())
            {
                pcs = sys.Context.Repository.Insert(T(S.Units), new Dictionary<string, object?> { ["Code"] = "PCS", ["Name"] = "حبة", ["IsActive"] = 1L }, who, c, tx);
                box = sys.Context.Repository.Insert(T(S.Units), new Dictionary<string, object?> { ["Code"] = "BOX", ["Name"] = "كرتون", ["IsActive"] = 1L }, who, c, tx);
                var cat = sys.Context.Repository.Insert(T(S.Categories), new Dictionary<string, object?> { ["Code"] = "C1", ["Name"] = "عام", ["IsActive"] = 1L }, who, c, tx);
                for (var w = 0; w < warehouses; w++)
                    whIds[w] = sys.Context.Repository.Insert(T(S.Warehouses), new Dictionary<string, object?> { ["Code"] = $"W{w + 1}", ["Name"] = $"مخزن {w + 1}", ["IsActive"] = 1L }, who, c, tx);
                for (var i = 0; i < items; i++)
                {
                    itemIds[i] = sys.Context.Repository.Insert(T(S.Items), new Dictionary<string, object?> { ["Code"] = $"IT{i + 1:000000}", ["Name"] = $"صنف تجريبي {i + 1:000000}", ["ItemType"] = "مخزني", ["CategoryID"] = cat,
                        ["BaseUnitID"] = pcs, ["IsActive"] = 1L, ["ReorderLevel"] = i % 10 == 0 ? 5d : null }, who, c, tx);
                    sys.Context.Repository.Insert(T(S.ItemUnits), new Dictionary<string, object?> { ["ItemID"] = itemIds[i], ["UnitID"] = pcs, ["ConversionFactor"] = 1d, ["IsBaseUnit"] = 1L, ["IsActive"] = 1L }, who, c, tx);
                    sys.Context.Repository.Insert(T(S.ItemUnits), new Dictionary<string, object?> { ["ItemID"] = itemIds[i], ["UnitID"] = box, ["ConversionFactor"] = 12d, ["IsBaseUnit"] = 0L, ["IsActive"] = 1L }, who, c, tx);
                }
                tx.Commit();
            }
            var docIds = new List<long>(docs);
            using (var c = sys.Context.Db.Open())
            using (var tx = c.BeginTransaction())
            {
                for (var d = 0; d < docs; d++)
                {
                    var kind = d % 10 < 7 ? S.TypeIn : d % 10 < 9 ? S.TypeOut : S.TypeTransfer;
                    var date = new DateTime(2025, 1, 1).AddDays(d * 540.0 / Math.Max(1, docs)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    var w = rnd.Next(warehouses);
                    var doc = new Dictionary<string, object?> { ["DocumentNumber"] = $"B-{d + 1:000000}", ["DocumentType"] = kind, ["DocumentDate"] = date, ["Status"] = S.Draft, ["CreatedByName"] = "admin" };
                    if (kind == S.TypeTransfer) { doc["SourceWarehouseID"] = whIds[w]; doc["DestinationWarehouseID"] = whIds[(w + 1) % warehouses]; }
                    else doc["WarehouseID"] = whIds[w];
                    var id = sys.Context.Repository.Insert(T(S.Documents), doc, who, c, tx);
                    docIds.Add(id);
                    for (var l = 0; l < lines; l++)
                    {
                        var item = l == 0 ? itemIds[0] : itemIds[rnd.Next(items)];   // item #1 is "hot": one line in every document
                        var useBox = rnd.Next(4) == 0; var q = rnd.Next(1, 50);
                        sys.Context.Repository.Insert(T(S.DocumentLines), new Dictionary<string, object?> { ["DocumentID"] = id, ["LineNo"] = (long)(l + 1), ["ItemID"] = item, ["ItemType"] = "مخزني", ["UnitID"] = useBox ? box : pcs,
                            ["EnteredQuantity"] = (double)q, ["ConversionFactor"] = useBox ? 12d : 1d, ["BaseQuantity"] = (double)(useBox ? q * 12 : q) }, who, c, tx);
                    }
                }
                tx.Commit();
            }
            Add("تهيئة بيانات القياس (إدراج مباشر، غير مقيس كميزة)", $"{items:N0} صنف، {docs * lines:N0} بند", F(seed.Elapsed.TotalMilliseconds));

            // ---------------------------------------------------------------- posting (engine)
            var postTimes = new List<double>(); long movements = 0;
            var tAll = Ms(() =>
            {
                foreach (var id in docIds)
                {
                    var sw = Stopwatch.StartNew();
                    movements += inv.Post(admin, id).MovementIds.Count;
                    postTimes.Add(sw.Elapsed.TotalMilliseconds);
                }
            });
            postTimes.Sort();
            Add("ترحيل مستند واحد (الوسيط)", $"{lines} بنداً", F(postTimes[postTimes.Count / 2]));
            Add("ترحيل مستند واحد (المئين 95)", $"{lines} بنداً", F(postTimes[(int)(postTimes.Count * 0.95)]));
            Add("ترحيل كل المستندات (معدل)", $"{movements:N0} حركة", $"{movements / (tAll / 1000):N0} حركة/ث — {F(tAll)}");

            // ---------------------------------------------------------------- reads
            var hot = itemIds[0]; var w0 = whIds[0];
            Add("رصيد صنف في مخزن (من الحركات)", $"{movements:N0} حركة", F(Median(() => Ms(() => inv.Balance(itemIds[items / 2], w0)))));
            Add("رصيد الصنف الأكثر حركة في كل المخازن", $"{docs:N0} حركة للصنف", F(Median(() => Ms(() => inv.Balance(hot)))));
            Add("كرت الصنف الأكثر حركة (كامل)", $"{docs:N0}+ حركة", F(Median(() => Ms(() => inv.ItemCard(admin, hot)))));
            Add("كرت الصنف الأكثر حركة (آخر شهر)", $"{docs:N0}+ حركة", F(Median(() => Ms(() => inv.ItemCard(admin, hot, null, new DateTime(2026, 6, 1), new DateTime(2026, 6, 30))))));
            Add("إحصاءات اللوحة (كل الفترات)", $"{movements:N0} حركة", F(Median(() => Ms(() => inv.Stats(admin)))));
            Add("إحصاءات اللوحة (مخزن + فترة شهر)", $"{movements:N0} حركة", F(Median(() => Ms(() => inv.Stats(admin, new DateTime(2025, 6, 1), new DateTime(2025, 6, 30), w0)))));
            var mt = T(S.StockMovements);
            var kpiFilter = ConditionNode.Compare("MovementType", CompareOp.In, S.MoveIn);
            Add("مؤشر لوحة (تجميع المنصة: مجموع الوارد)", $"{movements:N0} حركة", F(Median(() => Ms(() => sys.Records.Aggregate(admin, mt, AggregateKind.Sum, mt.Field("BaseQuantity")!.Id, null, null, kpiFilter)))));
            Add("قائمة الأصناف (صفحة 50)", $"{items:N0} صنف", F(Median(() => Ms(() => sys.Records.List(admin, new RecordQuery { Table = T(S.Items), Limit = 50 })))));
            Add("بحث جزئي في الأصناف", $"{items:N0} صنف", F(Median(() => Ms(() => sys.Records.List(admin, new RecordQuery { Table = T(S.Items), Limit = 50, SearchText = "0042" })))));
            Add("قائمة الحركات (صفحة 50، أحدث أولاً)", $"{movements:N0} حركة", F(Median(() => Ms(() => sys.Records.List(admin, new RecordQuery { Table = mt, Limit = 50, Sort = [new SortSpec { Path = "id", Descending = true }] })))));
            Add("البحث الموحد", "كل الجداول", F(Median(() => Ms(() => sys.Search.Global(admin, "IT000042")))));
            Add("مقارنة الأرصدة بالحركات (إعادة احتساب بلا تطبيق)", $"{movements:N0} حركة", F(Median(() => Ms(() => inv.Rebuild(admin, false)))));
            Add("فحص سلامة المخزون الكامل", $"{movements:N0} حركة", F(Ms(() => inv.IntegrityCheck(admin))));

            // ---------------------------------------------------------------- count
            var cnt = sys.Records.Save(admin, T(S.StockCounts), null, new Dictionary<string, object?> { ["WarehouseID"] = w0, ["CountDate"] = "2026-07-01" }).Id;
            Add("تحميل الرصيد الدفتري لجرد مخزن", $"{items:N0} صنف نشط", F(Ms(() => inv.LoadCount(admin, cnt))));

            // ---------------------------------------------------------------- reports / export
            var exp = new ExportService(() => sys);
            var outDir = Path.Combine(root, "out"); Directory.CreateDirectory(outDir);
            var rpt = D.Reports.First(r => r.Name == "RptBalances");
            Add("تقرير الأرصدة الحالية PDF", $"{items * warehouses:N0} رصيد كحد أقصى", F(Ms(() => exp.ExportReport(admin, rpt.Id, "pdf", Path.Combine(outDir, "b.pdf")))));
            var rpt2 = D.Reports.First(r => r.Name == "RptInbound");
            Add("تقرير حركة الوارد XLSX", $"{movements:N0} حركة", F(Ms(() => exp.ExportReport(admin, rpt2.Id, "xlsx", Path.Combine(outDir, "in.xlsx")))));
            var card = inv.ItemCard(admin, hot);
            Add("تصدير كرت الصنف PDF", $"{card.Rows.Count:N0} سطراً", F(Ms(() => inv.ExportItemCard(admin, card, "pdf", Path.Combine(outDir, "card.pdf")))));

            // ---------------------------------------------------------------- resources
            GC.Collect(); GC.WaitForPendingFinalizers();
            Add("الذاكرة المُدارة بعد التشغيل", "", $"{GC.GetTotalMemory(true) / 1048576.0:0.0} م.ب");
            Add("ذروة ذاكرة العملية (Working Set)", "", $"{peak / 1048576.0:0.0} م.ب");
            Add("حجم قاعدة البيانات", "", $"{new FileInfo(sys.Context.Paths.Database).Length / 1048576.0:0.0} م.ب");
            Add("زمن المعالج الكلي للعملية", "", $"{proc.TotalProcessorTime.TotalSeconds:0.0} ث");
            sys.Dispose();
        }
        finally
        {
            HudHud360.Data.Sqlite.SqliteDb.ReleaseAll();
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        var sb = new StringBuilder();
        sb.AppendLine($"# قياس قالب المخازن {label}").AppendLine();
        sb.AppendLine($"- البيئة: {RuntimeInformation.OSDescription} | {RuntimeInformation.ProcessArchitecture} | {Environment.ProcessorCount} معالج | .NET {Environment.Version} | Release");
        sb.AppendLine($"- الحجم: {items:N0} صنف، {warehouses} مخازن، {docs:N0} مستند × {lines} بند. التكرار: الوسيط من {reps}.").AppendLine();
        sb.AppendLine("| العملية | الحجم | النتيجة |").AppendLine("|---|---|---|");
        foreach (var r in rows) sb.AppendLine($"| {r.Op} | {r.Size} | {r.Result} |");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        File.WriteAllText(outFile, sb.ToString());
        Console.WriteLine("-> " + outFile);
    }
}
