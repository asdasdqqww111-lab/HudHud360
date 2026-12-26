# هدهد ٣٦٠ | تقرير بناء 1.1.0 — Windows x64

**مرشح للاختبار وليس اعتماداً إنتاجياً نهائياً.** يضم المصدر هذا التقرير وخريطة `docs/Engine-Map-1.1.md` وجرد ما قبل التعديل `docs/RC5-Inventory.md` والقائمة الفعلية للاختبارات `docs/Tests-1.1.tsv`. أساس المقارنة RC5 UI Fix لا النسخة 0.1.0. تم الإبقاء على جميع ملفات الإصدار المصحح وعلى أصول العلامة وإصلاحات الطباعة. لم تُستبدل قواعد البيانات ولم يضف هذا البناء ترحيلاً لمخطط التخزين. استُخدمت بيانات مؤقتة فقط.

## التشغيل والتحديث

1. **محمول:** فك الملف كاملاً في مجلد قابل للكتابة. شغّل `HudHud360/HudHud360.exe` واترك `portable.flag`. توجد بياناتك في `HudHud360Data` بجواره. لا تنقل الملف التنفيذي وحده.
2. **تثبيت محلي كامل للمستخدم:** أغلق هدهد والوكيل أولاً، وفك الحزمة كلها في مجلد آخر ثم شغّل `HudHud360-Setup.exe` بجوار بقية ملفات المثبت. البرنامج في `%LOCALAPPDATA%\HudHud360\Program` والبيانات في الجذر الأب. كلا الإصدارين مستقل عن تثبيت .NET. هذه ليست حزمة MSI ولا مثبتاً موقّعاً. لا يدمج المثبت تلقائياً بيانات النسخة المحمولة.
3. لأول تشغيل أنشئ حساب المالك، وافتح نظاماً ثم الاستديو ← «فحص المحركات» لقراءة تشخيص التصميم المحفوظ. انسخ الأنظمة احتياطياً أولاً. عند تحديث التثبيت يُحتفظ بالمجلد السابق في `.previous-program`، وأي نسخة أقدم في `.previous-...` للحماية؛ راقب مساحة القرص. هذا ليس تراجعاً آلياً عن تغييرات البيانات. الخيار `--verify-only` يختبر فك الحمولة مؤقتاً دون تثبيت و`--no-launch` يثبّت دون التشغيل التلقائي.

## التغييرات والربط

- عالجنا التهيئة اليدوية المتفرقة بإضافة `HudHudCoreEngine` على مستويي المنصة والنظام، مع بناء فعلي للخدمات بترتيب التبعيات، ورفض الدورات والإصدارات غير المتوافقة، وتتبع الأخطاء والوقت والإغلاق. `LocalCoordinator` ينفذ فروعاً متوازية محدودة وخطوات تابعة وإلغاءً وتعويضاً وإعادة محاولة مقيدة. يستعمله التشخيص عملياً. لا تقتصر النتيجة على سجل أسماء.
- أضفنا فحصاً تشغيلياً محلياً في الاستديو وربطنا تحميل الأقسام التسعة عشر بالتصميم، وقياس مسارات البيانات والتقارير والأعمال والملفات والإصدارات. حُسّن البحث الخلفي وإلغاء الطلبات، وتحويل الوحدات، وتخزين الخطط لا النتائج. تم الاحتفاظ بلغة التعبير ذات الشجرة الآمنة ومفسر العمليات الموجودين، وليس استبدالهما بلغة نصية جديدة. لا يوجد إضافة لخدمة ذكاء اصطناعي أو إرسال قياسات للخارج.
- تحققت الاختبارات من رفض قراءة وكتابة بجلسة صادرة لنظام آخر على المسارات المشمولة، وعدم إفساد البيانات، ورفض استبدال تصميم تغيّر من جلسة أخرى. اختُبرت الإضافات بعمليتين ومجلدين مؤقتين مختلفين وحظر الثقة. لا تعني هذه النتائج إثباتاً لعزل نظام التشغيل أو لجميع واجهات الخدمة. يعمل كود الإضافات الموثوق بإذن صريح؛ لا تعتمد على فصل العملية لتشغيل شيفرة غير موثوقة.
- الأقسام التي تمر عبر بوابة التحميل (ليس ادعاء باختبار كل أداة مرئياً): `DataDesigner`, `ScreenDesigner`, `FormsDesigner`, `NavigationDesigner`, `ThemeDesigner`, `RulesDesigner`, `WorkflowsDesigner`, `BlockStudio`, `ReportsDesigner`, `QueriesDesigner`, `DashboardsDesigner`, `SecurityDesigner`, `VersionsDesigner`, `SettingsDesigner`, `SmartBuilder`, `RelationshipStudio`, `BlockDebugger`, `UnifiedDesignEnvironment`, `ComplexOperationsStudio`.

## الأداء

نفس أداة `tools/OperationsBenchmark` وبياناتها، Linux و.NET SDK 10.0.100 ووضع Release، دورة إحماء ثم 100 تنفيذ لكل سيناريو. الأرقام بالمللي ثانية. يشمل الزمن عمل قاعدة الاختبار المحلية. تحققت الأداة من الناتج في كل مرة. الأرقام ليست وعداً بزمن الاستجابة على جهاز آخر.

