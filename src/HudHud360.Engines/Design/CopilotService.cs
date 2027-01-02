using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

/// <summary>Local Copilot categories (Phase 3). All suggestions are generated on-device by the existing
/// heuristic engine — no network, no data leaves the machine.</summary>
public enum CopilotCategory { Schema, Relationship, Screen, Formula, Health }

/// <summary>Risk of a single proposed change. Destructive changes need explicit per-item ticking.</summary>
public enum CopilotRisk { Safe, Standard, Sensitive, Destructive }

/// <summary>Safe, minimal context the Copilot is allowed to see: schema metadata and validation
/// errors only — never user record data. Providers must never put record values in here.</summary>
public sealed class CopilotContext
{
    public string? ActiveScreenName { get; set; }
    public string? ActiveTableName { get; set; }
    public string? SelectedFormula { get; set; }
    public List<string> TableNames { get; } = [];
    /// <summary>Schema validation error messages (from SchemaValidator / RelationValidator).</summary>
    public List<string> ValidationErrors { get; } = [];
    /// <summary>Table -> field names (metadata only, no values).</summary>
    public Dictionary<string, List<string>> FieldsByTable { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Collects safe Copilot context. Implementations must stay metadata-only (no record data).</summary>
public interface ICopilotContextProvider
{
    CopilotContext GetContext();
}

/// <summary>Default provider: reads only schema metadata + validator output from a design snapshot.</summary>
public sealed class DesignCopilotContextProvider : ICopilotContextProvider
{
    private readonly Func<SystemDesign> _design;
    private readonly Func<List<string>>? _extraErrors;

    public DesignCopilotContextProvider(Func<SystemDesign> design, Func<List<string>>? extraErrors = null)
    {
        _design = design;
        _extraErrors = extraErrors;
    }

    public CopilotContext GetContext()
    {
        var d = _design();
        var ctx = new CopilotContext();
        foreach (var t in d.Tables)
        {
            ctx.TableNames.Add(t.Name);
            ctx.FieldsByTable[t.Name] = t.Fields.Select(f => f.Name).ToList();
        }
        try { foreach (var i in RelationValidator.Validate(d)) if (i.Level == RelationValidator.IssueLevel.Error) ctx.ValidationErrors.Add(i.Message); }
        catch { /* context must never break the designer */ }
        if (_extraErrors is not null) { try { ctx.ValidationErrors.AddRange(_extraErrors()); } catch { } }
        return ctx;
    }
}

/// <summary>One selectable change inside a <see cref="CopilotProposal"/>. Apply throws on failure —
/// the proposal runner rolls back the whole batch (see <see cref="CopilotProposal.ApplySelectedAsync"/>).</summary>
public sealed class CopilotChangeItem
{
    public required string Id { get; init; }
    public required string TitleAr { get; init; }
    public string? DetailAr { get; init; }
    public CopilotRisk Risk { get; init; } = CopilotRisk.Standard;
    /// <summary>Checked by default in the proposal card (destructive items start unchecked).</summary>
    public bool IsSelectedByDefault { get; init; } = true;
    /// <summary>Applies this single change against the live design. Must be idempotent-safe to retry after rollback.</summary>
    public required Func<Task> ApplyAsync { get; init; }
    /// <summary>Reverts this change (used for rollback and for undo-after-apply).</summary>
    public required Func<Task> RevertAsync { get; init; }
}

/// <summary>
/// A Preview-&amp;-Confirm proposal from the local Copilot (Phase 3). Nothing is applied until the user
/// ticks items and clicks «تطبيق المحدد». Applying runs selected items in order; on any failure every
/// already-applied item is reverted in reverse order and applied changes are reported as rolled back.
/// A successful batch registers one snapshot undo step via the supplied callback so Ctrl+Z can revert it.
/// </summary>
public sealed class CopilotProposal
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string Title { get; init; }
    public required string Summary { get; init; }
    public CopilotCategory Category { get; init; }
    public List<CopilotChangeItem> Changes { get; } = [];

    /// <summary>Permanent privacy badge shown on every proposal card.</summary>
    public const string PrivacyBadgeAr = "يعمل محلياً 100% — لا تغادر بياناتك الجهاز";

    /// <summary>
    /// Applies only the selected items. Returns applied ids on success (and fires
    /// <paramref name="onApplied"/> once for undo registration). On failure reverts the partial batch
    /// in reverse and rethrows as <see cref="InvalidOperationException"/> wrapping the cause.
    /// </summary>
    public async Task<IReadOnlyList<string>> ApplySelectedAsync(
        IEnumerable<string> selectedIds,
        Func<IReadOnlyList<CopilotChangeItem>, Task>? onApplied = null,
        CancellationToken ct = default)
    {
        var selected = new HashSet<string>(selectedIds, StringComparer.Ordinal);
        var toApply = Changes.Where(c => selected.Contains(c.Id)).ToList();
        var applied = new List<CopilotChangeItem>();
        try
        {
            foreach (var item in toApply)
            {
                ct.ThrowIfCancellationRequested();
                await item.ApplyAsync();
                applied.Add(item);
            }
        }
        catch (Exception ex)
        {
            // Roll back in reverse so the design returns to its pre-proposal state.
            for (var i = applied.Count - 1; i >= 0; i--)
            {
                try { await applied[i].RevertAsync(); } catch { /* best effort; surface original error */ }
            }
            throw new InvalidOperationException($"تعذّر تطبيق الاقتراح «{Title}» وتم التراجع عن التغييرات المطبقة. السبب: {ex.Message}", ex);
        }
        if (onApplied is not null && applied.Count > 0)
            await onApplied(applied);
        return applied.Select(a => a.Id).ToList();
    }
}

/// <summary>
/// Local, heuristic Copilot (Phase 3) built on the existing on-device engine philosophy: deterministic
/// rules over schema metadata only. It proposes — never silently applies. Snapshot helpers let UI hosts
/// offer one-step undo after an apply (via IUndoRedoService or the designer's own snapshot stack).
/// </summary>
public sealed class CopilotService
{
    private readonly ICopilotContextProvider _context;
    private readonly Func<SystemDesign> _design;

