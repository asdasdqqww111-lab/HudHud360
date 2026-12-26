using Dapper;
using HudHud360.Core.Common;
using HudHud360.Reporting.Import;

namespace HudHud360.Tests;

[Trait("Category", "IntegrationTests")]
public class IntegrityTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    [Fact]
    public void Audit_chain_detects_direct_database_tampering()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        for (var i = 0; i < 3; i++) sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = $"س{i}" });
        Assert.True(sys.Audit.VerifyChain().Intact);
        using (var c = sys.Context.Db.Open())
        {
            // The append-only triggers block ordinary edits...
            Assert.ThrowsAny<Exception>(() => c.Execute("UPDATE _hh_audit SET user_name = 'مزور'"));
            Assert.ThrowsAny<Exception>(() => c.Execute("DELETE FROM _hh_audit"));
            // ...but someone with direct file access can drop them; the hash chain must still reveal the change.
            c.Execute("DROP TRIGGER trg_hh_audit_no_update");
            c.Execute("UPDATE _hh_audit SET user_name = 'مزور' WHERE id = (SELECT MAX(id) - 1 FROM _hh_audit)");
        }
        var chain = sys.Audit.VerifyChain();
        Assert.False(chain.Intact);
        Assert.NotNull(chain.BrokenAt);
    }

    [Fact]
    public void Attachments_reject_blocked_types_and_detect_modified_content()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var exe = Path.Combine(_env.Root, "virus.exe"); File.WriteAllBytes(exe, [1, 2, 3]);
        Assert.ThrowsAny<HudHudException>(() => sys.Attachments.Add(admin, exe, t.Id, null));
        var pdf = Path.Combine(_env.Root, "عقد.pdf"); File.WriteAllText(pdf, "%PDF-1.4 test");
        var a = sys.Attachments.Add(admin, pdf, t.Id, null);
        Assert.Equal(64, a.Sha256.Length);
        var stored = sys.Attachments.FullPath(a);
        Assert.StartsWith(sys.Context.Paths.Root, stored);
        File.AppendAllText(stored, "tampered");
        Assert.ThrowsAny<HudHudException>(() => sys.Attachments.Open(admin, a.Id));
        Assert.NotEmpty(sys.Attachments.VerifyAll());
    }

    [Fact]
    public void Xlsx_round_trip_export_then_import()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "مؤسسة الرواد", ["Balance"] = 1234.5m, ["Status"] = "نشط" });
        var path = Path.Combine(_env.Root, "c.xlsx");
        sys.Exporter!.ExportTable(admin, t, "xlsx", path);
        var file = TabularReader.Read(path);
        Assert.Contains("الاسم", file.Headers);
        Assert.Single(file.Rows);
        var imp = new ImportService(sys);
        var map = ImportService.AutoMap(t, file);
        var preview = imp.Preview(admin, t, file, map);
        Assert.Equal(1, preview.ValidCount);
        imp.Import(admin, t, file, map);
        var rows = sys.Records.List(admin, new Data.Records.RecordQuery { Table = t }).Rows;
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(1234.5m, Convert.ToDecimal(r["Balance"])));
    }

    [Fact]
    public void Corrupted_backup_fails_verification()
    {
        var (info, sys, _) = _env.NewSystem();
        _env.Close(sys);
        var b = _env.Platform.Backup(_env.PlatformAdmin, info.SystemId);
        Assert.True(_env.Platform.VerifyBackup(_env.PlatformAdmin, b.Path).Ok);
        var bytes = File.ReadAllBytes(b.Path);
        for (var i = bytes.Length / 3; i < bytes.Length / 3 + 64; i++) bytes[i] ^= 0x5A;
        var bad = Path.Combine(_env.Root, "bad.zip"); File.WriteAllBytes(bad, bytes);
        Assert.False(_env.Platform.VerifyBackup(_env.PlatformAdmin, bad).Ok);
        Assert.ThrowsAny<HudHudException>(() => _env.Platform.Restore(_env.PlatformAdmin, info.SystemId, bad));
        var (sys2, admin2) = _env.Open(info.SystemId);
        Assert.NotNull(sys2.Context.Design);
    }
}
