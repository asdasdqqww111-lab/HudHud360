using System.Collections;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Records;
using HudHud360.Engines.Rules;
using HudHud360.Engines.Transactions;
using HudHud360.Security;
using K = HudHud360.Domain.Logic.OperationKind;

namespace HudHud360.Engines.Operations;

public sealed partial class ComplexOperationsEngine
{
    private static QueryDef? SavedQuery(RunState run, OperationNode n) => run.Sys.Context.Design.Queries.FirstOrDefault(q => q.Id == n.Reference);

    private static void Authorize(RunState run, OperationNode n)
    {
        if (n.Kind == K.ExportExcel)
        {
            // Exporting a table to Excel reads every visible field: require the Export permission explicitly.
            var targetTable = run.Sys.Records.Table(n.Reference);
            run.Session.Demand(targetTable.Id, TablePermission.Export, targetTable.ToString());
            return;
        }
        if (n.Kind is K.CreateWord or K.CreatePresentation)
        {
            // Generated documents are system Office output: require the office:view action permission.
            run.Session.DemandAction(UserSession.ActionKeys.OfficeView, "إنشاء ملفات المكتب من العمليات");
            return;
        }
        if (n.Kind is not (K.Query or K.Read or K.Rules or K.Create or K.Update or K.Delete)) return;
        if (n.Kind == K.Query && SavedQuery(run, n) != null) return; // QueryService checks every table and field.
        var session = run.Session;
        var targetTable = run.Sys.Records.Table(n.Reference);
        if (n.Kind != K.Create) session.Demand(targetTable.Id, TablePermission.View, targetTable.ToString());
        if (Writes(n.Kind)) session.Demand(targetTable.Id, n.Kind switch
        {
            K.Create => TablePermission.Add, K.Update => TablePermission.Edit, _ => TablePermission.Delete
        }, targetTable.ToString());
        foreach (var key in n.Bindings.Keys)
        {
            var field = targetTable.Field(key) ?? throw Invalid("الحقل المرتبط غير موجود.");
            var access = session.FieldAccessFor(targetTable.Id, field.Id);
            if (access == FieldAccess.Hidden || Writes(n.Kind) && access != FieldAccess.Edit)
                throw session.Deny($"لا تملك الصلاحية المطلوبة للحقل «{field}».");
        }
    }

    private static List<object?> QueryRows(RunState run, QueryDef definition, int limit)
    {
        var query = Json.DeepClone(definition);
        query.Limit = Math.Min(query.Limit > 0 ? query.Limit : 1000, limit);
        if (query.Columns.Count > 256 || query.Joins.Count > 32) throw Limit();
        // QueryService applies role filters. Refuse a join if a module imposes an additional record read scope.
        foreach (var tableId in query.Joins.Select(j => j.TableId).Append(query.TableId))
        {
            var table = run.Sys.Records.Table(tableId);
            if (run.Sys.Records.ReadScopes.Any(scope => scope.ReadFilter(run.Session, table) != null))
                throw new PermissionDeniedException("استخدم قراءة الجدول لتطبيق نطاق السجلات المخصص.");
        }
        var aliases = query.Joins.ToDictionary(j => j.Alias, j => j.TableId);
        aliases["t"] = query.TableId;
        foreach (var (alias, filter) in query.Filters)
        {
            if (!aliases.TryGetValue(alias, out var tableId)) throw Invalid("مرجع جدول غير صالح في شرط الاستعلام.");
            var table = run.Sys.Records.Table(tableId);
            void CheckOperand(ConditionNode node)
            {
                // The visual query service checks the left operand. Also protect field-to-field comparisons.
                if (node.RightKind == OperandKind.Field && node.Value != null && table.Field(node.Value) is { } f &&
                    (f.Type is FieldType.Secret or FieldType.Signature || run.Session.FieldAccessFor(table.Id, f.Id) == FieldAccess.Hidden))
                    throw new PermissionDeniedException("غير مسموح باستخدام الحقل في المقارنة.");
                foreach (var child in node.Children) CheckOperand(child);
            }
            CheckOperand(filter);
        }
        var result = run.Sys.Queries.Run(run.Session, query);
        if (result.Truncated) throw Limit(); // Never compute a financial result on a silently partial dataset.
        var rows = new List<object?>();
        foreach (var row in result.Rows)
        {
            var record = new Dictionary<string, object?>(Names);
            for (var i = 0; i < row.Length; i++)
            {
                string name = result.Columns[i];
                var alias = name.StartsWith("t.", StringComparison.Ordinal) ? name[2..] : name.Replace('.', '_');
                if (!record.TryAdd(alias, row[i])) record.Add($"c{i}", row[i]);
                if (query.Columns[i].Caption is { Length: > 0 } caption) record.TryAdd(caption, row[i]);
            }
            rows.Add(record);
        }
        return rows;
    }