    public CopilotService(ICopilotContextProvider context, Func<SystemDesign> design)
    {
        _context = context;
        _design = design;
    }

    public static CopilotService ForDesigner(Func<SystemDesign> design, Func<List<string>>? extraErrors = null) =>
        new(new DesignCopilotContextProvider(design, extraErrors), design);

    /// <summary>Suggests a fix for one Relationship Studio health issue (per-error «اقترح إصلاحاً»).
    /// Returns null when no safe automatic fix exists (the UI then explains manually).</summary>
    public CopilotProposal? SuggestRelationFix(RelationValidator.RelationIssue issue)
    {
        if (issue.Relation is not { } rel) return null;
        var design = _design();
        string RelLabel() => string.IsNullOrWhiteSpace(rel.DisplayName) ? rel.Name : rel.DisplayName;

        // Phase 3 semantics (per RelationValidator + DesignOps.AddRelation): From = parent ("one"),
        // To = child ("many"), and the FK field lives on the TO (child) table with Type = Relation.
        var fromTable = design.Table(rel.FromTableId);
        var toTable = design.Table(rel.ToTableId);
        var missingFk = issue.Message.Contains("حقل المفتاح الخارجي") || issue.Message.Contains("لا تحتوي على حقل مفتاح خارجي");
        if (missingFk && fromTable is not null && toTable is not null)
        {
            var candidateNames = new[] { $"{fromTable.Name}Id", $"{fromTable.Name}_Id", "ParentId", "OwnerId" };
            var field = toTable.Fields.FirstOrDefault(f => f.Type == FieldType.Relation && f.Settings.RelationTableId == fromTable.Id)
                        ?? toTable.Fields.FirstOrDefault(f => candidateNames.Any(c => string.Equals(c, f.Name, StringComparison.OrdinalIgnoreCase)))
                        ?? toTable.Fields.FirstOrDefault(f => f.Type == FieldType.Relation);
            if (field is not null && !string.Equals(field.Id, rel.ForeignKeyFieldId, StringComparison.Ordinal))
            {
                var oldFk = rel.ForeignKeyFieldId;
                return new CopilotProposal
                {
                    Title = $"إصلاح حقل ربط العلاقة «{RelLabel()}»",
                    Summary = $"العلاقة تشير إلى حقل ربط غير موجود في جدول «{toTable.DisplayName}». وجدتُ الحقل «{field.Name}» ({field.DisplayName}) — أحدد الحقل الصحيح بدلاً من حذف العلاقة.",
                    Category = CopilotCategory.Relationship,
                    Changes =
                    {
                        new CopilotChangeItem
                        {
                            Id = "fix-fk-field", TitleAr = $"تعيين حقل الربط إلى «{field.Name}»", Risk = CopilotRisk.Standard,
                            DetailAr = $"من «{oldFk ?? "—"}» إلى «{field.Id}»",
                            ApplyAsync = () => { rel.ForeignKeyFieldId = field.Id; return Task.CompletedTask; },
                            RevertAsync = () => { rel.ForeignKeyFieldId = oldFk; return Task.CompletedTask; }
                        }
                    }
                };
            }
        }

        // Type mismatch: validator expects the FK field (on the TO/child table) to be of type Relation.
        if (issue.Message.Contains("ليس من نوع علاقة") || issue.Message.Contains("نوع علاقة"))
        {
            var fk = toTable?.Fields.FirstOrDefault(f => f.Id == rel.ForeignKeyFieldId)
                     ?? toTable?.Field(rel.ForeignKeyFieldId);
            if (toTable is not null && fk is not null && fk.Type != FieldType.Relation)
            {
                var oldType = fk.Type;
                return new CopilotProposal
                {
                    Title = $"تصحيح نوع حقل الربط في «{RelLabel()}»",
                    Summary = $"حقل الربط «{fk.Name}» في جدول «{toTable.DisplayName}» نوعه {fk.Type} وليس «علاقة (Relation)». سأصحح النوع — راجع قيم الحقل القديمة بعد التطبيق فقد تحتاج إعادة حفظ.",
                    Category = CopilotCategory.Relationship,
                    Changes =
                    {
                        new CopilotChangeItem
                        {
                            Id = "fix-fk-type", TitleAr = $"تغيير نوع «{fk.Name}» إلى علاقة (Relation)", Risk = CopilotRisk.Sensitive,
                            DetailAr = "تغيير النوع قد يؤثر على قيم قديمة",
                            ApplyAsync = () => { fk.Type = FieldType.Relation; return Task.CompletedTask; },
                            RevertAsync = () => { fk.Type = oldType; return Task.CompletedTask; }
                        }
                    }
                };
            }
        }
        return null;
    }

