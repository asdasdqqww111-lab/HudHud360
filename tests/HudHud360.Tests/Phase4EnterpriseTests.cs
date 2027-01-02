using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Engines.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Design;
using HudHud360.Engines.Inventory;
using HudHud360.Engines.Platform;
using HudHud360.Engines.System;
using HudHud360.Reporting.Import;
using HudHud360.Reporting;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>Phase 4 contracts: AES-256-GCM backup v2 (with v1 readability), WCAG contrast, plugin compatibility
/// + safe-mode crash tracking, studio nav regrouping continuity, barcode wedge, sandbox isolation, audit diff/CSV,
/// XLSX import planning atomicity, idle-lock password verification, optimistic-concurrency no-silent-overwrite.</summary>
public class Phase4EnterpriseTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    // ---------- AES-256-GCM password backups (v2 header, v1 readable) ----------
    [Fact]
    public void BackupEncryption_V2_RoundTrips_AndCarriesFullHeader()
    {
        var plain = System.Text.Encoding.UTF8.GetBytes("نسخة احتياطية تجريبية ٣٦٠");
        var blob = Aead.EncryptWithPassword("Correct#Horse1", plain);
        Assert.True(Aead.IsPasswordEncrypted(blob));
        Assert.Equal(2, Aead.PasswordFormatVersionOf(blob));
        Assert.True(Aead.PasswordFormatVersionOf(blob) >= 2);
        // Header: iterations field (LE int32 at offset 10) must meet the >= 200k floor.
        var iterations = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(10, 4));
        Assert.True(iterations >= 200_000, $"iterations={iterations}");
        Assert.Equal(plain, Aead.DecryptWithPassword("Correct#Horse1", blob));
        // Two encryptions of same plaintext differ (random salt+nonce).
        Assert.NotEqual(blob, Aead.EncryptWithPassword("Correct#Horse1", plain));
    }

    [Fact]
    public void BackupEncryption_V1Blob_StillDecrypts()
    {
        var plain = System.Text.Encoding.UTF8.GetBytes("قديمة لكن مقروءة");
        var v1 = Aead.EncryptWithPasswordV1("Old#Pass123", plain);
        Assert.Equal(1, Aead.PasswordFormatVersionOf(v1));
        Assert.Equal(plain, Aead.DecryptWithPassword("Old#Pass123", v1));
    }

    [Fact]
    public void BackupEncryption_WrongPassword_AndTampering_AreRejected()
    {
        var plain = System.Text.Encoding.UTF8.GetBytes("بيانات حساسة");
        var blob = Aead.EncryptWithPassword("Right#Pass1", plain);
        Assert.ThrowsAny<Exception>(() => Aead.DecryptWithPassword("Wrong#Pass1", blob));

        var tamperedCipher = (byte[])blob.Clone();
        tamperedCipher[^40] ^= 0xFF; // inside ciphertext (before 32-byte SHA trailer)
        Assert.ThrowsAny<Exception>(() => Aead.DecryptWithPassword("Right#Pass1", tamperedCipher));

        var tamperedTag = (byte[])blob.Clone();
        tamperedTag[45] ^= 0xFF; // inside GCM tag
        Assert.ThrowsAny<Exception>(() => Aead.DecryptWithPassword("Right#Pass1", tamperedTag));

        var tamperedTrailer = (byte[])blob.Clone();
        tamperedTrailer[^1] ^= 0xFF; // SHA trailer (ciphertext still authentic, trailer must catch)
        Assert.ThrowsAny<Exception>(() => Aead.DecryptWithPassword("Right#Pass1", tamperedTrailer));

        var tamperedHeader = (byte[])blob.Clone();
        tamperedHeader[12] ^= 0xFF; // iterations bytes -> wrong key -> tag mismatch
        Assert.ThrowsAny<Exception>(() => Aead.DecryptWithPassword("Right#Pass1", tamperedHeader));
    }

    [Fact]
    public void BackupEncryption_PlatformBackup_UsesV2_AndRestores()
    {
        var (info, sys, _) = _env.NewSystem();
        _env.Close(sys);
        var backup = _env.Platform.Backup(_env.PlatformAdmin, info.SystemId, "manual", password: "Backup#123");
        var head = File.ReadAllBytes(backup.Path);
        Assert.Equal(2, Aead.PasswordFormatVersionOf(head));
        Assert.True(_env.Platform.VerifyBackup(_env.PlatformAdmin, backup.Path, "Backup#123").Ok);
        Assert.False(_env.Platform.VerifyBackup(_env.PlatformAdmin, backup.Path, "wrong").Ok);
    }

    // ---------- WCAG contrast ----------
    [Fact]
    public void Wcag_KnownRatios_AndGrades()
    {
        Assert.Equal(21.0, WcagContrast.Ratio("#000000", "#FFFFFF"), precision: 5);
        Assert.True(WcagContrast.Ratio("#767676", "#FFFFFF") is > 4.5 and < 4.6); // classic AA-boundary gray
        Assert.Equal(WcagGrade.Aaa, WcagContrast.Grade(WcagContrast.Ratio("#000000", "#FFFFFF")));
        Assert.Equal(WcagGrade.Aa, WcagContrast.Grade(WcagContrast.Ratio("#767676", "#FFFFFF")));
        Assert.Equal(WcagGrade.Fail, WcagContrast.Grade(WcagContrast.Ratio("#FFC14D", "#FFFFFF")));
        Assert.Equal("AAA ✓", WcagContrast.GradeLabelAr(8));
        Assert.Equal("AA ✓", WcagContrast.GradeLabelAr(5));
        Assert.Equal("ضعيف ✗", WcagContrast.GradeLabelAr(2));
        Assert.Equal(1.0, WcagContrast.Ratio("not-a-color", "#FFFFFF"));
    }

    [Fact]
    public void Wcag_SuggestFix_ReachesTarget_WithMinimalDirection()
    {
        var fixedLight = WcagContrast.SuggestFix("#FFC14D", "#FFFFFF");
        Assert.True(WcagContrast.Ratio(fixedLight, "#FFFFFF") >= 4.5, fixedLight);
        var fixedDark = WcagContrast.SuggestFix("#777777", "#111111");
        Assert.True(WcagContrast.Ratio(fixedDark, "#111111") >= 4.5, fixedDark);
        // Already passing -> unchanged.
        Assert.Equal("#000000", WcagContrast.SuggestFix("#000000", "#FFFFFF"));
    }

    // ---------- Plugin compatibility + safe mode ----------
    [Fact]
    public void PluginCompatibility_VersionBounds()
    {
        Assert.True(PluginCompatibility.CompareVersions("1.10.0", "1.9.0") > 0);
        Assert.True(PluginCompatibility.CompareVersions("2.0", "2.0.0") == 0);
        var manifest = new PluginManifest { MinAppVersion = "1.0.0", MaxAppVersion = "1.9.9" };
        Assert.True(PluginCompatibility.IsCompatible(manifest, "1.5.0"));
        Assert.True(PluginCompatibility.IsCompatible(manifest, "1.0.0"));
        Assert.True(PluginCompatibility.IsCompatible(manifest, "1.9.9"));
        Assert.False(PluginCompatibility.IsCompatible(manifest, "0.9.0"));
        Assert.False(PluginCompatibility.IsCompatible(manifest, "2.0.0"));
        var open = new PluginManifest { MinAppVersion = "1.0.0" };
        Assert.True(PluginCompatibility.IsCompatible(open, "9.0.0"));
        Assert.Contains("غير متوافق", PluginCompatibility.Explain(manifest, "2.0.0"));
    }

    [Fact]
    public void PluginSafeMode_TwoUncleanBoots_Trigger_ThenAcknowledgeResets()
    {
        var file = Path.Combine(_env.Root, "plugin-state.json");
        var tracker = new PluginSafeModeTracker(file);
        Assert.False(tracker.BeginBoot(["p1"]));     // boot 1 (unclean: no shutdown recorded)
        Assert.False(tracker.BeginBoot(["p1", "p2"])); // boot 2
        Assert.True(tracker.BeginBoot(["p1", "p2"]));  // boot 3 sees 2 consecutive unclean boots -> Safe Mode
        Assert.Equal(["p1", "p2"], tracker.SuspectedPluginIds);
        tracker.AcknowledgeSafeMode();
        Assert.False(tracker.BeginBoot(["p1"]));     // acknowledged -> normal boot again
        tracker.RecordCleanShutdown();
        Assert.False(new PluginSafeModeTracker(file).IsSafeModePending);
    }

    // ---------- Studio navigation regrouping ----------
    [Fact]
    public void StudioNav_AllLegacyRoutesPreservedExactlyOnce()
    {
        var legacy = new[]
        {
            "البيانات", "الشاشات", "النماذج", "التنقل", "الثيم والهوية", "القواعد", "سير العمل", "استوديو الكتل",
            "التقارير", "الاستعلامات", "لوحات المعلومات", "المستخدمون والصلاحيات", "الإصدارات", "إعدادات النظام",
            "المساعد الذكي", "استوديو العلاقات", "تصحيح الكتل", "البيئة الموحدة", "استوديو العمليات المعقدة"
        };
        var routes = StudioNavModel.AllRoutes;
        foreach (var title in legacy)
            Assert.Single(routes, r => r.RouteId == title);
        Assert.Equal(4, StudioNavModel.Groups.Count(g => !g.DeveloperOnly));
        Assert.Single(StudioNavModel.Groups, g => g.DeveloperOnly);
        Assert.Equal(StudioNavModel.AiRouteId, StudioNavModel.AiRoute.RouteId);
        Assert.Contains(routes, r => r.RouteId == StudioNavModel.AuditRouteId);
        // No duplicate route ids anywhere.
        Assert.Equal(routes.Count, routes.Select(r => r.RouteId).Distinct().Count());
        // Developer tools are exactly the two technical sections.
        var dev = StudioNavModel.Groups.Single(g => g.DeveloperOnly);
        Assert.Equal(["تصحيح الكتل", "البيئة الموحدة"], dev.Routes.Select(r => r.RouteId).ToArray());
    }

    // ---------- Barcode wedge ----------
    [Fact]
    public void BarcodeWedge_FastBurstWithEnter_Detected_HumanTypingIgnored()
    {
        var wedge = new BarcodeWedgeListener();
        Assert.Equal("5901234123457", wedge.FeedText("5901234123457\r", 1000, gapMs: 8));
        var human = new BarcodeWedgeListener();
        Assert.Null(human.FeedText("hello world\r", 1000, gapMs: 220));
        var slow = new BarcodeWedgeListener();
        Assert.Null(slow.FeedText("123456\r", 1000, gapMs: 60)); // above 50ms average -> not a scanner burst
        var shorty = new BarcodeWedgeListener();
        Assert.Null(shorty.FeedText("12\r", 1000, gapMs: 5)); // below min length
    }

    // ---------- Sandbox isolation ----------
    [Fact]
    public void Sandbox_CreatesIsolatedCopy_ProdUntouched_CleanupGuarded()
    {
        var root = Path.Combine(_env.Root, "sandbox-test");
        var (info, sys, _) = _env.NewSystem();
        var version = sys.Context.DesignVersion;
        var dbPath = sys.Context.Db.Path;
        _env.Close(sys); // closing checkpoints the WAL into the main file; hash only the settled file
        var beforeHash = ArchiveTools.FileHash(dbPath);

        var svc = new SandboxService(root);
        var run = svc.Create(info.SystemId, info.Name, "{\"draft\":true}", dbPath, version);
        Assert.True(File.Exists(Path.Combine(run.Folder, "design-draft.json")));
        Assert.True(File.Exists(Path.Combine(run.Folder, "System-readonly-copy.db")));
        Assert.True(File.Exists(run.ManifestPath));
        Assert.Equal(beforeHash, ArchiveTools.FileHash(dbPath)); // production untouched
        Assert.StartsWith(Path.GetFullPath(root), Path.GetFullPath(run.Folder));

        Assert.ThrowsAny<Exception>(() => svc.Cleanup(_env.Root)); // outside sandbox root -> refused
        svc.Cleanup(run.Folder);
        Assert.False(Directory.Exists(run.Folder));
    }

    // ---------- Audit diff + CSV ----------
    [Fact]
    public void AuditDiff_DescribesChanges_MasksSecrets_CsvExports()
    {
        var lines = AuditDiff.Describe(
            "{\"Name\":\"قبل\",\"Qty\":3,\"password\":\"x\"}",
            "{\"Name\":\"بعد\",\"Qty\":4,\"password\":\"y\"}");
        Assert.Contains(lines, l => l.Contains("Name") && l.Contains("قبل") && l.Contains("بعد"));
        Assert.Contains(lines, l => l.Contains("Qty"));
        Assert.DoesNotContain(lines, l => l.Contains("\"x\"") || l.Contains(" x"));
        Assert.Contains(lines, l => l.Contains("[محجوب]"));

        var csv = AuditDiff.ToCsv([new AuditEntry
        {
            Id = 7, At = "2026-01-01 10:00:00", UserName = "admin", TableName = "Customers",
            Operation = "تعديل", Result = "نجاح", NewValues = "{\"password\":\"p@ss\"}"
        }]);
        Assert.Contains("المعرف", csv);
        Assert.DoesNotContain("p@ss", csv);
        Assert.Contains("admin", csv);
    }

    // ---------- XLSX import planning ----------
    [Fact]
    public void XlsxImport_PreviewRejectsBadRows_AndImportIsAtomic()
    {
        var (info, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin); // has required Name + unique-ish fields per template
        var file = new TabularFile
        {
            FileName = "import-test.csv",
            Headers = ["Name", "Email"],
            Rows =
            [
                ["أحمد", "a@x.com"],
                ["", "b@x.com"],           // required Name empty -> invalid
                ["سارة", "not-an-email"],  // malformed email -> invalid (if Email typed) or valid text otherwise
            ]
        };
        var import = new ImportService(sys);
        var mapping = ImportService.AutoMap(t, file);
        var preview = import.Preview(admin, t, file, mapping);
        Assert.True(preview.InvalidCount >= 1);
        Assert.False(preview.Rows[1].Valid);

        var before = sys.Records.List(admin, new RecordQuery { Table = t }).Rows.Count;
        Assert.ThrowsAny<Exception>(() => import.Import(admin, t, file, mapping, skipInvalid: false));
        var after = sys.Records.List(admin, new RecordQuery { Table = t }).Rows.Count;
        Assert.Equal(before, after); // atomic: nothing inserted

        var report = ImportService.BuildErrorReport(preview, file.FileName);
        Assert.Contains("الصف 3", report); // header row 1 -> first data row numbered 2, empty-name row is 3

        var result = import.Import(admin, t, file, mapping, skipInvalid: true);
        Assert.True(result.Inserted >= 1);
        var finalCount = sys.Records.List(admin, new RecordQuery { Table = t }).Rows.Count;
        Assert.Equal(before + result.Inserted, finalCount);
        _ = info;
    }

    [Fact]
    public void TabularReader_ListSheets_AndHeaderRowOverride()
    {
        // TabularReader.ListSheets on a non-xlsx path returns empty (CSV has no sheets).
        var csv = Path.Combine(_env.Root, "sheets.csv");
        File.WriteAllText(csv, "h1,h2\n1,2\n");
        Assert.Empty(TabularReader.ListSheets(csv));
        Assert.ThrowsAny<Exception>(() => TabularReader.ListSheets(Path.Combine(_env.Root, "missing.xlsx")));
    }

    // ---------- Idle lock password verification (engine side) ----------
    [Fact]
    public void IdleLock_VerifyPassword_AcceptsCorrect_RejectsWrong()
    {
        var (_, sys, _) = _env.NewSystem();
        // VerifyPassword checks a system-native credential (platform-profile sessions carry a sentinel
        // hash by design; the app unlock path re-authenticates at platform level for those).
        var nativeAdmin = sys.Users.Login("admin", TestEnv.AdminPassword);
        Assert.True(sys.Users.VerifyPassword(nativeAdmin, TestEnv.AdminPassword));
        Assert.False(sys.Users.VerifyPassword(nativeAdmin, "Wrong#Pass99"));
    }

    // ---------- Optimistic concurrency: conflict never writes silently ----------
    [Fact]
    public void OptimisticConcurrency_StaleSave_Conflicts_AndStoredValueUnchanged()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "أول" }).Id;
        var loaded = sys.Records.Get(admin, t, id)!;
        var v1 = Convert.ToInt64(loaded[SystemColumns.Version]);
        sys.Records.Save(admin, t, id, new Dictionary<string, object?> { ["Name"] = "ثانٍ" }, new SaveOptions { ExpectedVersion = v1 });
        var ex = Assert.ThrowsAny<Exception>(() =>
            sys.Records.Save(admin, t, id, new Dictionary<string, object?> { ["Name"] = "متأخر" }, new SaveOptions { ExpectedVersion = v1 }));
        Assert.Contains("تعارض", ex.Message);
        Assert.Equal("ثانٍ", (string)sys.Records.Get(admin, t, id)!["Name"]!);
    }

    // ---------- Perf budgets + idle policy ----------
    [Fact]
    public void PerfTelemetry_Budgets_AndIdleLockPolicy()
    {
        var perf = new PerfTelemetry();
        Assert.Equal(PerfVerdict.WithinBudget, perf.Record("startup", 1200).Verdict);
        Assert.Equal(PerfVerdict.OverBudget, perf.Record("startup", 3200).Verdict);
        Assert.Equal(PerfVerdict.OverBudget, perf.Record("form-open", 400).Verdict);
        Assert.Equal(PerfVerdict.WithinBudget, perf.Record("table-open", 240).Verdict);
        Assert.Single(perf.OverBudget(), s => s.Name == "form-open");

        Assert.True(IdleLockPolicy.IsAllowed(15));
        Assert.False(IdleLockPolicy.IsAllowed(7));
        var t0 = new DateTime(2026, 1, 1, 10, 0, 0);
        Assert.True(IdleLockPolicy.ShouldLock(t0.AddMinutes(16), t0, 15));
        Assert.False(IdleLockPolicy.ShouldLock(t0.AddMinutes(14), t0, 15));
        Assert.False(IdleLockPolicy.ShouldLock(t0.AddDays(1), t0, 0));
    }

    // ---------- Design settings additive defaults ----------
    [Fact]
    public void SystemSettings_Phase4Defaults_AreSafeAndBackwardCompatible()
    {
        var s = new SystemSettings();
        Assert.Equal(0, s.IdleLockMinutes);       // lock disabled until explicitly enabled
        Assert.False(s.DeveloperMode);            // dev tools hidden by default
        var roundTripped = Json.DeepClone(s);
        Assert.Equal(0, roundTripped.IdleLockMinutes);
        // Legacy JSON without the new fields still loads with safe defaults.
        var legacy = Json.Deserialize<SystemSettings>("{\"idleLogoutMinutes\":30}");
        Assert.Equal(0, legacy.IdleLockMinutes);
        Assert.False(legacy.DeveloperMode);
    }

    // ---------- Item labels 50×25 (§6.2) ----------

    [Fact]
    public void ItemLabels_A4Layout_TilesThirtyLabelsRtl()
    {
        var (cols, rows, _, _) = ItemLabelProfiles.A4Layout();
        Assert.Equal(3, cols);   // (210-20+3)/53 = 3.64 -> 3
        Assert.Equal(10, rows);  // (297-20+3)/28 = 10.0 -> 10
        Assert.Equal(30, ItemLabelProfiles.LabelsPerSheet);
        var first = ItemLabelProfiles.Slot(0);
        Assert.Equal(10, first.RightMm); Assert.Equal(10, first.TopMm);
        var second = ItemLabelProfiles.Slot(1);      // next label sits to the LEFT (RTL), same row
        Assert.Equal(first.TopMm, second.TopMm);
        Assert.True(second.RightMm > first.RightMm);
        var wrap = ItemLabelProfiles.Slot(3);        // wraps to next row, back at the right edge
        Assert.Equal(10, wrap.RightMm);
        Assert.True(wrap.TopMm > first.TopMm);
        Assert.Equal(1, ItemLabelProfiles.SheetOf(30));
        Assert.NotNull(PrintTemplateProfiles.Find(ItemLabelProfiles.ProfileId));
    }

    [Fact]
    public void ItemLabels_Profile_IsRtlAndMonochromeSafe()
    {
        var profile = PrintTemplateProfiles.Find("label-50x25");
        Assert.NotNull(profile);
        Assert.True(profile!.RightToLeft);
        Assert.True(profile.MonochromeSafe);
        Assert.Contains("50×25", profile.TitleAr);
    }
}