    private sealed partial class Invocation
    {
        private void Data(OperationNode n)
        {
            if (n.Kind == K.Query && SavedQuery(run, n) is { } query)
            {
                if (run.Tx?.OperationCount > 0) throw Invalid("شغّل الاستعلام المحفوظ قبل الكتابة، أو استخدم قراءة الجدول لرؤية تعديلات المعاملة.");
                Set(n.Target, run.Queries.TryGetValue(query.Id, out var snapshot) ? snapshot : QueryRows(run, query, _op.MaxRows));
                return;
            }
            var table = run.Sys.Records.Table(n.Reference);
            var session = run.Session;
            long Id() => Integer(Eval(n.Expression)) is > 0 and var id ? id : throw Invalid("حدّد رقم سجل موجباً.");
            var options = new SaveOptions { Source = Source };
            if (Writes(n.Kind) && run.Tx!.OperationCount >= run.MaxRows) throw Limit();
            Dictionary<string, object?> WriteValues() => (Dictionary<string, object?>)run.RetainedData.Copy(Bind(n))!;
            switch (n.Kind)
            {
                case K.Query:
                case K.Read when Blank(n.Expression): Set(n.Target, ListRows(table)); break;
                case K.Read:
                    var current = Get(table, Id());
                    // Field variables can also be supplied by a form host. On single-record reads,
                    // bind only visible fields of the same name/id, never the unpresented repository row.
                    foreach (var variable in _declarations.Values.Where(v => v.Scope == OperationScope.Field))
                        if (table.Field(variable.Name) is { } field)
                        {
                            if (!current.TryGetValue(field.Name, out var value)) throw new PermissionDeniedException("حقل الربط غير متاح للقراءة.");
                            Set(variable.Name, value);
                        }
                    Set(n.Target, current);
                    break;
                case K.Rules:
                    var record = Blank(n.Expression) ? new Dictionary<string, object?>(Names) :
                        new Dictionary<string, object?>(Eval(n.Expression) as Dictionary<string, object?> ?? throw Invalid("مرر سجل القاعدة كقاموس."), Names);
                    foreach (var (field, value) in Bind(n)) record[table.Field(field)!.Name] = value;
                    var outcome = run.Sys.Rules.Evaluate(table, record, RuleTrigger.BeforeSave, session);
                    if (outcome.BlockSaveMessages.Count + outcome.Errors.Count > 0) throw Invalid("لم يجتز السجل قواعد الأعمال؛ راجع الحقول والشروط.");
                    if (!Blank(n.Target)) Set(n.Target, Visible(table, record));
                    break;
                case K.Create:
                    var created = run.Tx!.Save(table, WriteValues(), options);
                    if (!Blank(n.Target)) Set(n.Target, created);
                    break;
                case K.Update:
                    var id = Id();
                    var old = Get(table, id); // TxScope checks table rights, but does not check record scope itself.
                    options.ExpectedVersion = Integer(old[SystemColumns.Version]);
                    run.Tx!.Update(table, id, WriteValues(), options);
                    if (!Blank(n.Target)) Set(n.Target, id);
                    break;
                case K.Delete:
                    var deleted = Id();
                    Get(table, deleted);
                    run.Tx!.Delete(table, deleted, Source);
                    if (!Blank(n.Target)) Set(n.Target, deleted);
                    break;
                default: throw Invalid("عقدة بيانات غير مدعومة.");
            }
        }