    /// <summary>Suggests missing indexes for foreign-key fields (Health category, safe additive change).</summary>
    public CopilotProposal SuggestMissingIndexes()
    {
        var design = _design();
        var proposal = new CopilotProposal
        {
            Title = "اقتراح فهارس مفقودة",
            Summary = "حقول الربط بلا فهرس تبطئ الاستعلامات والربط. هذه الفهارس إضافية وآمنة ويمكن التراجع عنها.",
            Category = CopilotCategory.Health
        };
        foreach (var rel in design.Relations)
        {
            if (string.IsNullOrWhiteSpace(rel.ForeignKeyFieldId)) continue;
            // FK field lives on the TO (child) table (validator / AddRelation semantics).
            var table = design.Table(rel.ToTableId) ?? design.Table(rel.FromTableId);
            if (table is null) continue;
            if (table.Indexes.Any(i => i.FieldIds.Contains(rel.ForeignKeyFieldId!))) continue;
            var fieldName = table.Field(rel.ForeignKeyFieldId!)?.Name ?? rel.ForeignKeyFieldId!;
            var idx = new IndexDef { Name = $"IX_{table.Name}_{fieldName}", FieldIds = [rel.ForeignKeyFieldId!] };
            proposal.Changes.Add(new CopilotChangeItem
            {
                Id = $"index-{idx.Name}",
                TitleAr = $"إضافة الفهرس «{idx.Name}»",
                DetailAr = $"على جدول «{table.DisplayName}»",
                Risk = CopilotRisk.Safe,
                ApplyAsync = () => { if (!table.Indexes.Any(i => i.Name == idx.Name)) table.Indexes.Add(idx); return Task.CompletedTask; },
                RevertAsync = () => { table.Indexes.RemoveAll(i => i.Name == idx.Name); return Task.CompletedTask; }
            });
        }
        return proposal;
    }

