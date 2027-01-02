using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Runtime;

namespace HudHud360.Tests;

/// <summary>Phase 3: multi-tab workspace contract, named undo/redo, publish diff, local Copilot proposals,
/// Trust Center health probes, and backup SHA verification. UI shells bind these services; policy is tested here.</summary>
public class Phase3StudioTrustTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    // ---------- fakes ----------
    private sealed class FakeDoc(string entity, bool dirty = false, bool canClose = true) : IStudioDocument
    {
        public string TabId { get; } = Guid.NewGuid().ToString("N");
        public string Title => entity;
        public string IconKey => "Hh.Icon.Page";
        public string DocumentType => "screen";
        public string EntityKey => entity;
        public bool IsDirty { get; private set; } = dirty;
        public bool CanClose => canClose;
        public int FocusCount, DiscardCount, SaveCount;
        public Task<bool> SaveAsync() { SaveCount++; IsDirty = false; return Task.FromResult(true); }
        public void Discard() { DiscardCount++; IsDirty = false; }
        public void Focus() => FocusCount++;
        public void MarkDirty() => IsDirty = true;
    }

    private sealed class FakeAction(string scope, string desc, DateTime ts, Action? exec = null, Action? undo = null, bool mergeable = true) : IUndoableAction
    {
        public string DescriptionAr => desc;
        public DateTime Timestamp => ts;
        public string Scope => scope;
        public int ExecCount, UndoCount;
        public void Execute() { ExecCount++; exec?.Invoke(); }
        public void Undo() { UndoCount++; undo?.Invoke(); }
        public bool CanMergeWith(IUndoableAction other) => mergeable && other.Scope == Scope && other.DescriptionAr == DescriptionAr;
        public IUndoableAction? TryMergeWith(IUndoableAction next) =>
            CanMergeWith(next) ? new FakeAction(Scope, DescriptionAr, next.Timestamp, () => next.Execute(), () => Undo(), mergeable) : null;
    }

    // ---------- StudioWorkspaceService ----------
    [Fact]
    public void Workspace_OpenOrActivate_NeverDuplicatesEntityKey()
    {
        var ws = new StudioWorkspaceService();
        var created = 0;
        var a = ws.OpenOrActivate(() => { created++; return new FakeDoc("screen:1"); }, "screen:1");
        var b = ws.OpenOrActivate(() => { created++; return new FakeDoc("screen:1"); }, "screen:1");
        Assert.Same(a, b);
        Assert.Equal(1, created);
        Assert.Single(ws.OpenTabs);
        Assert.Same(a, ws.ActiveTab);
        Assert.True(((FakeDoc)a).FocusCount >= 2);
    }

    [Fact]
    public async Task Workspace_DirtyClose_RaisesPromptContract_ThenDiscardCloses()
    {
        var ws = new StudioWorkspaceService();
        IStudioDocument? prompted = null;
        ws.CloseRequested += d => prompted = d;
        var doc = (FakeDoc)ws.OpenOrActivate(() => new FakeDoc("screen:dirty", dirty: true), "screen:dirty");

        Assert.False(ws.TryClose(doc));                 // must not silently close
        Assert.Same(doc, prompted);                     // UI shows حفظ | تجاهل | إلغاء
        Assert.Single(ws.OpenTabs);

        Assert.True(ws.CloseConfirmed(doc));            // explicit discard
        Assert.Equal(1, doc.DiscardCount);
        Assert.Empty(ws.OpenTabs);
        await Task.CompletedTask;
    }

    [Fact]
    public void Workspace_CloseOthersAll_RespectPinsAndDirty()
    {
        var ws = new StudioWorkspaceService();
        var keep = ws.OpenOrActivate(() => new FakeDoc("a"), "a");
        var pinned = ws.OpenOrActivate(() => new FakeDoc("b"), "b");
        var dirty = ws.OpenOrActivate(() => new FakeDoc("c", dirty: true), "c");
        var plain = ws.OpenOrActivate(() => new FakeDoc("d"), "d");
        ws.SetPinned(pinned);
        ws.Activate(keep);

        Assert.Equal(1, ws.CloseOthers(keep));          // only plain closes; pinned + dirty survive
        Assert.Contains(pinned, ws.OpenTabs);
        Assert.Contains(dirty, ws.OpenTabs);
        Assert.DoesNotContain(plain, ws.OpenTabs);

        ws.CloseRequested += _ => { };
        ((FakeDoc)dirty).Discard();
        Assert.Equal(2, ws.CloseAll());                 // keep + discarded-dirty close; pinned survives close-all
        Assert.Single(ws.OpenTabs);
        Assert.Same(pinned, ws.ActiveTab);
    }

    [Fact]
    public void Workspace_TabCyclingWraps_And_ViewStateSurvivesSwitch()
    {
        var ws = new StudioWorkspaceService();
        var a = ws.OpenOrActivate(() => new FakeDoc("a"), "a");
        var b = ws.OpenOrActivate(() => new FakeDoc("b"), "b");
        ws.SaveViewState(a.TabId, (Scroll: 42.0, Selected: "row-7", Zoom: 1.25));
        ws.Activate(b);
        Assert.Same(a, ws.MoveNext());                  // wraps b -> a
        Assert.Same(b, ws.MovePrevious());
        var state = (ValueTuple<double, string, double>)ws.GetViewState(a.TabId)!;
        Assert.Equal(42.0, state.Item1);
        Assert.Equal("row-7", state.Item2);
        Assert.Equal(1.25, state.Item3);
    }

    // ---------- UndoRedoService ----------
    [Fact]
    public void UndoRedo_CapsAt50PerScope_AndScopesAreIndependent()
    {
        var svc = new UndoRedoService();
        var t0 = DateTime.Now;
        for (var i = 0; i < 60; i++) svc.Push(new FakeAction("screen", $"خطوة {i}", t0.AddSeconds(i), mergeable: false));
        Assert.Equal(UndoRedoService.MaxPerScope, svc.History("screen").Count);
        Assert.Equal("خطوة 59", svc.History("screen")[0].DescriptionAr);
        Assert.False(svc.CanUndo("other"));
        svc.Push(new FakeAction("other", "أخرى", t0, mergeable: false));
        Assert.Single(svc.History("other"));
        Assert.Equal(UndoRedoService.MaxPerScope, svc.History("screen").Count);
    }

    [Fact]
    public void UndoRedo_MergesWithin400ms_ButNotAfter()
    {
        var svc = new UndoRedoService();
        var t0 = new DateTime(2026, 1, 1, 10, 0, 0);
        svc.Push(new FakeAction("screen", "تحريك بطاقة", t0));
        svc.Push(new FakeAction("screen", "تحريك بطاقة", t0.AddMilliseconds(200)));
        Assert.Single(svc.History("screen"));           // coalesced into one step
        svc.Push(new FakeAction("screen", "تحريك بطاقة", t0.AddMilliseconds(2000)));
        Assert.Equal(2, svc.History("screen").Count);   // outside window -> new step
    }

    [Fact]
    public void UndoRedo_UndoRedoRoundTrip_AndNewStepClearsRedo()
    {
        var svc = new UndoRedoService();
        var value = 0;
        var a1 = new FakeAction("screen", "أول", DateTime.Now, () => value = 1, () => value = 0, mergeable: false);
        svc.Push(a1);
        Assert.True(svc.Undo("screen"));
        Assert.Equal(0, value);
        Assert.True(svc.CanRedo("screen"));
        Assert.True(svc.Redo("screen"));
        Assert.Equal(1, value);
        Assert.True(svc.Undo("screen"));
        svc.Push(new FakeAction("screen", "مسار جديد", DateTime.Now, mergeable: false));
        Assert.False(svc.CanRedo("screen"));            // redo timeline discarded
        Assert.False(svc.Redo("screen"));
    }

    [Fact]
    public void UndoRedo_UndoTo_JumpsToHistoryPoint()
    {
        var svc = new UndoRedoService();
        var t0 = DateTime.Now;
        var steps = Enumerable.Range(0, 5).Select(i => new FakeAction("screen", $"خطوة {i}", t0.AddSeconds(i), mergeable: false)).ToArray();
        foreach (var s in steps) svc.Push(s);
        svc.UndoTo("screen", steps[2]);
        Assert.Equal(2, svc.History("screen").Count);
        Assert.Equal("خطوة 1", svc.History("screen")[0].DescriptionAr);
        Assert.True(steps[4].UndoCount == 1 && steps[3].UndoCount == 1 && steps[2].UndoCount == 1);
    }

    // ---------- SchemaDiffService ----------
    private static (SystemDesign Before, SystemDesign After) SampleDesigns()
    {
        var before = new SystemDesign();
        var customers = DesignOps.AddTable(before, "العملاء", "Customers");
        DesignOps.AddField(before, customers, "البريد", FieldType.ShortText, required: false, name: "Email");
        before.Screens.Add(new ScreenDef { Name = "Home", Title = "الرئيسية" });
        var after = Json.DeepClone(before);
        return (before, after);
    }

    [Fact]
    public void Diff_NoChanges_Empty_AndCosmeticOnlyFlagged()
    {
        var (before, after) = SampleDesigns();
        Assert.False(SchemaDiffService.Compare(before, Json.DeepClone(before)).HasChanges);
        after.Tables[0].DisplayName = "عملاء جدد";
        var diff = SchemaDiffService.Compare(before, after);
        Assert.True(diff.HasChanges);
        Assert.True(diff.AllCosmetic);
        Assert.False(diff.HasDangerous);
    }

    [Fact]
    public void Diff_AddedTableAndField_Detected()
    {
        var (before, after) = SampleDesigns();
        DesignOps.AddTable(after, "المخزون", "Stock");
        var diff = SchemaDiffService.Compare(before, after);
        Assert.Contains(diff.Changes, c => c.Kind == SchemaChangeKind.Added && c.ItemName.Contains("Stock"));
        Assert.Equal(1, diff.AddedCount);
    }

    [Fact]
    public void Diff_FieldTypeChange_AndRequiredTightening_AreSensitive()
    {
        var (before, after) = SampleDesigns();
        var email = after.Tables[0].Fields.First(f => f.Name == "Email");
        email.Type = FieldType.Decimal;                  // type change -> Sensitive
        var diff = SchemaDiffService.Compare(before, after);
        Assert.Contains(diff.Changes, c => c.Risk == SchemaChangeRisk.Sensitive && c.ItemName.Contains("Email"));
        Assert.True(diff.HasDangerous);

        var (b2, a2) = SampleDesigns();
        a2.Tables[0].Fields.First(f => f.Name == "Email").Required = true;   // tightening -> Sensitive
        Assert.Contains(SchemaDiffService.Compare(b2, a2).Changes, c => c.Risk == SchemaChangeRisk.Sensitive);
    }

    [Fact]
    public void Diff_DeletedFieldTableScreen_AreDestructive()
    {
        var (before, after) = SampleDesigns();
        after.Tables[0].Fields.RemoveAll(f => f.Name == "Email");
        after.Screens.Clear();
        var diff = SchemaDiffService.Compare(before, after);
        Assert.Equal(2, diff.DeletedCount);             // field + screen
        Assert.All(diff.Changes.Where(c => c.Kind == SchemaChangeKind.Deleted), c => Assert.Equal(SchemaChangeRisk.Destructive, c.Risk));

        var (b2, a2) = SampleDesigns();
        a2.Tables.Clear();
        var d2 = SchemaDiffService.Compare(b2, a2);
        Assert.Contains(d2.Changes, c => c.Kind == SchemaChangeKind.Deleted && c.AreaAr == "الجداول");
        Assert.True(d2.HasDangerous);
    }

    // ---------- Copilot ----------
    [Fact]
    public async Task Copilot_PartialApply_AppliesOnlySelected()
    {
        var applied = new List<string>();
        var proposal = new CopilotProposal
        {
            Title = "اقتراح اختبار", Summary = "اختبار", Category = CopilotCategory.Schema,
            Changes =
            {
                new CopilotChangeItem { Id = "a", TitleAr = "أ", ApplyAsync = () => { applied.Add("a"); return Task.CompletedTask; }, RevertAsync = () => { applied.Remove("a"); return Task.CompletedTask; } },
                new CopilotChangeItem { Id = "b", TitleAr = "ب", ApplyAsync = () => { applied.Add("b"); return Task.CompletedTask; }, RevertAsync = () => { applied.Remove("b"); return Task.CompletedTask; } },
            }
        };
        var done = await proposal.ApplySelectedAsync(["b"]);
        Assert.Equal(["b"], done);
        Assert.Equal(["b"], applied);
    }

    [Fact]
    public async Task Copilot_Failure_RollsBackWholeBatch()
    {
        var log = new List<string>();
        var proposal = new CopilotProposal
        {
            Title = "اقتراح فاشل", Summary = "اختبار تراجع", Category = CopilotCategory.Schema,
            Changes =
            {
                new CopilotChangeItem { Id = "ok", TitleAr = "ناجح", ApplyAsync = () => { log.Add("apply-ok"); return Task.CompletedTask; }, RevertAsync = () => { log.Add("revert-ok"); return Task.CompletedTask; } },
                new CopilotChangeItem { Id = "bad", TitleAr = "فاشل", ApplyAsync = () => throw new InvalidOperationException("boom"), RevertAsync = () => { log.Add("revert-bad"); return Task.CompletedTask; } },
            }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => proposal.ApplySelectedAsync(["ok", "bad"]));
        Assert.Equal(["apply-ok", "revert-ok"], log);   // applied item reverted, failing item untouched
    }

    [Fact]
    public async Task Copilot_MissingIndexes_ProposalAddsOnlyMissing_AndReverts()
    {
        var design = new SystemDesign();
        var parent = DesignOps.AddTable(design, "الأصناف", "Items");
        var child = DesignOps.AddTable(design, "الحركات", "Moves");
        var fk = DesignOps.AddField(design, child, "الصنف", FieldType.Relation, required: true, name: "ItemId");
        design.Relations.Add(new RelationDef { Name = "MoveItem", DisplayName = "حركة الصنف", FromTableId = parent.Id, ToTableId = child.Id, ForeignKeyFieldId = fk.Id });
        var copilot = CopilotService.ForDesigner(() => design);
        var proposal = copilot.SuggestMissingIndexes();
        Assert.Single(proposal.Changes);
        await proposal.ApplySelectedAsync(proposal.Changes.Select(c => c.Id).ToList());
        Assert.Single(child.Indexes);
        await proposal.Changes[0].RevertAsync();
        Assert.Empty(child.Indexes);
        _ = parent;
    }

    [Fact]
    public async Task Copilot_ScreenFromDescription_ApplyAndRevert()
    {
        var design = new SystemDesign();
        var copilot = CopilotService.ForDesigner(() => design);
        var proposal = copilot.SuggestScreenFromDescription("شاشة بحث مع جدول ورسم إحصائي", "StockSearch");
        Assert.Equal(CopilotCategory.Screen, proposal.Category);
        await proposal.ApplySelectedAsync(["create-screen"]);
        var screen = Assert.Single(design.Screens);
        Assert.Contains(screen.Components, c => c.Type == ComponentType.SearchBox);
        Assert.Contains(screen.Components, c => c.Type == ComponentType.DataGrid);
        Assert.Contains(screen.Components, c => c.Type == ComponentType.Chart);
        await proposal.Changes[0].RevertAsync();
        Assert.Empty(design.Screens);
    }

    [Fact]
    public void Copilot_FormulaHelp_ExplainsInArabic()
    {
        var copilot = CopilotService.ForDesigner(() => new SystemDesign());
        Assert.Contains("SUM", copilot.ExplainFormulaAr("=SUM(A1:A5)"));
        Assert.Contains("متوسط", copilot.ExplainFormulaAr("=AVERAGE(B1:B9)"));
        Assert.NotEmpty(copilot.CommonFormulas());
        Assert.Equal("يعمل محلياً 100% — لا تغادر بياناتك الجهاز", CopilotProposal.PrivacyBadgeAr);
    }


    [Fact]
    public async Task Copilot_RelationFix_PointsFkToExistingRelationFieldOnChild()
    {
        var design = new SystemDesign();
        var parent = DesignOps.AddTable(design, "الأصناف", "Items");
        var child = DesignOps.AddTable(design, "الحركات", "Moves");
        var fk = DesignOps.AddField(design, child, "الصنف", FieldType.Relation, required: true, name: "ItemId");
        fk.Settings.RelationTableId = parent.Id;
        var rel = new RelationDef { Name = "ItemMoves", DisplayName = "حركات الصنف", FromTableId = parent.Id, ToTableId = child.Id, ForeignKeyFieldId = "missing-id" };
        design.Relations.Add(rel);
        var issue = new RelationValidator.RelationIssue(rel, RelationValidator.IssueLevel.Error,
            $"العلاقة «حركات الصنف»: حقل المفتاح الخارجي «missing-id» غير موجود في «{child}».");
        var copilot = CopilotService.ForDesigner(() => design);
        var proposal = copilot.SuggestRelationFix(issue);
        Assert.NotNull(proposal);
        await proposal!.ApplySelectedAsync(["fix-fk-field"]);
        Assert.Equal(fk.Id, rel.ForeignKeyFieldId);
        // After the fix the validator no longer reports the missing-field error.
        Assert.DoesNotContain(RelationValidator.Validate(design), i => i.Message.Contains("غير موجود في"));
        await proposal.Changes[0].RevertAsync();
        Assert.Equal("missing-id", rel.ForeignKeyFieldId);
    }

    // ---------- SystemHealthService ----------
    [Fact]
    public void Health_HealthyPath_AllMeasuredCardsHealthy()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hh-phase3-" + Guid.NewGuid().ToString("N")));
        try
        {
            var svc = new SystemHealthService(
                dbIntegrity: () => [],
                schemaProblems: () => [],
                relationWarnings: () => [],
                storageFolder: () => dir.FullName,
                freeBytes: () => 5L * 1024 * 1024 * 1024,
                fontProblems: () => [],
                serviceStatus: () => null);
            var cards = svc.Inspect();
            Assert.All(cards, c => Assert.Equal(HealthStatus.Healthy, c.Status));
            Assert.Contains(cards, c => c.Key == "disk" && c.DetailAr.Contains("MB"));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Health_WarningPaths_LowDiskAndMissingGlyphs_Warn()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hh-phase3-" + Guid.NewGuid().ToString("N")));
        try
        {
            var svc = new SystemHealthService(
                dbIntegrity: () => [],
                schemaProblems: () => [],
                relationWarnings: () => ["تحذير علاقة"],
                storageFolder: () => dir.FullName,
                freeBytes: () => 100L * 1024 * 1024,                 // < 1 GB
                fontProblems: () => ["Noto: U+066B"],
                serviceStatus: () => "تعمل — آخر نبضة ناجحة قبل دقيقتين");
            var cards = svc.Inspect();
            Assert.Equal(HealthStatus.Warning, cards.First(c => c.Key == "disk").Status);
            Assert.Equal(HealthStatus.Warning, cards.First(c => c.Key == "fonts").Status);
            Assert.Equal(HealthStatus.Warning, cards.First(c => c.Key == "schema").Status);
            var probe = SystemHealthService.ArabicGlyphProbe(cp => cp != 0x066B, "Noto");
            Assert.Contains("U+066B", string.Join(",", probe()));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Health_Export_IsSanitized_AndContainsNoSecrets()
    {
        var svc = new SystemHealthService(
            dbIntegrity: () => ["password=Hunter2-secret appears"],   // hostile probe echo must be redacted
            schemaProblems: () => [], relationWarnings: () => [],
            storageFolder: () => Path.GetTempPath(), freeBytes: () => null,
            fontProblems: () => [], serviceStatus: () => null);
        var cards = svc.Inspect();
        var json = svc.ExportReport(cards, new DateTime(2026, 1, 2, 3, 4, 5), json: true);
        Assert.DoesNotContain("Hunter2-secret", json);
        Assert.Contains("[محجوب]", json);
        var text = svc.ExportReport(cards, new DateTime(2026, 1, 2, 3, 4, 5), json: false);
        Assert.DoesNotContain("Hunter2-secret", text);
        Assert.Contains("تقرير تشخيص", text);
    }

    // ---------- Backup SHA / corrupt rejection (safe-restore protocol inputs) ----------
    [Fact]
    public void Backup_Sha256MatchesFile_AndTamperedCopyFailsVerification()
    {
        var (info, sys, _) = _env.NewSystem();
        _env.Close(sys);
        var backup = _env.Platform.Backup(_env.PlatformAdmin, info.SystemId);
        Assert.True(File.Exists(backup.Path));
        Assert.Equal(ArchiveTools.FileHash(backup.Path), backup.Sha256);
        Assert.True(_env.Platform.VerifyBackup(_env.PlatformAdmin, backup.Path).Ok);

        var bytes = File.ReadAllBytes(backup.Path);
        bytes[bytes.Length / 2] ^= 0xFF;
        var bad = Path.Combine(_env.Root, "tampered-backup.zip");
        File.WriteAllBytes(bad, bytes);
        Assert.False(_env.Platform.VerifyBackup(_env.PlatformAdmin, bad).Ok);
        Assert.ThrowsAny<Exception>(() => _env.Platform.Restore(_env.PlatformAdmin, info.SystemId, bad));
        // Data untouched: system still opens and integrity is clean.
        var (sys2, _) = _env.Open(info.SystemId);
        Assert.Empty(_env.Platform.CheckIntegrity(_env.PlatformAdmin, info.SystemId).Problems);
        _env.Close(sys2);
    }

    [Fact]
    public void Backup_TrustCardData_LastGoodBackupTimeSizeAndStatus()
    {
        var (info, sys, _) = _env.NewSystem();
        _env.Close(sys);
        var backup = _env.Platform.Backup(_env.PlatformAdmin, info.SystemId, destinationFolder: _env.Root);
        var all = _env.Platform.Backups(_env.PlatformAdmin, info.SystemId);
        var last = all.OrderByDescending(b => b.CreatedAt).FirstOrDefault(b => b.Sha256 == backup.Sha256);
        Assert.NotNull(last);
        Assert.True(last!.Size > 0);
        Assert.True(File.Exists(last.Path));
        Assert.True(_env.Platform.VerifyBackup(_env.PlatformAdmin, last.Path).Ok);
    }
}
