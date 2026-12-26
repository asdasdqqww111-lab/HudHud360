using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.System;
using HudHud360.Engines.Records;
using HudHud360.Security;

namespace HudHud360.Engines.Rules;

/// <summary>Accumulated effects of all rules that fired for a record. Later rules override earlier ones.</summary>
public sealed class RuleOutcome
{
    public Dictionary<string, bool> Visibility { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> Enabled { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Required { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, object?> SetValues { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Messages { get; } = [];
    public List<string> BlockSaveMessages { get; } = [];
    public List<(string Title, string? Body)> Notifications { get; } = [];
    public List<List<ActionStep>> Actions { get; } = [];
    public List<string> Trace { get; } = [];
    public List<string> Errors { get; } = [];

    public bool IsHidden(string target) => Visibility.TryGetValue(target, out var v) && !v;
    public bool IsDisabled(string target) => Enabled.TryGetValue(target, out var v) && !v;
}

/// <summary>Visual IF / ELSE IF / ELSE rules evaluated with the safe expression engine (no code execution).</summary>
public sealed class RulesEngine(SystemContext ctx)
{
    public RuleOutcome Evaluate(TableDef table, IDictionary<string, object?> values, RuleTrigger trigger, UserSession? session, IEnumerable<RuleDef>? onlyRules = null) =>
        ctx.Invoke("rules",session,()=>EvaluateCore(table,values,trigger,session,onlyRules));
    private RuleOutcome EvaluateCore(TableDef table, IDictionary<string, object?> values, RuleTrigger trigger, UserSession? session, IEnumerable<RuleDef>? onlyRules)
    {
        var outcome = new RuleOutcome();
        var rules = (onlyRules ?? ctx.Design.Rules.Where(r => r.Enabled && r.TableId == table.Id && r.Triggers.Contains(trigger))).OrderBy(r => r.Priority);
        var lookup = new LookupEngine(ctx).Provider(table, session);
        foreach (var rule in rules) Apply(rule, table, values, session, outcome, lookup);
        return outcome;
    }

    /// <summary>Dry-run of a single rule against sample values – used by the designer's "اختبار القاعدة".</summary>
    public RuleOutcome Test(RuleDef rule, TableDef table, IDictionary<string, object?> sample, UserSession? session)
    {
        var copy = new Dictionary<string, object?>(sample, StringComparer.OrdinalIgnoreCase);
        var o = new RuleOutcome();
        if(rule.Branches.Count==0) o.Errors.Add("أضف فرعاً واحداً على الأقل.");
        for(int i=0;i<rule.Branches.Count;i++)
        {
            var branch=rule.Branches[i]; var label=$"الفرع {i+1}: ";
            if(i<rule.Branches.Count-1 && (branch.Condition is null || branch.Condition.IsEmptyGroup && !branch.Condition.Negate))
                o.Errors.Add(label+"شرط دائم يحجب الفروع التالية.");
            if(branch.Effects.Count==0) o.Errors.Add(label+"لا توجد آثار للتنفيذ.");
            foreach(var effect in branch.Effects)
            {
                if(effect.Type is RuleEffectType.SetValue or RuleEffectType.SetRequired && table.Field(effect.Target??"")==null)
                    o.Errors.Add(label+"الحقل المستهدف غير موجود.");
                if(effect.Type==RuleEffectType.RunActions && effect.Actions.Count==0) o.Errors.Add(label+"تسلسل الإجراءات فارغ.");
                if(effect.Type==RuleEffectType.SetValue && effect.Value is {} raw && raw.StartsWith('=') && !ExpressionParser.TryParse(raw[1..],out _,out var err)) o.Errors.Add(label+err);
            }
        }
        if(o.Errors.Count>0) return o;
        Apply(rule, table, copy, session, o, new LookupEngine(ctx).Provider(table, session),traceSkipped:true);
        return o;
    }

    public static IExpressionScope Scope(TableDef table, IDictionary<string, object?> values, UserSession? s,
        Func<string, object?, string, object?>? lookup = null) =>
        new RecordScope(table, new Dictionary<string, object?>(values, StringComparer.OrdinalIgnoreCase), s?.UserName, s?.RoleNames, s?.User.Attributes, lookup: lookup);

    private static void Apply(RuleDef rule, TableDef table, IDictionary<string, object?> values, UserSession? s, RuleOutcome o,
        Func<string, object?, string, object?>? lookup = null, bool traceSkipped=false)
    {
        var scope = () => Scope(table, values, s, lookup);
        var index = 0;
        foreach (var branch in rule.Branches)
        {
            bool match;
            try { match = branch.Condition is null || ConditionEvaluator.Evaluate(branch.Condition, scope()); }
            catch (HudHudException ex) { o.Errors.Add($"القاعدة «{rule.Name}»: {ex.UserMessage}"); return; }
            if (!match) { index++; if(traceSkipped) o.Trace.Add($"لم يتحقق شرط الفرع {index}"); continue; }
            o.Trace.Add($"القاعدة «{rule.Name}»: تحقق الفرع {(branch.Condition is null ? "وإلا (ELSE)" : index == 0 ? "إذا (IF)" : $"وإلا إذا (ELSE IF {index})")}");
            foreach (var e in branch.Effects)
            {
                var target = e.Target ?? "";
                try
                {
                    switch (e.Type)
                    {
                        case RuleEffectType.Hide: o.Visibility[target] = false; break;
                        case RuleEffectType.Show: o.Visibility[target] = true; break;
                        case RuleEffectType.Disable: o.Enabled[target] = false; break;
                        case RuleEffectType.Enable: o.Enabled[target] = true; break;
                        case RuleEffectType.SetRequired: o.Required.Add(target); break;
                        case RuleEffectType.ShowMessage: o.Messages.Add(Interpolate(e.Message ?? e.Value ?? "", table, values, s, lookup)); break;
                        case RuleEffectType.BlockSave: o.BlockSaveMessages.Add(Interpolate(e.Message ?? "لا يمكن الحفظ وفق قواعد النظام.", table, values, s, lookup)); break;
                        case RuleEffectType.Notify: o.Notifications.Add((Interpolate(e.Message ?? rule.Name, table, values, s, lookup), e.Value is null ? null : Interpolate(e.Value, table, values, s, lookup))); break;
                        case RuleEffectType.RunActions: o.Actions.Add(e.Actions); break;
                        case RuleEffectType.SetValue:
                            var f = table.Field(target);
                            if (f is null) { o.Errors.Add($"القاعدة «{rule.Name}»: الحقل «{target}» غير موجود."); break; }
                            var v = e.Value is { } raw && raw.StartsWith('=') ? ExpressionEvaluator.Evaluate(raw[1..], scope()) : e.Value;
                            o.SetValues[f.Name] = v;
                            values[f.Name] = v;
                            break;
                    }
                }
                catch (HudHudException ex) { o.Errors.Add($"القاعدة «{rule.Name}»: {ex.UserMessage}"); }
            }
            return; // only the first matching branch runs
        }
    }

    /// <summary>Replaces {FieldName} placeholders with record values.</summary>
    public static string Interpolate(string template, TableDef table, IDictionary<string, object?> values, UserSession? s,
        Func<string, object?, string, object?>? lookup = null)
    {
        if (!template.Contains('{')) return template;
        var scope = Scope(table, values, s, lookup);
        return global::System.Text.RegularExpressions.Regex.Replace(template, @"\{([^{}]{1,80})\}", m =>
            scope.TryGet(m.Groups[1].Value.Trim(), out var v) ? Values.Text(v) : m.Value);
    }
}
