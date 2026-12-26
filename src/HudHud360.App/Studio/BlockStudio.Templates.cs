using HudHud360.App.Infrastructure;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Blocks;

namespace HudHud360.App.Studio;

public sealed partial class BlockStudio
{
    // Build off-design: cancelling or rejecting any port must not leave a partial graph.
    private void AddTemplate()
    {
        const string pricing = "حساب الإجمالي وتوجيه الموافقة";
        const string volume = "فحص عدد سجلات جدول وتوجيه النتيجة";
        const string projects = "بناء مشاريع ومهام مرتبطة مع شاشات وتقرير";
        var choice = Ui.Choose("قوالب الكتل", "إنشاء مخطط قابل للتعديل دون تشغيله أو تطبيقه:", new[] { pricing, volume, projects }, x => x);
        if (choice is null) return;
        var graph = new BlockGraph { Name = choice };
        for (int i = 2; _w.Design.BlockGraphs.Any(g => g.Name == graph.Name); i++) graph.Name = $"{choice} ({i})";

        BlockNode Node(string id, string title, int column, int row, params (string Key, string Value)[] values)
        {
            var def = BlockCatalog.Find(id) ?? throw new InvalidOperationException($"كتلة غير متوفرة: {id}");
            var node = new BlockNode { BlockId = id, Title = title, X = 30 + column * 270, Y = 30 + row * 140 };
            foreach (var p in def.Properties.Where(p => p.Default is not null)) node.Props[p.Name] = p.Default!;
            foreach (var (key, value) in values)
            {
                if (!def.Properties.Any(p => p.Name == key)) throw new InvalidOperationException($"خاصية غير معروفة: {id}.{key}");
                node.Props[key] = value;
            }
            graph.Nodes.Add(node);
            return node;
        }
        void Link(BlockNode a, string output, BlockNode b, string input)
        {
            if (!Engine.CanConnect(graph, a.Id, output, b.Id, input, out var reason)) throw new InvalidOperationException(reason);
            graph.Links.Add(new BlockLink { FromNodeId = a.Id, FromPort = output, ToNodeId = b.Id, ToPort = input });
        }

        if (choice == projects)
        {
            graph.Description = "راجع أسماء الجداول والحقول ثم استخدم «تطبيق على التصميم». إذا كان الاسم موجوداً فسيُستخدم الجدول الموجود.";
            var parent = Node("build.table", "المشاريع", 1, 0, ("name", "المشاريع"), ("fields", "ProjectName|اسم المشروع|text*\nBudget|الميزانية|money"));
            var child = Node("build.table", "المهام", 1, 2, ("name", "المهام"), ("fields", "TaskName|المهمة|text*\nDueDate|الاستحقاق|date\nCompleted|مكتملة|bool"));
            var relation = Node("build.relation", "مهام المشروع", 0, 1);
            Link(parent, "table", relation, "parent"); Link(child, "table", relation, "child");
            Link(parent, "table", Node("build.screen", "قائمة المشاريع", 0, 0), "table");
            Link(child, "table", Node("build.screen", "قائمة المهام", 0, 2), "table");
            Link(child, "table", Node("build.report", "تقرير المهام", 0, 3), "table");
        }
        else
        {
            var price = choice == pricing;
            graph.Description = price ? "عدّل السعر والكمية وحد الموافقة ثم جرّب التتبع لعرض الإجمالي والمسار المختار." : "يقرأ العدد الفعلي من الجدول المحفوظ ويقارنه بالحد المحدد. لا يغيّر السجلات.";
            BlockNode metric;
            if (price)
            {
                metric = Node("calc.math", "الإجمالي", 3, 2, ("op", "*"));
                Link(Node("calc.number", "سعر الوحدة", 4, 1, ("value", "125")), "out", metric, "a");
                Link(Node("calc.number", "الكمية", 4, 2, ("value", "10")), "out", metric, "b");
            }
            else
            {
                if (_w.Design.Tables.Count == 0) { Ui.Info("أضف جدولاً أولاً."); return; }
                var table = Ui.Choose("اختيار جدول", "الجدول المراد فحصه:", _w.Design.Tables, t => t.DisplayName);
                if (table is null) return;
                metric = Node("data.count", "عدد السجلات", 3, 2, ("table", table.Name));
            }
            var port = price ? "out" : "count";
            var limit = Node("calc.number", "الحد", 3, 1, ("value", price ? "1000" : "1"));
            var compare = Node("cond.compare", "بلوغ الحد", 2, 1, ("op", ">="));
            Link(metric, port, compare, "a"); Link(limit, "out", compare, "b");
            var branch = Node("cond.if", "اختيار المسار", 1, 0);
            Link(Node("auto.start", "بداية", 2, 0), "next", branch, "in");
            Link(compare, "out", branch, "condition");
            var text = Node("calc.to_text", "تنسيق النتيجة", 1, 2);
            Link(metric, port, text, "value");
            void Message(string output, int row, string message)
            {
                var target = Node("action.message", message, 0, row, ("message", message + ":"));
                Link(branch, output, target, "in"); Link(text, "out", target, "text");
            }
            Message("then", 0, price ? "يحتاج إلى موافقة" : "بلغ العدد الحد");
            Message("else", 1, price ? "ضمن الحد المسموح" : "العدد دون الحد");
        }
        var errors = Engine.Validate(graph, _w.Design).Where(issue => issue.IsError).ToList();
        if (errors.Count != 0) { Ui.Error(string.Join("\n", errors.Select(i => i.Message)), "تعذر إنشاء المخطط"); return; }
        _w.Change("إنشاء مخطط من قالب", () => _w.Design.BlockGraphs.Add(graph));
        OpenGraph(graph.Id);
    }
}
