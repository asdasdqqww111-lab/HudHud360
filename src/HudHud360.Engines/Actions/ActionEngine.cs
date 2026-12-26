using System.Text.Json;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Records;
using HudHud360.Engines.Rules;
using HudHud360.Engines.Tasks;

namespace HudHud360.Engines.Actions;

/// <summary>
/// Executes ordered action sequences (no code). Each step may have a condition and a StopOnError policy.
/// Data actions go through RecordService (permissions enforced there); UI actions go through IActionHost.
/// </summary>
public sealed partial class ActionEngine(SystemServices sys)
{
    /// <summary>Plain numeric constants (no leading zeros like phone numbers) are sent to plugins as JSON numbers.</summary>
    [global::System.Text.RegularExpressions.GeneratedRegex(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?$")]
    private static partial global::System.Text.RegularExpressions.Regex PluginNumber();

    public const int MaxDepth = 8;

    public Task<ActionRunResult> ExecuteAsync(IReadOnlyList<ActionStep> steps, ActionContext ctx) =>
        sys.Engine.InvokeAsync("actions",ctx.Session,()=>ExecuteCoreAsync(steps,ctx),result=>result.Success);

    private async Task<ActionRunResult> ExecuteCoreAsync(IReadOnlyList<ActionStep> steps, ActionContext ctx)
    {
        var result = new ActionRunResult();
        if (ctx.Depth > MaxDepth) { result.Success = false; result.Error = "تجاوز تداخل الإجراءات الحد المسموح (حلقة محتملة)."; return result; }
        if (ctx.ComponentKey is { } ck && !ctx.Session.CanRunAction(ck))
            return Denied(result, ctx, "الزر", ck, "ليست لديك صلاحية استخدام هذا الزر.");
        foreach (var step in steps)
        {
            var name = ActionInfo.ArabicNames.GetValueOrDefault(step.Type, step.Type.ToString());
            // enforced here (service layer) so a hidden button or a crafted call cannot bypass it; never subject to StopOnError
            var typeKey = global::HudHud360.Security.UserSession.ActionKeys.Type(step.Type);
            if (!ctx.Session.CanRunAction(typeKey)) return Denied(result, ctx, name, typeKey, $"ليست لديك صلاحية تنفيذ الإجراء «{name}».");
            try
            {
                if (!string.IsNullOrWhiteSpace(step.Condition) && !ExpressionEvaluator.EvaluateBool(step.Condition, Scope(ctx)))
                { result.Log.Add(new(DateTime.Now, name, true, "تم التخطي (الشرط غير متحقق)")); continue; }
                var (ok, msg) = await RunStepAsync(step, ctx).ConfigureAwait(false);
                result.Log.Add(new(DateTime.Now, name, ok, msg));
                if (!ok)
                {
                    if (msg == Cancelled) { result.Cancelled = true; result.Success = false; break; }
                    if (step.StopOnError) { result.Success = false; result.Error = msg; break; }
                }
            }
            catch (PermissionDeniedException ex) when (step.Type == ActionType.RunComplexOperation)
            {
                return Denied(result, ctx, name, typeKey, ex.UserMessage);
            }
            catch (HudHudException ex)
            {
                result.Log.Add(new(DateTime.Now, name, false, ex.UserMessage));
                if (step.StopOnError) { result.Success = false; result.Error = ex.UserMessage; break; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
            {
                sys.Context.Logger.LogErrorSafe(ex, $"Action {step.Type} failed");
                result.Log.Add(new(DateTime.Now, name, false, ex.Message));
                if (step.StopOnError) { result.Success = false; result.Error = ex.Message; break; }
            }
        }
        return result;
    }

    private const string Cancelled = "أُلغي التنفيذ بواسطة المستخدم";

    private ActionRunResult Denied(ActionRunResult result, ActionContext ctx, string step, string key, string message)
    {
        result.Log.Add(new(DateTime.Now, step, false, message));
        result.Success = false; result.Error = message; result.PermissionDenied = true;
        sys.Audit.Write(ctx.Session, "رفض صلاحية إجراء", ctx.Table?.Id, ctx.Table?.Name, ctx.RecordId, newValues: new { Key = key, ctx.Source }, source: "الإجراءات");
        return result;
    }

    public static IExpressionScope Scope(ActionContext ctx)
    {
        var vars = new DictionaryScope(ctx.Variables.Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value)), null, ctx.Session.UserName, ctx.Session.RoleNames);
        vars.Set("$recordId", ctx.RecordId);
        vars.Set("$selectedCount", (decimal)ctx.SelectedIds.Count);
        return ctx.Table is null ? vars : new Core.Expressions.RecordScope(ctx.Table, ctx.Record, ctx.Session.UserName, ctx.Session.RoleNames, ctx.Session.User.Attributes, vars);
    }

    private object? Eval(string? raw, ActionContext ctx) =>
        raw is null ? null : raw.StartsWith('=') ? ExpressionEvaluator.Evaluate(raw[1..], Scope(ctx)) : raw;

    private string Text(string? raw, ActionContext ctx) =>
        ctx.Table is null ? Values.Text(Eval(raw, ctx)) : RulesEngine.Interpolate(Values.Text(Eval(raw, ctx)), ctx.Table, ctx.Record, ctx.Session);

    private TableDef TableOf(ActionStep step, ActionContext ctx) =>
        (step.P("TableId") is { } tid ? sys.Context.Design.Table(tid) : ctx.Table) ?? throw new HudHudException(ErrorCategory.Validation, "لم يتم تحديد الجدول للإجراء.");

    private long RecordIdOf(ActionStep step, ActionContext ctx)
    {
        if (step.P("RecordId") is { } rid && Values.TryNumber(Eval(rid, ctx), out var n)) return (long)n;
        return ctx.RecordId ?? throw new HudHudException(ErrorCategory.Validation, "لا يوجد سجل محدد لتنفيذ الإجراء عليه.");
    }

    private Dictionary<string, object?> ValuesOf(ActionStep step, ActionContext ctx)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (step.P("Values") is { } json)
            foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []) result[k] = Eval(v, ctx);
        if (step.P("Field") is { } f) result[f] = Eval(step.P("Value"), ctx);
        return result;
    }