| الحالة | الوسيط قبل | الوسيط بعد | المئين 95 قبل | المئين 95 بعد | الناتج |
|---|---:|---:|---:|---:|---:|
| إجمالي الفاتورة | 0.550 | 0.208 | 0.858 | 0.313 | 207 |
| متوسط المبيعات | 1.337 | 1.013 | 1.528 | 1.162 | 500.5 |
| عمليات متوازية | 0.533 | 0.268 | 0.679 | 0.400 | 70 |

تم فحص حدود العمال وسجل الأحداث وتحرير موارد الفشل والإغلاق وإبطال خطط التشغيل. أضيفت قراءة الذاكرة المدارة ومجموعة العمل ووقت المعالج. لم يُنفذ اختبار تسريب طويل أو قياس ذاكرة مقارن أو قياس تشغيل واجهات Windows. لا تُعمم هذه الحالات الثلاث على أداء النظام كله.

## أدلة التحقق

- نجح بناء `HudHud360.sln` و`HudHud360.WindowsSmoke` في Release: لا أخطاء ولا تحذيرات. نجحت مطابقة أصول الهوية الثمانية في المكتبة المنشورة. شُغّلت كل حالات مشروع `HudHud360.Tests`: **741 نجاحاً، صفر إخفاق وصفر تخطٍّ**، منها 22 حالة جديدة. عولج نقص ICU في بيئة اختبار العملية المعزولة محلياً، لا بتخفيف سياسة المضيف. أضيفت ترجمة عبارة البحث الجديدة بعد فشل اختبار الترجمة ثم أُعيد تشغيل كامل المجموعة.
- اجتاز أرشيفا Windows فحص CRC وفحص ترويسات الملفات التنفيذية x64. 347 ملفاً في حمولة التطبيق تطابقت مع المحمولة، وتضيف المحمولة ملف التعليمات والعلامة فقط. يحتوي المثبت على الحمولة نفسها بايتاً ببايت. أُجري تشغيل فعلي **للشفرة المدارة للمثبّت بواسطة .NET على Linux في مجلد مؤقت**: استخراج، تثبيت جديد، ترقية، الاحتفاظ بملف بيانات تجريبي وبالنسخة السابقة ورفض الكتابة فوق علامة النسخة المحمولة. لا يشمل ذلك مضيف Windows التنفيذي أو الاختصارات أو التشغيل التلقائي أو قاعدة مستخدم حقيقية.
- لم تُشغّل WPF ولا تجربتا التثبيت والترقية على Windows. يلزم تجربة تشغيل/تحديث يدوية مع نسخ اختبار قبل اعتماد الإنتاج، وفحص الطباعة وRTL والاستعادة والتحجيم. لم يتم إثبات اكتمال جميع البنود التفصيلية A–O؛ يبيّن ملف الخريطة الحدود، ومنها الاستعادة الدائمة العامة للخطط وجدولة التقارير والفهرسة الكاملة والاختبارات المطوّلة.

## إعادة البناء

من جذر المشروع بعد تثبيت SDK 10 وPython 3 واستعادة حزم NuGet:

```powershell
dotnet restore HudHud360.sln
dotnet build HudHud360.sln -c Release
dotnet test tests/HudHud360.Tests -c Release
dotnet run --project tools/OperationsBenchmark -c Release
.\scripts\test-typography.ps1
.\scripts\publish.ps1
```

نفّذ فحص الواجهة على Windows تفاعلي. بديل النشر المتقاطع: `bash scripts/publish.sh` مع zip وPython 3. تستبدل سكربتات النشر مجلدات البناء `artifacts` و`release` فاحتفظ بنتائج القبول خارجهما أولاً. نُفّذ هنا نشر متقاطع للمشاريع الأربعة بخيار `--self-contained true -r win-x64` وتجميع ZIP ببايثون. قد تختلف بصمات إعادة البناء بسبب التوقيت والضغط.

## بصمات الحزم الثنائية SHA-256

- `HudHud360-1.1.0-Portable-win-x64.zip`: `f526bd503e7b7cf12ff793bd3b36945d10d3a8e849c0aba4c1409948b93036f8` (83,320,675 بايت)
- `HudHud360-1.1.0-Setup-win-x64.zip`: `2a81fa156588f55567288c43521238f350e6538f6673f88a0b900beb43dbc6bd` (118,704,299 بايت)

## نتائج الاختبارات حسب المجموعة

