# هدهد ٣٦٠ | إصلاح الواجهات واختبارات العرض

**الحالة: نجح البناء والفحص الساكن واختبارات الانحدار المحددة. الاعتماد البصري على Windows ما زال مطلوباً.**

المصدر هو إصدار RC5 مع إصلاح الشعار السابق. لم تُغيّر ملفات بيانات المشروع أو مخططات قواعد البيانات أو ملفات الشعار. التعديلات في الشفرة والموارد والاختبارات. التفضيل الجديد للتباين يستخدم مخزن الإعدادات الموجود.

## نطاق الفحص

- فحص الأنماط في 90 ملف واجهة (4 XAML و86 C#)، بما في ذلك مكونات Runtime والاستديوهات. هذا عدد الملفات المفحوصة لا عدد الشاشات التي شُغّلت.
- لم يعد في شفرة واجهة التطبيق استعمال لـ `CharacterEllipsis` أو `WordEllipsis`. لا يُثبت ذلك وحده عدم قص النصوص فعلياً.
- تُستخدم خطوط Windows المحلية Segoe UI وTahoma، مع Noto Sans Arabic إذا كان مثبتاً ضمن سلسلة الخطوط الاحتياطية، وليس كملف خط مرفق. تجنّبنا تثبيت ارتفاع السطر لكي تتسع السطور لحركات الخط الفعلية.
- التعديل المركزي: `Infrastructure/DesignMetrics.cs` داخل مشروع التطبيق و`Themes/Platform.xaml`. توجد 16 مرتبة طباعية مع أحجام وألوان ومسافات وحواف قابلة لإعادة الاستخدام. تحدد إعدادات السمة في الاستديو حجم الأساس والمسافات. يوجد مفتاح «تباين عالٍ» بجوار «الوضع الداكن» وفي إعدادات المظهر.

## ما عولج

| الموضع | الملاحظة والمعالجة |
|---|---|
| البطاقات والقوالب | إلغاء الحد الأقصى 42/52 لأوصاف البطاقات، والتفاف الأسماء والعناوين، ومنع تراكب وصف العنصر مع محتوى المصمم. |
| الأزرار والقوائم وأشرطة اللوحات | قياسات دنيا مستقلة للنص والرمز، ومساحة مرنة للعنوان والأفعال والتبويبات. |
| الإدخال والتحقق | توحيد تلميح الحقول الفارغة، محاذاة الحقل الأحادي، إتاحة التمرير وتعدد السطور، وعرض أخطاء التحقق داخل تخطيط الحقل بدلاً من الاعتماد على تلميح الفأرة. |
| الجداول والتقارير | ارتفاع صف تلقائي بحد أدنى والتفاف الرؤوس والخلايا، وقياس النصوص في الطباعة مع الحفاظ على حدود الصفحة. لا تُلغى ارتفاعات الصفوف أو التنسيقات التي يحددها صاحب المصنف. |
| الاستديوهات والمخططات | قياس بطاقات سير العمل وصفوف جانت وربط الوصلات بمواضع البطاقات، وتمرير النص الطويل داخل مناطق العقد الثابتة. مساحة الرسم تتبع التسميات، وفي مخططات الجداول يوجد مفتاح كامل للفئات الطويلة. |
| الألوان | فحص نصوص الحالة والتحديد والأخطاء والنجاح والتحذير وألوان التحويم. الحد المستهدف 4.5:1 للنصوص و3:1 للمؤشرات والحدود. لا تعني فحوص أزواج الألوان شهادة توافق WCAG للمنتج. |
| الشعار | الإبقاء على الإصلاح الليلي والنهاري وتأكيد مطابقة الأصول الثمانية المضمنة بعد البناء. |

## النتائج المنفذة على Linux باستخدام ‎.NET SDK 10.0.100

- بناء Release للحل `HudHud360.sln` (16 مشروعاً) ثم مشروع `HudHud360.WindowsSmoke` المنفصل: 0 أخطاء و0 تحذيرات في كل بناء.
- الاختبارات المحددة: 267 ناجحة، 0 إخفاق، 0 تخطٍّ. هذه ليست كل اختبارات المستودع. فحص الشعار المنفصل نجح أيضاً.
- اكتشف البناء خاصية `Orientation` غير صالحة في `DockPanel` فحُذفت. أخفق اختبار التحقق في البداية لأنه عدّ القالب الداخلي للقائمة المنسدلة حقلاً مستقلاً؛ صُحّح نطاق الاختبار ليطابق القالب الضمني لكل نوع، ثم أُعيد تشغيل المجموعة.

| مجموعة الاختبار | الناجح |
|---|---:|
| `ActionEditorTests` | 14 |
| `BrandingTests` | 12 |
| `DesignExperienceTests` | 11 |
| `DocumentEngineTests` | 13 |
| `Interface102Tests` | 10 |
| `LayoutTests` | 11 |
| `LocalizationTests` | 4 |
| `NewStudiosEngineTests` | 7 |
| `ScreenRc4Tests` | 24 |
| `SmartBuilderTests` | 3 |
| `SpreadsheetFeatureTests` | 26 |
| `StudioRc3Tests` | 15 |
| `StudiosRc5Tests` | 45 |
| `TypographyTests` | 5 |
| `UiThemeTests` | 67 |

## التحقق المتبقي على Windows

لم تُشغّل نوافذ WPF تفاعلياً هنا، ولا توجد لقطات Windows مولّدة في الحزمة. لا يمكن تأكيد غياب أخطاء الربط أو قص كل الحركات في كل شاشة أو حجم عرض من البناء وحده.

على Windows بسطح مكتب تفاعلي و‎.NET 10 SDK، من جذر المشروع في PowerShell:

```powershell
.\scripts\test-typography.ps1
```

يشغّل البرنامج اختبارات الموارد ثم اختبار سطح المكتب باستخدام بيانات مؤقتة. راجع مجلد `artifacts/ui-*` للقطات، و`desktop.log` و`layout-failures.txt` إن وصل التشغيل إلى مرحلة كتابة التقرير. المقارنة البصرية للصور يدوية؛ الاختبار يجمع قياسات فعلية للعناصر المرئية وأخطاء الربط ولا يُعد مقارنة بمرجع صور معتمَد.

مصفوفة الاستديو: 19 قسماً × أربع سمات (داكن، فاتح، داكن عالي التباين، فاتح عالي التباين). توجد عيّنة عناصر مستقلة باتجاهَي RTL وLTR ونص عربي مشكول مختلط بالإنجليزية والأرقام. لا يشمل ذلك بالضرورة كل حالة داخل كل نافذة أو قائمة منبثقة. الأقسام المسجلة:

`DataDesigner`, `ScreenDesigner`, `FormsDesigner`, `NavigationDesigner`, `ThemeDesigner`, `RulesDesigner`, `WorkflowsDesigner`, `BlockStudio`, `ReportsDesigner`, `QueriesDesigner`, `DashboardsDesigner`, `SecurityDesigner`, `VersionsDesigner`, `SettingsDesigner`, `SmartBuilder`, `RelationshipStudio`, `BlockDebugger`, `UnifiedDesignEnvironment`, `ComplexOperationsStudio`

قبل الاعتماد: كرر الاختبار عند تحجيم Windows بنسبة 100% و125% و150% و200%، وافحص الدخول وشاشة البداية والقوائم والتقويم والبطاقات وحقول البيانات والنوافذ المنبثقة وعينات أنظمة فعلية. راجع خصوصاً الخطوط غير الافتراضية، عناوين العقد الطويلة، اختيارات الطباعة الصغيرة، حدود اللوحات ذات الإحداثيات المطلقة، والصفوف ذات الأبعاد اليدوية. لا تُعاد كتابة إحداثيات تصاميم المستخدمين أو قيمهم تلقائياً.

## الملفات المعدلة والمضافة بالنسبة إلى نسخة إصلاح الشعار

- `scripts/test-typography.ps1`
- `src/HudHud360.App/Ai/AiAssistantWindow.xaml`
- `src/HudHud360.App/App.xaml.cs`
- `src/HudHud360.App/Controls/ChartControl.cs`
- `src/HudHud360.App/Home/UserHomeWindow.cs`
- `src/HudHud360.App/Infrastructure/DesignMetrics.cs`
- `src/HudHud360.App/Infrastructure/Layout/HhPanel.cs`
- `src/HudHud360.App/Infrastructure/LoginWindow.cs`
- `src/HudHud360.App/Infrastructure/ThemeService.cs`
- `src/HudHud360.App/Infrastructure/Ui.cs`
- `src/HudHud360.App/Manager/ManagerViewModel.cs`
- `src/HudHud360.App/Manager/ManagerWindow.xaml`
- `src/HudHud360.App/Office/DocPrint.cs`
- `src/HudHud360.App/Office/SheetChartView.cs`
- `src/HudHud360.App/Office/SheetPrinter.cs`
- `src/HudHud360.App/Office/SpreadsheetWindow.cs`
- `src/HudHud360.App/ReportStudio/ReportUi.cs`
- `src/HudHud360.App/Runtime/Dialogs.cs`
- `src/HudHud360.App/Runtime/RecordGrid.cs`
- `src/HudHud360.App/Runtime/RuntimeWindow.cs`
- `src/HudHud360.App/Runtime/ScreenView.Data.cs`
- `src/HudHud360.App/Runtime/ScreenView.cs`
- `src/HudHud360.App/Studio/ActionEditor.Tools.cs`
- `src/HudHud360.App/Studio/ActionEditor.cs`
- `src/HudHud360.App/Studio/BlockStudio.cs`
- `src/HudHud360.App/Studio/ComplexOperationsStudio.Graph.cs`
- `src/HudHud360.App/Studio/RelationshipStudio.cs`
- `src/HudHud360.App/Studio/ScreenDesigner.Canvas.cs`
- `src/HudHud360.App/Studio/StudioKit.cs`
- `src/HudHud360.App/Studio/SystemDesigners.cs`
- `src/HudHud360.App/Studio/UiDesigners.cs`
- `src/HudHud360.App/Studio/WorkflowsDesigner.Diagram.cs`
- `src/HudHud360.App/Themes/Platform.xaml`
- `src/HudHud360.Domain/Ui/ThemePalette.cs`
- `tests/HudHud360.Tests/TypographyTests.cs`
- `tests/HudHud360.WindowsSmoke/Program.cs`
- `tests/HudHud360.WindowsSmoke/TypographySmoke.cs`