    /// <summary>Conditions param: JSON list of {Field, Operator, Value}; values may be expressions (=[cmbWarehouse]);
    /// a condition whose value evaluates to empty is skipped, so an unselected filter means "all" (1.5).</summary>
    internal ConditionNode? Conditions(string json, ActionContext ctx)
    {
        var parts = new List<ConditionNode>();
        foreach (var c in JsonSerializer.Deserialize<List<Dictionary<string, string>>>(json) ?? [])
        {
            if (!c.TryGetValue("Field", out var field) || string.IsNullOrWhiteSpace(field)) continue;
            var value = Eval(c.GetValueOrDefault("Value"), ctx);
            if (Values.IsEmpty(value)) continue;
            var op = Enum.TryParse<CompareOp>(c.GetValueOrDefault("Operator"), out var o) ? o : CompareOp.Equals;
            var text = value is DateTime dt ? dt.ToString("yyyy-MM-dd", global::System.Globalization.CultureInfo.InvariantCulture) : Values.Text(value);
            parts.Add(ConditionNode.Compare(field, op, text));
        }
        return parts.Count == 0 ? null : ConditionNode.All([.. parts]);
    }

    private async Task<(bool, string)> RunStepAsync(ActionStep step, ActionContext ctx)
    {
        var host = ctx.Host;
        var s = ctx.Session;
        var records = sys.Records;
        string NoHost() => "تم التخطي: الإجراء يتطلب واجهة تشغيل";
        switch (step.Type)
        {
            // ---------------- data
            case ActionType.Add:
            {
                var t = TableOf(step, ctx);
                if (step.P("FormId") is { } formId && host is not null)
                {
                    var hadDefaults = ctx.Variables.TryGetValue("Defaults", out var previous);
                    var overrides = step.P("Values") != null;
                    if (overrides)
                    {
                        var defaults = previous is IDictionary<string, object?> inherited
                            ? new Dictionary<string, object?>(inherited, StringComparer.OrdinalIgnoreCase)
                            : new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (key, value) in ValuesOf(step, ctx)) defaults[t.Field(key)?.Name ?? key] = value;
                        ctx.Variables["Defaults"] = defaults;
                    }
                    long? id;
                    try { id = await host.OpenFormAsync(formId, null, ctx).ConfigureAwait(false); }
                    finally
                    {
                        // Defaults apply only to this dialog, including on cancellation and errors.
                        if (overrides && hadDefaults) ctx.Variables["Defaults"] = previous;
                        else if (overrides) ctx.Variables.Remove("Defaults");
                    }
                    if (id is null) return (false, Cancelled);
                    ctx.RecordId = id; return (true, $"تمت إضافة السجل رقم {id}");
                }
                var r = records.Save(s, t, null, ValuesOf(step, ctx), new SaveOptions { Source = ctx.Source });
                ctx.RecordId = r.Id; ctx.Table = t; ctx.Record = sys.Context.Repository.Get(t, r.Id) ?? [];
                return (true, $"تمت إضافة السجل رقم {r.Id}");
            }
            case ActionType.Edit:
            {
                var t = TableOf(step, ctx); var id = RecordIdOf(step, ctx);
                if (step.P("FormId") is { } formId && host is not null)
                    return await host.OpenFormAsync(formId, id, ctx).ConfigureAwait(false) is null ? (false, Cancelled) : (true, "تم التعديل");
                records.Save(s, t, id, ValuesOf(step, ctx), new SaveOptions { Source = ctx.Source });
                return (true, $"تم تعديل السجل رقم {id}");
            }
            case ActionType.SetField or ActionType.ChangeStatus or ActionType.AssignUser:
            {
                var t = TableOf(step, ctx); var id = RecordIdOf(step, ctx);
                var vals = ValuesOf(step, ctx);
                if (step.Type == ActionType.AssignUser && step.P("Field") is { } af && step.P("Value") is null) vals[af] = s.UserName;
                if (vals.Count == 0) return (false, "لم يتم تحديد الحقل والقيمة.");
                records.Save(s, t, id, vals, new SaveOptions { Source = ctx.Source });
                foreach (var (k, v) in vals) ctx.Record[t.Field(k)?.Name ?? k] = v;
                return (true, $"تم تحديث {string.Join("، ", vals.Keys.Select(k => t.Field(k)?.ToString() ?? k))}");
            }
            case ActionType.Delete:
            {
                var t = TableOf(step, ctx); var id = RecordIdOf(step, ctx);
                if (step.P("Confirm") != "false" && host is not null && !await host.ConfirmAsync($"هل تريد حذف السجل رقم {id} من «{t}»؟ لا يمكن التراجع عن الحذف.").ConfigureAwait(false))
                    return (false, Cancelled);
                records.Delete(s, t, id, step.P("Reason"), ctx.Source);
                ctx.RecordId = null;
                return (true, $"تم حذف السجل رقم {id}");
            }
            case ActionType.Save:
                if (host is null) return (true, NoHost());
                return await host.SaveCurrentFormAsync().ConfigureAwait(false) ? (true, "تم الحفظ") : (false, "لم يتم الحفظ");
            case ActionType.Search:
                if (host is null) return (true, NoHost());
                await host.ApplyFilterAsync(step.P("Target"), null, Text(step.P("Text"), ctx)).ConfigureAwait(false);
                return (true, "تم البحث");
            case ActionType.Filter:
            {
                if (host is null) return (true, NoHost());
                ConditionNode? filter = null;
                if (step.P("FilterJson") is { } fj) filter = Json.Deserialize<ConditionNode>(fj);
                else if (step.P("Conditions") is { } cj) filter = Conditions(cj, ctx);
                else if (step.P("Field") is { } ff)
                    filter = ConditionNode.Compare(ff, Enum.TryParse<CompareOp>(step.P("Operator"), out var op) ? op : CompareOp.Equals, Values.Text(Eval(step.P("Value"), ctx)));
                await host.ApplyFilterAsync(step.P("Target"), filter, null).ConfigureAwait(false);
                return (true, "تم تطبيق التصفية");
            }
            case ActionType.Refresh:
                if (host is not null) await host.RefreshAsync(step.P("Target")).ConfigureAwait(false);
                return (true, "تم التحديث");
            case ActionType.Duplicate:
            {
                var t = TableOf(step, ctx);
                var newId = records.Duplicate(s, t, RecordIdOf(step, ctx));
                ctx.RecordId = newId;
                return (true, $"تم إنشاء نسخة برقم {newId}");
            }
            case ActionType.Archive:
                records.SetArchived(s, TableOf(step, ctx), RecordIdOf(step, ctx), true, ctx.Source); return (true, "تمت الأرشفة");
            case ActionType.Restore:
                records.SetArchived(s, TableOf(step, ctx), RecordIdOf(step, ctx), false, ctx.Source); return (true, "تمت الاستعادة من الأرشيف");
            case ActionType.BulkUpdate:
            {
                var t = TableOf(step, ctx);
                if (ctx.SelectedIds.Count == 0) return (false, "لم يتم تحديد سجلات.");
                if (host is not null && !await host.ConfirmAsync($"سيتم تحديث {ctx.SelectedIds.Count} سجل. متابعة؟").ConfigureAwait(false)) return (false, Cancelled);
                var n = records.BulkUpdate(s, t, ctx.SelectedIds, step.P("Field") ?? throw new HudHudException(ErrorCategory.Validation, "حدد الحقل."), Eval(step.P("Value"), ctx));
                return (true, $"تم تحديث {n} سجل");
            }
            case ActionType.SetVariable:
                ctx.Variables[step.P("Name") ?? "var"] = Eval(step.P("Value"), ctx);
                return (true, $"تم تعيين المتغير {step.P("Name")}");
            // ---------------- navigation
            case ActionType.OpenScreen or ActionType.OpenDialog or ActionType.OpenTab:
                if (host is null) return (true, NoHost());
                var screenId = step.P("ScreenId") ?? throw new HudHudException(ErrorCategory.Validation, "حدد الشاشة.");
                if (!s.CanSeeScreen(screenId)) throw s.Deny("ليست لديك صلاحية فتح هذه الشاشة.");
                await host.OpenScreenAsync(screenId, step.Type == ActionType.OpenDialog, step.Type == ActionType.OpenTab, ctx).ConfigureAwait(false);
                return (true, "تم فتح الشاشة");
            case ActionType.OpenForm or ActionType.OpenRecord:
            {
                if (host is null) return (true, NoHost());
                var formId = step.P("FormId") ?? sys.Context.Design.Forms.FirstOrDefault(f => f.TableId == TableOf(step, ctx).Id)?.Id ?? throw new HudHudException(ErrorCategory.Validation, "لا يوجد نموذج لهذا الجدول.");
                long? rid = step.Type == ActionType.OpenRecord || step.P("Mode") == "edit" ? RecordIdOf(step, ctx) : null;
                var res = await host.OpenFormAsync(formId, rid, ctx).ConfigureAwait(false);
                return res is null ? (false, Cancelled) : (true, "تم");
            }
            case ActionType.CloseScreen:
                if (host is not null) await host.CloseScreenAsync().ConfigureAwait(false); return (true, "تم الإغلاق");
            case ActionType.NavigateBack:
                if (host is not null) await host.NavigateBackAsync().ConfigureAwait(false); return (true, "رجوع");
            // ---------------- files
            case ActionType.AttachFile:
            {
                if (host is null) return (true, NoHost());
                var t = TableOf(step, ctx); var id = RecordIdOf(step, ctx);
                var path = await host.PickOpenFileAsync("اختر ملفاً لإرفاقه", "كل الملفات|*.*").ConfigureAwait(false);
                if (path is null) return (false, Cancelled);
                var a = sys.Attachments.Add(s, path, t.Id, id, step.P("FieldId"));
                return (true, $"تم إرفاق {a.FileName}");
            }
            case ActionType.OpenAttachment:
            {
                if (host is null) return (true, NoHost());
                var attId = step.P("AttachmentId") ?? (ctx.Table is not null && ctx.RecordId is not null ? sys.Attachments.ForRecord(s, ctx.Table.Id, ctx.RecordId.Value).FirstOrDefault()?.Id : null);
                if (attId is null) return (false, "لا يوجد مرفق.");
                await host.OpenFileAsync(sys.Attachments.Open(s, attId)).ConfigureAwait(false);
                return (true, "تم فتح المرفق");
            }
            case ActionType.ExportPdf or ActionType.ExportXlsx or ActionType.ExportCsv:
            {
                var exporter = sys.Exporter ?? throw new HudHudException(ErrorCategory.Unexpected, "خدمة التصدير غير متاحة.");
                var format = step.Type switch { ActionType.ExportPdf => "pdf", ActionType.ExportXlsx => "xlsx", _ => "csv" };
                var defaultName = $"{(step.P("ReportId") is { } rpt ? sys.Context.Design.Report(rpt)?.Name : TableOf(step, ctx).Name) ?? "export"}_{DateTime.Now:yyyyMMdd_HHmm}.{format}";
                var path = step.P("Path") ?? (host is null ? Path.Combine(sys.Context.Paths.Exports, defaultName) : await host.PickSaveFileAsync("حفظ الملف المصدَّر", defaultName, $"{format.ToUpperInvariant()}|*.{format}").ConfigureAwait(false));
                if (path is null) return (false, Cancelled);
                var outPath = step.P("ReportId") is { } reportId ? exporter.ExportReport(s, reportId, format, path) : exporter.ExportTable(s, TableOf(step, ctx), format, path);
                if (host is not null && step.P("OpenAfter") != "false") await host.OpenFileAsync(outPath).ConfigureAwait(false);
                return (true, $"تم التصدير إلى {outPath}");
            }
            case ActionType.Print:
                if (host is null) return (true, NoHost());
                await host.PrintReportAsync(step.P("ReportId") ?? throw new HudHudException(ErrorCategory.Validation, "حدد التقرير."), null).ConfigureAwait(false);
                return (true, "تم إرسال التقرير للطباعة");
            case ActionType.ImportData:
                if (host is null) return (true, NoHost());
                await host.OpenImportAsync(TableOf(step, ctx)).ConfigureAwait(false);
                return (true, "تم فتح معالج الاستيراد");
            // ---------------- operational
            case ActionType.Calculate:
            {
                var value = ExpressionEvaluator.Evaluate(step.P("Expression") ?? throw new HudHudException(ErrorCategory.Validation, "حدد المعادلة."), Scope(ctx));
                if (step.P("Variable") is { } v) ctx.Variables[v] = value;
                if (step.P("Field") is { } f && ctx.Table is not null && ctx.RecordId is not null)
                    records.Save(s, ctx.Table, ctx.RecordId.Value, new Dictionary<string, object?> { [f] = value }, new SaveOptions { Source = ctx.Source });
                return (true, $"الناتج: {Values.Text(value)}");
            }
            case ActionType.Validate:
            {
                var ok = ExpressionEvaluator.EvaluateBool(step.P("Expression") ?? "true", Scope(ctx));
                return ok ? (true, "التحقق ناجح") : (false, Text(step.P("Message") ?? "فشل التحقق.", ctx));
            }
            case ActionType.Confirm:
                if (host is null) return (true, NoHost());
                return await host.ConfirmAsync(Text(step.P("Message") ?? "هل تريد المتابعة؟", ctx)).ConfigureAwait(false) ? (true, "تم التأكيد") : (false, Cancelled);
            case ActionType.ShowMessage:
            {
                var msg = Text(step.P("Message"), ctx);
                if (host is not null) await host.ShowMessageAsync(Text(step.P("Title") ?? "رسالة", ctx), msg, step.P("Kind") == "error").ConfigureAwait(false);
                return (true, msg);
            }
            case ActionType.SendNotification:
            {
                var title = Text(step.P("Title") ?? "إشعار", ctx);
                var body = Text(step.P("Body"), ctx);
                var userIds = new List<string?>();
                if (step.P("UserName") is { } un) userIds.Add(sys.Users.FindUser(un)?.Id);
                if (step.P("RoleName") is { } rn && sys.Users.FindRole(rn) is { } role) userIds.AddRange(sys.Users.Users().Where(u => u.RoleIds.Contains(role.Id)).Select(u => (string?)u.Id));
                if (userIds.Count == 0) userIds.Add(null);
                foreach (var uid in userIds.Distinct()) sys.Notifications.Send(step.P("Category") ?? Notifications.NotificationCategories.Automation, title, body, uid, step.P("Important") == "true", ctx.Table?.Id, ctx.RecordId);
                return (true, $"تم إرسال الإشعار: {title}");
            }
            case ActionType.CreateTask:
            {
                var task = new TaskItem
                {
                    Title = Text(step.P("Title") ?? "مهمة", ctx), Description = Text(step.P("Description"), ctx), Priority = step.P("Priority"),
                    AssigneeUserId = step.P("UserName") is { } un ? sys.Users.FindUser(un)?.Id : null,
                    AssigneeRoleId = step.P("RoleName") is { } rn ? sys.Users.FindRole(rn)?.Id : null,
                    DueAt = step.P("DueDays") is { } dd && int.TryParse(dd, out var days) ? DateTime.Now.AddDays(days).ToString("yyyy-MM-dd HH:mm:ss") : null,
                    TableId = ctx.Table?.Id, RecordId = ctx.RecordId
                };
                var levels = step.P("ApprovalRoles") is { } ar
                    ? ar.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select((r, i) => new ApprovalLevel { Title = $"المستوى {i + 1}", RoleId = sys.Users.FindRole(r)?.Id }).ToList()
                    : null;
                var created = sys.Tasks.Create(s, task, levels);
                ctx.TaskId = created.Id;
                return (true, $"تم إنشاء المهمة رقم {created.Id}");
            }
            case ActionType.Approve or ActionType.Reject or ActionType.ReturnForCorrection:
            {
                var note = Text(step.P("Comment"), ctx);
                if (ctx.TaskId is { } taskId)
                {
                    if (step.Type == ActionType.Approve) sys.Tasks.Approve(s, taskId, note);
                    else if (step.Type == ActionType.Reject) sys.Tasks.Reject(s, taskId, note);
                    else sys.Tasks.ReturnForCorrection(s, taskId, note);
                    return (true, "تم تسجيل القرار على المهمة");
                }
                var t = TableOf(step, ctx); var id = RecordIdOf(step, ctx);
                s.Demand(t.Id, step.Type == ActionType.Reject || step.Type == ActionType.ReturnForCorrection ? TablePermission.Reject : TablePermission.Approve, t.ToString());
                var field = step.P("Field") ?? throw new HudHudException(ErrorCategory.Validation, "حدد حقل الحالة الذي يُحدَّث عند القرار.");
                var value = step.P("Value") ?? (step.Type == ActionType.Approve ? "معتمد" : step.Type == ActionType.Reject ? "مرفوض" : "مُرجع للتعديل");
                records.Save(s, t, id, new Dictionary<string, object?> { [field] = value }, new SaveOptions { Source = ActionInfo.ArabicNames[step.Type], Reason = note });
                return (true, $"تم: {value}");
            }
            case ActionType.Backup:
                s.Demand(SystemPermission.Backup);
                if (host is null) return (true, NoHost());
                var bp = await host.RunBackupAsync().ConfigureAwait(false);
                return bp is null ? (false, "لم تكتمل النسخة الاحتياطية") : (true, $"تم إنشاء نسخة احتياطية: {bp}");
            case ActionType.RestoreBackup:
                s.Demand(SystemPermission.Restore);
                if (host is null) return (true, NoHost());
                await host.RunRestoreAsync().ConfigureAwait(false);
                return (true, "تم فتح أداة الاستعادة");
            case ActionType.WriteAudit:
                sys.Audit.Write(s, step.P("Operation") ?? "حدث مخصص", ctx.Table?.Id, ctx.Table?.Name, ctx.RecordId, newValues: Text(step.P("Details"), ctx), source: ctx.Source);
                return (true, "تم تسجيل الحدث في سجل التدقيق");
            case ActionType.RunWorkflow:
            {
                var wf = sys.Context.Design.Workflow(step.P("WorkflowId")) ?? throw new HudHudException(ErrorCategory.NotFound, "سير العمل غير موجود.");
                var runId = await sys.Workflows.StartManualAsync(wf, ctx.Table, ctx.RecordId, s).ConfigureAwait(false);
                return (true, runId is null ? "لم يبدأ سير العمل (مكرر أو معطل)" : $"بدأ سير العمل (تشغيل رقم {runId})");
            }
            case ActionType.RunComplexOperation:
                return await ExecuteOperationAsync(step, ctx).ConfigureAwait(false);
            case ActionType.RunBlockGraph:
            {
                var g = sys.Context.Design.BlockGraph(step.P("GraphId")) ?? throw new HudHudException(ErrorCategory.NotFound, "مخطط الكتل غير موجود.");
                var r = await sys.Blocks.RunAsync(g, new Blocks.BlockRunContext { Session = s, Host = host, Table = ctx.Table, RecordId = ctx.RecordId, Record = ctx.Record, Depth = ctx.Depth + 1 }).ConfigureAwait(false);
                return (r.Success, r.Success ? "تم تنفيذ مخطط الكتل" : r.Error ?? "فشل تنفيذ مخطط الكتل");
            }
            case ActionType.RunPluginFunction:
            {
                var invoker = sys.PluginInvoker ?? throw new HudHudException(ErrorCategory.Validation, "تشغيل دوال الإضافات غير متاح في هذه البيئة.");
                var pluginId = step.P("Plugin") ?? throw new HudHudException(ErrorCategory.Validation, "حدد الإضافة.");
                var fn = step.P("Function") ?? throw new HudHudException(ErrorCategory.Validation, "حدد الدالة.");
                // only evaluated values cross the process boundary — never sessions, records or connections
                var args = new global::System.Text.Json.Nodes.JsonObject();
                foreach (var line in (step.P("Args") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var eq = line.IndexOf('=');
                    if (eq <= 0) throw new HudHudException(ErrorCategory.Validation, $"سطر معاملات غير صالح: {line}");
                    var v = Eval(line[(eq + 1)..].Trim(), ctx);
                    args[line[..eq].Trim()] = v switch
                    {
                        null => null,
                        bool b => global::System.Text.Json.Nodes.JsonValue.Create(b),
                        _ when Values.TryNumber(v, out var num) && (v is not string sv || PluginNumber().IsMatch(sv)) => global::System.Text.Json.Nodes.JsonValue.Create(num),
                        _ => global::System.Text.Json.Nodes.JsonValue.Create(Values.Text(v))
                    };
                }
                var node = await invoker.InvokeAsync(pluginId, fn, args).ConfigureAwait(false);
                object? result = node is global::System.Text.Json.Nodes.JsonValue jv
                    ? (jv.TryGetValue<decimal>(out var d) ? d : jv.TryGetValue<bool>(out var bb) ? bb : jv.TryGetValue<string>(out var str) ? str : jv.ToJsonString())
                    : node?.ToJsonString();
                if (step.P("Variable") is { } varName) ctx.Variables[varName] = result;
                if (step.P("Field") is { } f && ctx.Table is not null && ctx.RecordId is not null)
                    records.Save(s, ctx.Table, ctx.RecordId.Value, new Dictionary<string, object?> { [f] = result }, new SaveOptions { Source = ctx.Source });
                return (true, $"ناتج الإضافة: {Values.Text(result)}");
            }
            // ---------------- warehouse module (all rules and rights enforced inside InventoryService)
            case ActionType.InventorySubmit or ActionType.InventoryApprove or ActionType.InventoryReject or ActionType.InventoryPost
                or ActionType.InventoryReverse or ActionType.InventoryCancel or ActionType.InventoryReopen:
            {
                var inv = sys.Inventory;
                var id = RecordIdOf(step, ctx);
                var reason = step.P("Reason") is { } rr ? Text(rr, ctx) : null;
                if (step.Type is ActionType.InventoryPost or ActionType.InventoryReverse && host is not null && step.P("Confirm") != "false"
                    && !await host.ConfirmAsync(step.Type == ActionType.InventoryPost
                        ? "ترحيل المستند سيُنشئ حركات مخزون نهائية لا تُعدَّل (التصحيح بالعكس أو التسوية). متابعة؟"
                        : "سيُنشأ قيد عكسي لكل حركات المستند وتتغير حالته إلى «معكوس». متابعة؟").ConfigureAwait(false))
                    return (false, Cancelled);
                switch (step.Type)
                {
                    case ActionType.InventorySubmit: inv.Submit(s, id); return (true, "أُرسل المستند للاعتماد");
                    case ActionType.InventoryApprove: inv.Approve(s, id); return (true, "اعتُمد المستند");
                    case ActionType.InventoryReject: inv.Reject(s, id, reason); return (true, "رُفض المستند");
                    case ActionType.InventoryCancel: inv.Cancel(s, id, reason); return (true, "أُلغي المستند");
                    case ActionType.InventoryReopen: inv.Reopen(s, id); return (true, "أُعيد المستند إلى مسودة");
                    case ActionType.InventoryPost:
                        var pr = inv.Post(s, id);
                        return (true, $"رُحّل المستند {pr.DocumentNumber}: {pr.MovementIds.Count} حركة" + (pr.SkippedZeroLines > 0 ? $"، و{pr.SkippedZeroLines} بنداً بكمية صفر بلا أثر" : ""));
                    default:
                        var rv = inv.Reverse(s, id, reason);
                        return (true, $"عُكس المستند {rv.DocumentNumber}: {rv.MovementIds.Count} حركة عكسية");
                }
            }
            case ActionType.InventoryLoadCount:
                return (true, $"حُمّل الرصيد الدفتري لـ {sys.Inventory.LoadCount(s, RecordIdOf(step, ctx), step.P("OnlyWithMovements") == "true")} صنفاً");
            case ActionType.InventorySubmitCount: sys.Inventory.SubmitCount(s, RecordIdOf(step, ctx)); return (true, "أُرسل الجرد للاعتماد");
            case ActionType.InventoryApproveCount: sys.Inventory.ApproveCount(s, RecordIdOf(step, ctx)); return (true, "اعتُمد الجرد (لا تتغير الأرصدة إلا بترحيل التسوية)");
            case ActionType.InventoryRejectCount: sys.Inventory.RejectCount(s, RecordIdOf(step, ctx)); return (true, "رُفض الجرد");
            case ActionType.InventoryAdjustFromCount:
            {
                var docId = sys.Inventory.AdjustFromCount(s, RecordIdOf(step, ctx));
                ctx.Variables["$adjustmentId"] = (decimal)docId;
                return (true, $"أُنشئ مستند تسوية مسودة رقم {sys.Inventory.Document(docId)["DocumentNumber"]}");
            }
            case ActionType.InventoryItemCard:
            {
                var itemId = step.P("ItemId") is { } iid && Values.TryNumber(Eval(iid, ctx), out var itn) ? (long)itn : RecordIdOf(step, ctx);
                long? wh = step.P("WarehouseId") is { } wid && Values.TryNumber(Eval(wid, ctx), out var whn) && whn > 0 ? (long)whn : null;
                DateTime? from = step.P("From") is { } fr && Values.TryDate(Eval(fr, ctx), out var fd) ? fd : null;
                DateTime? to = step.P("To") is { } tt && Values.TryDate(Eval(tt, ctx), out var td) ? td : null;
                var format = (step.P("Format") ?? "pdf").ToLowerInvariant();
                if (format is not ("pdf" or "xlsx" or "csv")) return (false, "صيغة كرت الصنف يجب أن تكون pdf أو xlsx أو csv.");
                var card = sys.Inventory.ItemCard(s, itemId, wh, from, to);
                var defaultName = $"ItemCard_{itemId}_{DateTime.Now:yyyyMMdd_HHmm}.{format}";
                var path = step.P("Path") ?? (host is null ? Path.Combine(sys.Context.Paths.Exports, defaultName) : await host.PickSaveFileAsync("حفظ كرت الصنف", defaultName, $"{format.ToUpperInvariant()}|*.{format}").ConfigureAwait(false));
                if (path is null) return (false, Cancelled);
                var outPath = sys.Inventory.ExportItemCard(s, card, format, path);
                if (host is not null && step.P("OpenAfter") != "false") await host.OpenFileAsync(outPath).ConfigureAwait(false);
                return (true, $"كرت الصنف: {card.Rows.Count} حركة، الرصيد {card.Closing:0.######} — {outPath}");
            }
            case ActionType.InventoryRebuild:
            {
                var diffs = sys.Inventory.Rebuild(s, apply: step.P("Apply") != "false");
                return (true, diffs.Count == 0 ? "الأرصدة مطابقة للحركات" : $"{(step.P("Apply") != "false" ? "صُحّح" : "وُجد")} {diffs.Count} رصيداً غير مطابق");
            }
            case ActionType.InventoryIntegrityCheck:
            {
                var rep = sys.Inventory.IntegrityCheck(s);
                var text = rep.Healthy ? $"اجتاز {rep.Checks.Count} فحصاً دون مشكلات." : $"{rep.Problems.Count} مشكلة:\n" + string.Join("\n", rep.Problems.Take(30));
                if (host is not null) await host.ShowMessageAsync("فحص سلامة المخزون", text, !rep.Healthy).ConfigureAwait(false);
                return (rep.Healthy, text);
            }
            // ---------------- HudHud Warehouse template (atomic movement save/update/cancel + item card)
            case ActionType.WarehouseInbound or ActionType.WarehouseOutbound:
            {
                var type = step.Type == ActionType.WarehouseInbound ? "وارد" : "صادر";
                var mvt = sys.Context.Design.Table("StockMovements");
                if (mvt is null) return (false, "هذا النظام لا يحتوي جدول الحركات.");
                var values = new Dictionary<string, object?>(ctx.Record, StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in ValuesOf(step, ctx)) values[k] = v;
                if (!values.TryGetValue("MovementType", out _)) values["MovementType"] = type;
                var r = sys.Warehouse.Save(s, values, type);
                return (true, $"حُفظت حركة {type} (الرصيد بعد الحركة: {r.BalanceAfter:0.######})");
            }
            case ActionType.WarehouseEditMovement:
            {
                var id = RecordIdOf(step, ctx);
                var values = new Dictionary<string, object?>(ctx.Record, StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in ValuesOf(step, ctx)) values[k] = v;
                var r = sys.Warehouse.Update(s, id, values);
                return (true, $"عُدّلت الحركة (تغيّر الرصيد: {r.Delta:+0.######;-0.######;0} → الرصيد {r.BalanceAfter:0.######})");
            }
            case ActionType.WarehouseCancel:
            {
                var id = RecordIdOf(step, ctx);
                var reason = step.P("Reason") is { } rr ? Text(rr, ctx) : null;
                sys.Warehouse.Cancel(s, id, reason);
                return (true, "أُلغيت الحركة وعُكس أثرها على الرصيد (مُسجَّلة في التدقيق).");
            }
            case ActionType.WarehouseItemCard:
            {
                var itemId = step.P("ItemId") is { } iid && Values.TryNumber(Eval(iid, ctx), out var itn) ? (long)itn : RecordIdOf(step, ctx);
                DateTime? from = step.P("From") is { } fr && Values.TryDate(Eval(fr, ctx), out var fd) ? fd : null;
                DateTime? to = step.P("To") is { } tt && Values.TryDate(Eval(tt, ctx), out var td) ? td : null;
                var format = (step.P("Format") ?? "pdf").ToLowerInvariant();
                if (format is not ("pdf" or "xlsx" or "csv")) return (false, "صيغة كشف الصنف يجب أن تكون pdf أو xlsx أو csv.");
                var defaultName = $"ItemCard_{itemId}_{DateTime.Now:yyyyMMdd_HHmm}.{format}";
                var path = step.P("Path") ?? (host is null ? Path.Combine(sys.Context.Paths.Exports, defaultName) : await host.PickSaveFileAsync("حفظ كشف الصنف", defaultName, $"{format.ToUpperInvariant()}|*.{format}").ConfigureAwait(false));
                if (path is null) return (false, Cancelled);
                var outPath = sys.Warehouse.ExportItemCard(s, itemId, from, to, format, path);
                if (host is not null && step.P("OpenAfter") != "false") await host.OpenFileAsync(outPath).ConfigureAwait(false);
                return (true, $"كشف الصنف: {sys.Warehouse.Movements(s, itemId, from, to).Count} حركة — {outPath}");
            }
            case ActionType.WarehouseExportBalances:
            {
                var format = (step.P("Format") ?? "pdf").ToLowerInvariant();
                if (format is not ("pdf" or "xlsx" or "csv")) return (false, "صيغة أرصدة المخزون يجب أن تكون pdf أو xlsx أو csv.");
                var defaultName = $"Balances_{DateTime.Now:yyyyMMdd_HHmm}.{format}";
                var path = step.P("Path") ?? (host is null ? Path.Combine(sys.Context.Paths.Exports, defaultName) : await host.PickSaveFileAsync("حفظ أرصدة المخزون", defaultName, $"{format.ToUpperInvariant()}|*.{format}").ConfigureAwait(false));
                if (path is null) return (false, Cancelled);
                var outPath = sys.Warehouse.ExportBalances(s, format, path);
                if (host is not null && step.P("OpenAfter") != "false") await host.OpenFileAsync(outPath).ConfigureAwait(false);
                return (true, $"أرصدة المخزون: {sys.Warehouse.Balances(s).Count} صنفاً — {outPath}");
            }
            default:
                return (false, $"إجراء غير مدعوم: {step.Type}");
        }
    }
}

internal static class LogExt
{
    public static void LogErrorSafe(this Microsoft.Extensions.Logging.ILogger logger, Exception ex, string message) =>
        Microsoft.Extensions.Logging.LoggerExtensions.LogError(logger, ex, "{Message}", message);
}
