using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Operations;

namespace HudHud360.App.Studio;

/// <summary>In-studio help center, contextual help, and interactive lessons on an isolated in-memory draft (never the user's real data).</summary>
public sealed partial class ComplexOperationsStudio
{
    private void ContextHelpForSelection()
    {
        var node = Single;
        var topicId = node is not null ? OperationHelp.ForNode(node.Kind).FirstOrDefault()?.Id : null;
        HelpDialog(topicId);
    }

    private void HelpDialog(string? topicId)
    {
        var dlg = new HhWindow("مركز المساعدة — استوديو العمليات المعقدة", 920, 640, true);
        dlg.SetResourceReference(Control.BackgroundProperty, DesignTokens.BgCanvas);
        dlg.MaxWidth = 1100;
        var topics = new ListBox();
        AutomationProperties.SetName(topics, "مواضيع المساعدة");
        foreach (var topic in OperationHelp.All)
            topics.Items.Add(Kit.Item(topic.Title, topic.Id, topic.ToolHint));
        var title = Ui.Text("", Sz(18), true, wrap: true);
        var body = Ui.Text("", Sz(14), wrap: true);
        body.LineHeight = 26;
        var example = Ui.Text("", Sz(13.5), wrap: true);
        example.LineHeight = 26;
        var mistakes = Ui.Text("", Sz(13.5), wrap: true);
        mistakes.LineHeight = 26;
        var toolHint = Ui.Text("", Sz(13), muted: true, wrap: true);
        // Golden example card + warning mistakes card (themed token surfaces, never literal fills).
        Border Card(TextBlock content, string tokenBg, string tokenFg)
        {
            var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 8, 0, 0) };
            card.SetResourceReference(Border.BackgroundProperty, tokenBg);
            content.SetResourceReference(TextBlock.ForegroundProperty, tokenFg);
            card.Child = content;
            return card;
        }
        var exampleCard = Card(example, "Hh.Selection", "Hh.Text");
        var mistakesCard = Card(mistakes, "Hh.Hover", "Hh.Text");
        void Show(OperationHelpTopic topic)
        {
            title.Text = topic.Title;
            body.Text = topic.Body;
            example.Text = "مثال عملي: " + topic.Example;
            mistakes.Text = "أخطاء شائعة: " + topic.CommonMistakes;
            toolHint.Text = "أين تجد الأداة: " + topic.ToolHint;
        }
        topics.SelectionChanged += (_, _) =>
        {
            if (topics.SelectedItem is ListBoxItem { Tag: string id } && OperationHelp.Get(id) is { } topic) Show(topic);
        };
        var detailCol = Ui.Col(title, body, exampleCard, mistakesCard, toolHint);
        detailCol.MaxWidth = 680;
        detailCol.Margin = new Thickness(28, 24, 28, 24);
        var detail = Kit.Scroll(detailCol);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new DockPanel();
        var find = Kit.FindIn(topics, "مواضيع المساعدة");
        DockPanel.SetDock(find, Dock.Top);
        left.Children.Add(find);
        left.Children.Add(topics);
        grid.Children.Add(left);
        Grid.SetColumn(detail, 1);
        grid.Children.Add(detail);
        var lessonBtn = Ui.Btn("جرّب درسًا تفاعليًا", () => { dlg.DialogResult = false; LessonsDialog(); }, "Hud.Btn.Primary");
        var dock = new DockPanel { Margin = new Thickness(12) };
        var bottom = Kit.Tools(lessonBtn, Ui.Btn("إغلاق", () => dlg.DialogResult = false));
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(grid);
        dlg.Content = dock;
        var initial = topicId ?? (Single is { } node ? OperationHelp.ForNode(node.Kind).FirstOrDefault()?.Id : null) ?? "start";
        var item = topics.Items.OfType<ListBoxItem>().FirstOrDefault(i => (i.Tag as string) == initial) ?? topics.Items.OfType<ListBoxItem>().FirstOrDefault();
        if (item is not null) topics.SelectedItem = item;
        dlg.ShowDialog();
    }

    private void LessonsDialog()
    {
        var dlg = new HhWindow("الدروس التفاعلية • تعلّم بالممارسة بأمان", 900, 640, true);
        var lessonCombo = new ComboBox();
        AutomationProperties.SetName(lessonCombo, "اختر الدرس");
        foreach (var lesson in OperationLessons.All) lessonCombo.Items.Add(lesson.Title);
        lessonCombo.SelectedIndex = 0;
        var goal = Ui.Text("", Sz(14), wrap: true);
        var instruction = Ui.Text("", Sz(14.5), wrap: true);
        var progress = Ui.Text("", Sz(13), muted: true, wrap: true);
        Kit.LiveStatus(progress);
        var stepsList = new ListBox { MinHeight = 170 };
        AutomationProperties.SetName(stepsList, "خطوات الدرس");
        LessonRunner? runner = null;

        void Persist()
        {
            if (runner is null) return;
            _prefs.LessonSteps[runner.Lesson.Id] = runner.StepIndex;
            if (runner.Finished && !_prefs.CompletedLessons.Contains(runner.Lesson.Id)) _prefs.CompletedLessons.Add(runner.Lesson.Id);
            SavePrefs();
        }

        void RefreshLessonUi()
        {
            if (runner is null) return;
            var design = _w.Design;
            stepsList.Items.Clear();
            for (int i = 0; i < runner.Lesson.Steps.Count; i++)
            {
                var step = runner.Lesson.Steps[i];
                var done = LessonChecks.IsSatisfied(step.CheckId, runner.Draft, design, runner.Tested);
                var icon = i < runner.StepIndex ? "✓" : i == runner.StepIndex ? "▶" : done ? "✓ جاهزة" : "○";
                stepsList.Items.Add(Kit.Item($"{icon} {step.Title}", i, step.Instruction));
            }
            stepsList.SelectedIndex = Math.Min(runner.StepIndex, runner.Lesson.Steps.Count - 1);
            goal.Text = $"🎯 {runner.Lesson.Goal}  —  مسودة الدرس معزولة تمامًا عن بياناتك الحقيقية ولا تُحفظ إلا بقرارك.";
            instruction.Text = runner.Finished
                ? "🎉 أكملت الدرس! يمكنك حفظ مسودة الدرس كعملية حقيقية لتطويرها لاحقًا، أو إعادة الدرس للتدريب أكثر."
                : runner.CurrentStep!.Instruction + "\n\nاستخدم «نفّذ الخطوة» لتطبيقها على مسودة الدرس، ثم «تحقق وتابع». يمكنك أيضًا «تخطي» أي خطوة أو «السابق» للرجوع.";
            progress.Text = _prefs.CompletedLessons.Contains(runner.Lesson.Id)
                ? $"أنجزت هذا الدرس سابقًا | الخطوة {HudHudFormatService.Count(Math.Min(runner.StepIndex + 1, runner.Lesson.Steps.Count))}/{HudHudFormatService.Count(runner.Lesson.Steps.Count)}"
                : $"الخطوة {HudHudFormatService.Count(Math.Min(runner.StepIndex + 1, runner.Lesson.Steps.Count))}/{HudHudFormatService.Count(runner.Lesson.Steps.Count)}";
            Persist();
        }

        void LoadLesson()
        {
            var lesson = OperationLessons.All[Math.Clamp(lessonCombo.SelectedIndex, 0, OperationLessons.All.Count - 1)];
            runner = new LessonRunner(lesson);
            if (_prefs.LessonSteps.TryGetValue(lesson.Id, out var saved) && saved > 0)
            {
                int guard = 0;
                while (runner.StepIndex < saved && !runner.Finished && guard++ < lesson.Steps.Count + 2)
                {
                    runner.ApplyCurrent();
                    runner.Skip();
                }
                if (runner.Finished) runner.Restart();
            }
            RefreshLessonUi();
        }

        lessonCombo.SelectionChanged += (_, _) => LoadLesson();
        stepsList.SelectionChanged += (_, _) =>
        {
            if (_refreshingSimple || runner is null) return;
            if (stepsList.SelectedItem is ListBoxItem { Tag: int index } && index < runner.StepIndex)
            {
                while (runner.StepIndex > index) runner.Back();
                RefreshLessonUi();
            }
        };

        var tools = Kit.Tools(
            Ui.Btn("نفّذ الخطوة على مسودة الدرس", () =>
            {
                if (runner is null) return;
                if (runner.CurrentStep is { ApplyKind: "" }) { progress.Text = "هذه الخطوة تحققية — لا تعديل مطلوب فيها. اضغط «تحقق وتابع»."; return; }
                Ui.Run(() => { runner.ApplyCurrent(); RefreshLessonUi(); }, "خطوة الدرس");
            }, "Hh.PrimaryButton", "تطبّق التعديل الإرشادي على مسودة الدرس المعزولة فقط"),
            Ui.Btn("تحقق وتابع", () =>
            {
                if (runner is null) return;
                if (runner.Advance(_w.Design)) RefreshLessonUi();
                else progress.Text = "لم تتحقق الخطوة بعد — نفّذ التعديل الإرشادي (أو تخطَّ الخطوة إن رغبت).";
            }),
            Ui.Btn("تخطي الخطوة", () => { if (runner?.Skip() == true) RefreshLessonUi(); }),
            Ui.Btn("السابق", () => { if (runner is not null) { runner.Back(); RefreshLessonUi(); } }),
            Ui.Btn("إعادة الدرس", () => { runner?.Restart(); RefreshLessonUi(); }));
        var saveLessonBtn = Ui.Btn("حفظ مسودة الدرس كعملية حقيقية", () =>
        {
            if (runner is null || !runner.Finished) { Ui.Info("أكمل خطوات الدرس أولًا ثم احفظ المسودة."); return; }
            if (!Ui.Confirm($"حفظ مسودة الدرس «{runner.Lesson.Title}» كعملية مسودة حقيقية في هذا النظام؟ يمكنك حذفها لاحقًا من القائمة الرئيسية.", "حفظ مسودة الدرس", yes: "حفظ كمسودة")) return;
            var draft = runner.Draft;
            draft.Name = runner.Lesson.Title + " (مسودة درس)";
            AddDraft(draft);
            dlg.DialogResult = false;
            ShowSimple();
            _status.Text = "حُفظت مسودة الدرس كعملية مسودة. طوّرها أو احذفها من مكتبة العمليات متى شئت.";
        }, tooltip: "الخطوة الوحيدة التي تنقل مسودة الدرس المعزولة إلى النظام — بقرارك الصريح");
        var bottom = Kit.Tools(saveLessonBtn, Ui.Btn("إغلاق", () => dlg.DialogResult = false));
        var body = Ui.Col(
            Kit.Row("الدرس:", lessonCombo),
            goal,
            stepsList,
            instruction,
            tools,
            progress,
            bottom);
        body.Margin = new Thickness(14);
        dlg.Content = Kit.Scroll(body);
        LoadLesson();
        dlg.ShowDialog();
    }
}
