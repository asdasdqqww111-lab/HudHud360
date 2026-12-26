using System.Text.RegularExpressions;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Office.Documents;
using HudHud360.Office.Presentations;
using K = HudHud360.Domain.Logic.OperationKind;

namespace HudHud360.Engines.Operations;

public sealed partial class ComplexOperationsEngine
{
    private sealed partial class Invocation
    {
        /// <summary>
        /// Office file generation inside complex operations (HH-010), implemented locally without
        /// Microsoft Office: Excel through the platform exporter, Word through the DOCX model, and
        /// PowerPoint through <see cref="PowerPointService"/>. Files land in the system's Exports
        /// folder and the full path is stored in the node target variable. In preview/debug runs
        /// (<c>run.Debug</c>) inputs are validated but no file is written, keeping Preview side-effect free.
        /// Node contracts:
        ///  • ExportExcel — Reference = table id; Target = path output.
        ///  • CreateWord — Bindings: Body = template text (required), Title = optional heading, any other
        ///    binding or variable may be referenced from the template as {Name}; Target = path output.
        ///  • CreatePresentation — Bindings: Title = presentation title (optional), each remaining binding
        ///    in order is one slide (key = slide title, value = bullet lines separated by newlines);
        ///    Target = path output.
        /// </summary>
        private void Office(OperationNode n)
        {
            var folder = run.Sys.Context.Paths.Exports;
            Directory.CreateDirectory(folder);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", Values.Inv);
            switch (n.Kind)
            {
                case K.ExportExcel:
                {
                    var table = run.Sys.Records.Table(n.Reference);
                    run.Session.Demand(table.Id, TablePermission.Export, table.ToString());
                    var file = Path.Combine(folder, $"{SafeFileName(table.Name)}_{stamp}.xlsx");
                    if (!run.Debug)
                    {
                        var exporter = run.Sys.Exporter ?? throw Invalid("خدمة التصدير إلى Excel غير متاحة في هذه البيئة.");
                        if (!run.IsTest) exporter.ExportTable(run.Session, table, "xlsx", file);
                    }
                    Set(n.Target, file);
                    break;
                }
                case K.CreateWord:
                {
                    var values = Bind(n);
                    var body = values.FirstOrDefault(kv => Names.Equals(kv.Key, "Body")).Value
                        ?? throw Invalid("عقدة Word تحتاج رابط «Body» (نص القالب).");
                    var template = Values.Text(body);
                    var title = values.TryGetValue("Title", out var t) ? Values.Text(t) : n.ToString();
                    var doc = new DocModel { Title = title };
                    if (!string.IsNullOrWhiteSpace(title)) doc.Blocks.Add(DocBlock.P(title, ParaStyle.Title));
                    foreach (var rawLine in SubstitutePlaceholders(template, values).Split('\n'))
                    {
                        var line = rawLine.TrimEnd('\r');
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        if (line.StartsWith("# ", StringComparison.Ordinal)) doc.Blocks.Add(DocBlock.P(line[2..].Trim(), ParaStyle.Heading1));
                        else if (line.StartsWith("## ", StringComparison.Ordinal)) doc.Blocks.Add(DocBlock.P(line[3..].Trim(), ParaStyle.Heading2));
                        else doc.Blocks.Add(DocBlock.P(line));
                    }
                    var file = Path.Combine(folder, $"{SafeFileName(string.IsNullOrWhiteSpace(title) ? "document" : title)}_{stamp}.docx");
                    if (!run.Debug) doc.ExportDocx(file);
                    Set(n.Target, file);
                    break;
                }
                case K.CreatePresentation:
                {
                    var values = Bind(n);
                    var title = values.TryGetValue("Title", out var t) ? Values.Text(t) : n.ToString();
                    var slides = new List<PowerPointService.SlideSpec>();
                    foreach (var (key, value) in values)
                    {
                        if (Names.Equals(key, "Title")) continue;
                        var bullets = Values.Text(value)
                            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        slides.Add(new PowerPointService.SlideSpec(key, bullets));
                    }
                    if (slides.Count == 0) throw Invalid("عقدة PowerPoint تحتاج شريحة واحدة على الأقل (رابط باسم عنوان الشريحة).");
                    var file = Path.Combine(folder, $"{SafeFileName(string.IsNullOrWhiteSpace(title) ? "presentation" : title)}_{stamp}.pptx");
                    if (!run.Debug) PowerPointService.Create(file, title, slides);
                    Set(n.Target, file);
                    break;
                }
                default: throw Invalid("عقدة مكتب غير مدعومة.");
            }
        }

        private string SubstitutePlaceholders(string template, Dictionary<string, object?> values) =>
            Regex.Replace(template, @"\{([^{}]+)\}", match =>
            {
                var key = match.Groups[1].Value.Trim();
                if (values.TryGetValue(key, out var bound)) return Values.Text(bound);
                if (_vars.TryGetValue(key, out var variable)) return Values.Text(variable);
                throw Invalid($"عنصر نائب غير معروف في قالب المستند: {{{key}}}");
            });

        private static string SafeFileName(string name)
        {
            var cleaned = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? "file" : cleaned[..Math.Min(cleaned.Length, 60)];
        }
    }
}