| المجموعة | الناجحة |
|---|---:|
| `AcceptanceScenarioTests` | 5 |
| `ActionEditorTests` | 14 |
| `AgentTests` | 6 |
| `AiEngineTests` | 26 |
| `AssistantRegressionTests` | 6 |
| `AutomationTests` | 9 |
| `BrandingTests` | 12 |
| `ComplexOperationsEngineTests` | 14 |
| `CoreEngineTests` | 21 |
| `DesignExperienceTests` | 11 |
| `DocumentEngineTests` | 13 |
| `DocumentModelTests` | 2 |
| `ExpressionTests` | 9 |
| `FormulaEngineTests` | 19 |
| `HudHudWarehouseAcceptanceTests` | 21 |
| `IntegrationLifecycleTests` | 10 |
| `IntegrityTests` | 4 |
| `Interface102Tests` | 10 |
| `InventoryManagementTemplateTests` | 20 |
| `LayoutTests` | 11 |
| `LicenseConfigTests` | 1 |
| `LocalizationTests` | 4 |
| `NewStudiosEngineTests` | 7 |
| `OfficeServiceAndQueryTests` | 2 |
| `OperationExpressionTests` | 38 |
| `OperationIntegrationTests` | 3 |
| `OperationParallelTests` | 8 |
| `OperationProjectionTests` | 8 |
| `PermissionTests` | 3 |
| `PlatformManagementTests` | 5 |
| `PluginIsolationTests` | 6 |
| `RbacTests` | 35 |
| `ReleaseRegressionTests` | 15 |
| `ReportEngineTests` | 27 |
| `ReportSecurityTests` | 9 |
| `ReportingTests` | 6 |
| `SchemaAndRecordTests` | 10 |
| `ScreenRc4Tests` | 24 |
| `SecurityBypassTests` | 11 |
| `SecurityPrimitivesTests` | 4 |
| `SessionGuardTests` | 2 |
| `SmartBuilderTests` | 3 |
| `SpreadsheetFeatureTests` | 26 |
| `StudioRc3Tests` | 15 |
| `StudiosRc5Tests` | 45 |
| `TransactionEngineTests` | 31 |
| `TypographyTests` | 5 |
| `UiThemeTests` | 67 |
| `WarehouseAuditTests` | 21 |
| `WarehouseTemplateTests` | 36 |
| `WorkbookTests` | 11 |
| `XlsxCompatibilityTests` | 10 |

## الملفات المعدلة (38) والجديدة (8)

- `Directory.Build.props`
- `README.md`
- `docs/Engine-Map-1.1.md`
- `docs/RC5-Inventory.md`
- `docs/Release-1.1.md`
- `docs/Tests-1.1.tsv`
- `installer/HudHud360.iss`
- `src/HudHud360.App/Runtime/Pages.cs`
- `src/HudHud360.App/Studio/StudioWindow.cs`
- `src/HudHud360.Core/Expressions/ExpressionCalculations.cs`
- `src/HudHud360.Core/Expressions/ExpressionFunctions.cs`
- `src/HudHud360.Core/Expressions/HudHudExpressionLanguage.cs`
- `src/HudHud360.Core/Localization/en.json`
- `src/HudHud360.Engines/Actions/ActionEngine.cs`
- `src/HudHud360.Engines/Blocks/BlockEngine.cs`
- `src/HudHud360.Engines/Documents/OfficeService.cs`
- `src/HudHud360.Engines/Files/AttachmentService.cs`
- `src/HudHud360.Engines/Inventory/InventoryService.cs`
- `src/HudHud360.Engines/Operations/ComplexOperationsEngine.cs`
- `src/HudHud360.Engines/Operations/OperationPlan.cs`
- `src/HudHud360.Engines/Operations/OperationProjection.cs`
- `src/HudHud360.Engines/Platform/PlatformService.Secured.cs`
- `src/HudHud360.Engines/Platform/PlatformService.cs`
- `src/HudHud360.Engines/Plugins/PluginRuntime.cs`
- `src/HudHud360.Engines/Records/QueryService.cs`
- `src/HudHud360.Engines/Records/RecordService.cs`
- `src/HudHud360.Engines/Rules/RulesEngine.cs`
- `src/HudHud360.Engines/Runtime/HudHudCoreEngine.cs`
- `src/HudHud360.Engines/Runtime/LocalCoordinator.cs`
- `src/HudHud360.Engines/Runtime/SystemDiagnostics.cs`
- `src/HudHud360.Engines/Search/SearchService.cs`
- `src/HudHud360.Engines/Security/PlatformSecurityService.cs`
- `src/HudHud360.Engines/Security/UserService.cs`
- `src/HudHud360.Engines/System/AuditService.cs`
- `src/HudHud360.Engines/System/SystemContext.cs`
- `src/HudHud360.Engines/System/SystemServices.cs`
- `src/HudHud360.Engines/Tasks/TaskService.cs`
- `src/HudHud360.Engines/Transactions/TransactionEngine.cs`
- `src/HudHud360.Engines/Versioning/VersionService.cs`
- `src/HudHud360.Engines/Warehouse/WarehouseEngine.cs`
- `src/HudHud360.Engines/Workflow/WorkflowEngine.cs`
- `src/HudHud360.Installer/Program.cs`
- `src/HudHud360.Reporting/ReportData.cs`
- `src/HudHud360.Security/UserSession.cs`
- `tests/HudHud360.Tests/CoreEngineTests.cs`
- `tests/HudHud360.Tests/PluginIsolationTests.cs`
