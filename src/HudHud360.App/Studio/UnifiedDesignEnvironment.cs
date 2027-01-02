using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

/// <summary>
/// Unified Design Environment: one overview of the whole system design — every component
/// (tables, relations, screens, forms, rules, workflows, block graphs, queries, reports,
/// navigation, security) in one place, with dependency and broken-reference analysis.
/// It is a read view over the live design; edits stay in the dedicated studios, and the
/// environment routes to them so the design stays consistent.
/// </summary>
public sealed class UnifiedDesignEnvironment : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _componentList = new();
    private readonly StackPanel _detail = new();
    private readonly TextBlock _summary = new();

    public string Title => "البيئة الموحدة"; public string Icon => "eye";
    public FrameworkElement View { get; }

    public UnifiedDesignEnvironment(StudioWindow w)
    {
        _w = w;
        var (listPanel, list) = Kit.ListWithTools("مكونات التصميم", ("↻ تحديث", () => Ui.Run(Reload, "تحديث"), "إعادة تحميل المكونات"));
        _componentList = list;
        _componentList.SelectionChanged += (_, _) => { if (_componentList.SelectedItem is ListBoxItem { Tag: string key }) BuildDetail(key); };

        _summary.Margin = new Thickness(0, 0, 0, 6);
        var left = new StackPanel { Children = { Kit.Panel(listPanel, 260) } };
        var center = new StackPanel { Children = { _summary, Kit.Panel(Kit.Scroll(_detail)) } };
        View = Kit.ThreePane("unified", "المكونات", "التفاصيل", left, Kit.Panel(center), null, 280, 0);
        Reload();
    }

    public void Reload()
    {
        _componentList.Items.Clear();
        var model = new DesignExplorerModel(_w.Design);
        foreach (var (label, count) in model.Inventory)
        {
            var icon = label switch
            {
                "الجداول" => "🗄", "العلاقات" => "⇄", "الشاشات" => "🖥", "النماذج" => "📝",
                "القواعد" => "⚖", "سير العمل" => "🔄", "مخططات الكتل" => "🧩", "الاستعلامات" => "🔍",
                "التقارير" => "📊", "عناصر التنقل" => "🧭", _ => "⬛"
            };
            _componentList.Items.Add(Kit.Item($"{icon}  {label} ({count})", label, $"{label}: {count} مكون"));
        }
        _summary.Text = $"نظام متكامل: {model.TableCount} جدول · {model.RelationCount} علاقة · {model.ScreenCount} شاشة · {model.ReportCount} تقرير";
        if (_componentList.Items.Count > 0) _componentList.SelectedIndex = 0;
    }

    private void BuildDetail(string label)
    {
        _detail.Children.Clear();
        _detail.Children.Add(Ui.Text($"مكونات: {label}", 15, bold: true));
        var d = _w.Design;
        Action? open=label switch {
            "العلاقات"=>()=>_w.Show<RelationshipStudio>(),"القواعد"=>()=>_w.Show<RulesDesigner>(),
            "سير العمل"=>()=>_w.Show<WorkflowsDesigner>(),"مخططات الكتل"=>()=>_w.Show<BlockStudio>(),
            "عناصر التنقل"=>()=>_w.Show<NavigationDesigner>(),"الأدوار"=>()=>_w.Show<SecurityDesigner>(),_=>null};
        if(open!=null) _detail.Children.Add(Ui.Btn("فتح استوديو "+label,open));
        if(label=="القواعد")
        {
            foreach(var r in d.Rules) _detail.Children.Add(Ui.Text($"{r.Name} · {d.Table(r.TableId)} · {r.Branches.Count} فرع · {(r.Enabled?"مفعلة":"متوقفة")}",12,wrap:true));
        }
        else if (label == "الجداول")
        {
            foreach (var t in d.Tables.OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                var line = Ui.Text($"• {t} — {t.Fields.Count} حقل · {DesignDependencyService.TableDependencies(d, t).Count} مرجع", 11, wrap: true);
                line.Margin = new Thickness(0, 2, 0, 2);
                _detail.Children.Add(Kit.Tools(Ui.Btn("فتح",()=>_w.Show<DataDesigner>().Open(t.Id)),line));
            }
        }
        else if (label == "العلاقات")
        {
            foreach (var r in d.Relations)
            {
                var from = d.Table(r.FromTableId)?.DisplayName ?? r.FromTableId;
                var to = d.Table(r.ToTableId)?.DisplayName ?? r.ToTableId;
                var line = Ui.Text($"• «{r.DisplayName}»: {from} → {to} ({r.Type}، عند الحذف: {r.OnDelete})", 11, wrap: true);
                line.Margin = new Thickness(0, 2, 0, 2);
                _detail.Children.Add(line);
            }
            var (errs, warns, _) = RelationValidator.Summary(d);
            _detail.Children.Add(Ui.Text($"صحة العلاقات: {errs} خطأ · {warns} تحذير", 11, muted: true));
        }
        else if (label == "الشاشات")
        {
            foreach(var s in d.Screens) _detail.Children.Add(Ui.Btn($"{s} · {s.AllComponents().Count()} عنصر",()=>_w.Show<ScreenDesigner>().Open(s.Id)));
        }
        else if (label == "النماذج")
        {
            foreach(var f in d.Forms) _detail.Children.Add(Ui.Btn($"{f} · {f.AllFields.Count()} حقل",()=>_w.Show<FormsDesigner>().Open(f.Id)));
        }
        else if (label == "سير العمل")
        {
            foreach (var w in d.Workflows) { var l = Ui.Text($"• {w.Name} — عند: {w.Trigger.TableId}", 11); l.Margin = new Thickness(0, 2, 0, 2); _detail.Children.Add(l); }
        }
        else if (label == "العمليات المعقدة")
        {
            _detail.Children.Add(Ui.Btn("فتح استوديو العمليات المعقدة", () => _w.Show<ComplexOperationsStudio>()));
            foreach (var op in d.ComplexOperations)
            {
                string health;
                try { _w.S.Sys.Operations.Validate(op); health = "تعريف صالح على التصميم المحفوظ"; }
                catch (HudHudException ex) { health = ex.UserMessage; }
                _detail.Children.Add(Ui.Text($"{op.Name} · {op.Status} · إصدار {op.Version} · {op.Nodes.Count} عقدة — {health}", 12, wrap:true));
            }
        }
        else if (label == "مخططات الكتل")
        {
            foreach (var g in d.BlockGraphs) { var l = Ui.Text($"• {g.Name} — {g.Nodes.Count} كتلة · {g.Links.Count} رابط", 11); l.Margin = new Thickness(0, 2, 0, 2); _detail.Children.Add(l); }
        }
        else if (label == "الاستعلامات")
        {
            foreach(var q in d.Queries) _detail.Children.Add(Ui.Btn($"{q.Name} · {StudioData.QueryUses(d,q).Count()} مرجع",()=>_w.Show<QueriesDesigner>().Open(q.Id)));
        }
        else if (label == "التقارير")
        {
            foreach(var r in d.Reports) _detail.Children.Add(Ui.Btn($"{r} · {d.Table(r.TableId)}",()=>_w.Show<ReportsDesigner>().Open(r.Id)));
        }
        else if (label == "عناصر التنقل")
        {
            foreach (var n in d.Navigation) { var l = Ui.Text($"• {n.Title} ({n.TargetType})", 11); l.Margin = new Thickness(0, 2, 0, 2); _detail.Children.Add(l); }
        }
        else if (label == "الأدوار")
        {
            _detail.Children.Add(Ui.Text("الأدوار تُدار من استوديو الأمان (Security Designer) وتُحفظ في قاعدة بيانات النظام.", 11, muted: true));
        }
        // dependency + broken-reference health summary
        var broken = DesignDependencyService.BrokenReferences(d);
        if (broken.Count > 0)
        {
            _detail.Children.Add(Ui.Text("مرجع مكسور:", 12, bold: true));
            foreach (var b in broken) { var l = Ui.Text($"✖ {b}", 11); l.Margin = new Thickness(0, 2, 0, 2); _detail.Children.Add(l); }
        }
        else _detail.Children.Add(Ui.Text("✓ لا توجد مراجع مكسورة في التصميم.", 11, muted: true));
    }
}