    /// <summary>«تصميم سريع من وصف»: parses a short Arabic/English description into a starter screen
    /// (title + a few sensible components) the user reviews before it is added. Heuristic, local.</summary>
    public CopilotProposal SuggestScreenFromDescription(string description, string screenName)
    {
        var text = description ?? "";
        var title = string.IsNullOrWhiteSpace(screenName) ? "شاشة جديدة" : screenName;
        var components = new List<ComponentDef>();
        void Add(ComponentType type, string label, double? x = null, double? y = null)
        {
            var (w, h) = ComponentInfo.DefaultSize(type);
            components.Add(new ComponentDef
            {
                Type = type, Name = label, Text = label,
                X = x ?? 24, Y = y ?? (24 + components.Count * 52), Width = w, Height = h
            });
        }
        Add(ComponentType.Label, title, 24, 16);
        if (ContainsAny(text, "بحث", "search")) Add(ComponentType.SearchBox, "بحث");
        if (ContainsAny(text, "جدول", "قائمة", "سجلات", "grid", "list")) Add(ComponentType.DataGrid, "جدول السجلات");
        if (ContainsAny(text, "رسم", "مخطط", "إحصائ", "chart")) Add(ComponentType.Chart, "مخطط إحصائي");
        if (ContainsAny(text, "مؤشر", "kpi", "إجمالي")) Add(ComponentType.Kpi, "مؤشر رئيسي");
        if (ContainsAny(text, "حفظ", "إضافة", "جديد")) Add(ComponentType.Button, "حفظ");
        if (components.Count <= 1)
        {
            Add(ComponentType.TextBox, "الاسم");
            Add(ComponentType.TextBox, "الوصف");
            Add(ComponentType.Button, "حفظ");
        }

        var screen = new ScreenDef { Name = screenName, Title = title, Components = components };
        // Snapshot of components for revert (the proposal owns the screen instance).
        return new CopilotProposal
        {
            Title = $"تصميم سريع: «{title}»",
            Summary = $"ولّدتُ مسودة شاشة بـ {components.Count} مكوّن من وصفك. راجعها، طبّق المحدد، ويمكنك التراجع أو حذف أي مكوّن.",
            Category = CopilotCategory.Screen,
            Changes =
            {
                new CopilotChangeItem
                {
                    Id = "create-screen", TitleAr = $"إنشاء الشاشة «{title}»", Risk = CopilotRisk.Safe,
                    DetailAr = string.Join("، ", components.Select(c => c.Text ?? c.Name)),
                    ApplyAsync = () => { var d = _design(); if (!d.Screens.Contains(screen)) d.Screens.Add(screen); return Task.CompletedTask; },
                    RevertAsync = () => { _design().Screens.Remove(screen); return Task.CompletedTask; }
                }
            }
        };
    }

    /// <summary>Explains a formula in Arabic and suggests common starter formulas (fx helper). Pure text —
    /// the returned proposal, if any, only inserts the chosen formula text.</summary>
    public string ExplainFormulaAr(string? formula)
    {
        if (string.IsNullOrWhiteSpace(formula)) return "اكتب صيغة أو اختر صيغة شائعة من القائمة. مثال: =SUM(A1:A10) لجمع نطاق.";
        var f = formula.Trim();
        var fn = f.StartsWith("=") ? f[1..] : f;
        var paren = fn.IndexOf('(');
        var name = paren > 0 ? fn[..paren] : fn;
        return name.ToUpperInvariant() switch
        {
            "SUM" => "SUM: تجمع قيم نطاق الخلايا. مثال: =SUM(A1:A10)",
            "AVERAGE" => "AVERAGE: تحسب متوسط النطاق. مثال: =AVERAGE(B2:B20)",
            "COUNT" => "COUNT: تعدّ الخلايا الرقمية في النطاق. مثال: =COUNT(A:A)",
            "COUNTA" => "COUNTA: تعدّ الخلايا غير الفارغة. مثال: =COUNTA(A:A)",
            "MAX" => "MAX: أكبر قيمة في النطاق. مثال: =MAX(C1:C100)",
            "MIN" => "MIN: أصغر قيمة في النطاق. مثال: =MIN(C1:C100)",
            "IF" => "IF: تختار قيمة حسب شرط. مثال: =IF(A1>0,\"موجب\",\"صفر أو سالب\")",
            "TODAY" => "TODAY: تاريخ اليوم. مثال: =TODAY()",
            "NOW" => "NOW: التاريخ والوقت الحاليان. مثال: =NOW()",
            _ => $"الصيغة «{f}» — تحقق من اسم الدالة والأقواس، أو راجع الدوال الشائعة: SUM وAVERAGE وCOUNT وMAX وMIN وIF."
        };
    }

    public IReadOnlyList<(string LabelAr, string Formula)> CommonFormulas() =>
    [
        ("مجموع نطاق محدد", "=SUM(A1:A10)"),
        ("متوسط نطاق محدد", "=AVERAGE(A1:A10)"),
        ("عدد الخلايا الممتلئة", "=COUNT(A:A)"),
        ("أكبر قيمة", "=MAX(A1:A100)"),
        ("أصغر قيمة", "=MIN(A1:A100)"),
        ("شرط بسيط", "=IF(A1>0,\"أكبر من صفر\",\"غير موجب\")"),
        ("تاريخ اليوم", "=TODAY()"),
    ];

    private static bool ContainsAny(string text, params string[] needles) =>
        needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));
}
