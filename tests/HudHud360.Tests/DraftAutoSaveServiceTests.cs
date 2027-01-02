using System.IO;
using HudHud360.Engines.Drafts;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Phase 2 gates for crash-protection drafts: atomic write (no torn files, .tmp never survives),
/// secret-field exclusion, corrupt-file tolerance, and the 30-day / 50-per-form retention policy.
/// </summary>
public sealed class DraftAutoSaveServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hudhud-drafts-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = new(2026, 12, 26, 15, 42, 0, TimeSpan.Zero);

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { } }

    private DraftAutoSaveService Service() => new(_root, () => _now);

    private static Dictionary<string, object?> Sample() => new()
    {
        ["Name"] = "صنف تجريبي",
        ["Quantity"] = 12.5,
        ["Count"] = 3L,
        ["Password"] = "s3cret!",
        ["ApiToken"] = "tok-123",
        ["Signature"] = "base64blob"
    };

    [Fact]
    public void Save_then_load_round_trips_values_and_timestamp()
    {
        var svc = Service();
        Assert.True(svc.Save("sys-1", "form-doc", "new", Sample(), new HashSet<string>()));
        var snap = svc.Load("sys-1", "form-doc", "new");
        Assert.NotNull(snap);
        Assert.Equal(_now, snap!.SavedAt);
        Assert.Equal("صنف تجريبي", snap.Values["Name"]);
        Assert.Equal(12.5, (double)snap.Values["Quantity"]!);
        Assert.Equal(3L, snap.Values["Count"]);
    }

    [Fact]
    public void Secret_fields_are_never_written_to_disk()
    {
        var svc = Service();
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Password", "ApiToken", "Signature" };
        svc.Save("sys-1", "form-doc", "new", Sample(), excluded);
        var raw = File.ReadAllText(svc.DraftPath("sys-1", "form-doc", "new"));
        Assert.DoesNotContain("s3cret!", raw);
        Assert.DoesNotContain("tok-123", raw);
        Assert.DoesNotContain("base64blob", raw);
        var snap = svc.Load("sys-1", "form-doc", "new")!;
        Assert.False(snap.Values.ContainsKey("Password"));
        Assert.True(snap.Values.ContainsKey("Name"));
    }

    [Fact]
    public void Atomic_write_leaves_no_tmp_file_and_overwrites_cleanly()
    {
        var svc = Service();
        svc.Save("sys-1", "form-doc", "new", Sample(), new HashSet<string>());
        svc.Save("sys-1", "form-doc", "new", new Dictionary<string, object?> { ["Name"] = "ثاني" }, new HashSet<string>());
        Assert.False(File.Exists(svc.DraftPath("sys-1", "form-doc", "new") + ".tmp"));
        Assert.Equal("ثاني", svc.Load("sys-1", "form-doc", "new")!.Values["Name"]);
    }

    [Fact]
    public void Corrupt_or_missing_draft_loads_as_null_without_throwing()
    {
        var svc = Service();
        Assert.Null(svc.Load("sys-1", "form-doc", "missing"));
        svc.Save("sys-1", "form-doc", "new", Sample(), new HashSet<string>());
        File.WriteAllText(svc.DraftPath("sys-1", "form-doc", "new"), "{broken json");
        Assert.Null(svc.Load("sys-1", "form-doc", "new"));
    }

    [Fact]
    public void Delete_removes_the_draft()
    {
        var svc = Service();
        svc.Save("sys-1", "form-doc", "7", Sample(), new HashSet<string>());
        svc.Delete("sys-1", "form-doc", "7");
        Assert.Null(svc.Load("sys-1", "form-doc", "7"));
        svc.Delete("sys-1", "form-doc", "7"); // idempotent
    }

    [Fact]
    public void Cleanup_drops_old_drafts_and_caps_per_form_count()
    {
        var svc = Service();
        svc.Save("sys-1", "form-doc", "old", Sample(), new HashSet<string>());
        // age the first draft beyond 30 days by rewriting its timestamp on disk
        var oldPath = svc.DraftPath("sys-1", "form-doc", "old");
        File.SetLastWriteTimeUtc(oldPath, _now.UtcDateTime.AddDays(-31));
        for (var i = 0; i < 55; i++)
            svc.Save("sys-1", "form-doc", "d" + i, Sample(), new HashSet<string>());
        var removed = svc.Cleanup();
        Assert.True(removed >= 6, $"expected at least 6 removals (1 aged + 5 over cap), got {removed}");
        Assert.Null(svc.Load("sys-1", "form-doc", "old"));
        var remaining = Directory.EnumerateFiles(Path.GetDirectoryName(oldPath)!, "*.json").Count();
        Assert.True(remaining <= DraftAutoSaveService.MaxDraftsPerForm, $"remaining {remaining} exceeds cap");
    }

    [Fact]
    public void Path_segments_are_sanitized()
    {
        var svc = Service();
        var path = svc.DraftPath("sys/1", "..\\evil", "a:b");
        Assert.DoesNotContain("..", path);
        Assert.EndsWith(".json", path);
    }
}