        private Dictionary<string, object?> Visible(TableDef table, Dictionary<string, object?> row)
        {
            foreach (var key in row.Keys.ToArray())
            {
                if (SystemColumns.All.Contains(key, Names)) continue;
                var f = table.Field(key);
                if (f == null || f.Type is FieldType.Signature or FieldType.Secret || run.Session.FieldAccessFor(table.Id, f.Id) == FieldAccess.Hidden)
                    row.Remove(key); // includes implicit lookup display strings
                else if (f.Type is FieldType.Money or FieldType.Percent or FieldType.Decimal && row[key] is double real)
                    row[key] = Values.Number(real); // SQLite stores these as REAL; evaluate with the platform's decimal semantics.
                else if (f.Type == FieldType.Boolean && row[key] is long flag) row[key] = flag != 0;
            }
            return row;
        }

        private Dictionary<string, object?>? Pending(TableDef table, TxOperation op)
        {
            if (op.Kind == TxOperationKind.Delete) return null;
            var session = run.Session;
            var scope = RulesEngine.Scope(table, op.Saved, session);
            if (!ConditionEvaluator.Evaluate(session.RecordFilter(table.Id, id => table.Field(id)?.Name), scope) ||
                run.Sys.Records.ReadScopes.Any(r => !ConditionEvaluator.Evaluate(r.ReadFilter(session, table), scope))) return null;
            var copy = new Dictionary<string, object?>(op.Saved, Names);
            run.Sys.Records.Present(session, table, copy);
            return Visible(table, copy);
        }

        private Dictionary<string, object?> Get(TableDef table, long id)
        {
            var pending = run.Tx?.Operations.LastOrDefault(x => x.Table.Id == table.Id && x.Id == id);
            var row = pending == null ? run.Sys.Records.Get(run.Session, table, id) : Pending(table, pending);
            if (row == null) throw new HudHudException(ErrorCategory.NotFound, "السجل غير متاح. راجع معرّفه ونطاق الوصول.");
            return Visible(table, row);
        }

        private List<object?> ListRows(TableDef table)
        {
            var page = run.Sys.Records.List(run.Session, new RecordQuery { Table = table, IncludeLookups = false, IncludeDrafts = false, Limit = _op.MaxRows });
            if (page.Total > _op.MaxRows) throw Limit();
            var rows = page.Rows.ToDictionary(r => Integer(r[SystemColumns.Id]), r => Visible(table, r));
            if (run.Tx != null)
                foreach (var op in run.Tx.Operations.Where(x => x.Table.Id == table.Id))
                {
                    var row = Pending(table, op);
                    if (row == null || Values.Truthy(row[SystemColumns.Archived]) || Values.Truthy(row[SystemColumns.Draft])) rows.Remove(op.Id);
                    else rows[op.Id] = row;
                }
            return rows.OrderByDescending(x => x.Key).Select(x => (object?)x.Value).ToList();
        }

        private void Transform(OperationNode n, CancellationToken ct)
        {
            var rows = Items(Eval(ReferenceExpression(n.Reference)));
            if (n.Kind == K.Merge)
            {
                var first = Items(Eval(n.Expression));
                if (first.Count + rows.Count > _op.MaxRows) throw Limit();
                Set(n.Target, first.Cast<object?>().Concat(rows.Cast<object?>()).ToList());
                return;
            }
            var scope = new Dictionary<string, object?>(_vars, Names);
            var result = new List<(object? Key, object? Value)>();
            for (var i = 0; i < rows.Count; i++)
            {
                run.Check(ct);
                scope["Item"] = rows[i]; scope["Index"] = (long)i;
                var value = n.Kind == K.Map && n.Bindings.Count > 0 ? Bind(n, scope) : Eval(n.Expression, scope);
                switch (n.Kind)
                {
                    case K.Filter: if (Condition(value)) result.Add((null, rows[i])); break;
                    case K.Map: result.Add((null, _budget.Copy(value))); break;
                    default:
                        if (value is IList or IDictionary) throw Invalid("استخدم مفتاح فرز أو تجميع مفرداً.");
                        result.Add((_budget.Copy(value), rows[i])); break;
                }
            }
            if (n.Kind == K.Group)
                Set(n.Target, result.GroupBy(x => x.Key).Select(g => new Dictionary<string, object?>(Names)
                    { ["Key"] = g.Key, ["Count"] = g.Count(), ["Items"] = g.Select(x => x.Value).ToList() }).ToList());
            else
            {
                if (n.Kind == K.Sort) result = result.OrderBy(x => x.Key, Comparer<object?>.Create((a, b) => Values.Compare(a, b) ?? 0)).ToList();
                Set(n.Target, result.Select(x => x.Value).ToList());
            }
        }
    }
}
