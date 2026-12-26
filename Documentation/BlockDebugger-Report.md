# تقرير مصحح الكتل (Block Debugger) في هدهد 360

تم بناء **مصحح احترافي حقيقي** داخل Block Studio، مرتبط فعلياً بتنفيذ محرك الكتل (Block Engine) — ليس مجرد واجهة زخارفية. يفهم المصمم تنفيذ الكتل خطوة بخطوة، ويراقب القيم والمتغيرات، ويحدد مواضع الأخطاء.

## 1. النتيجة الشاملة

| المتطلب | الحالة |
|---|---|
| التحكم المتصل بالمحرك الحقيقي | ✅ تشغيل/إيقاف/متابعة/إيقاف/دخول/تخطي/خروج/إعادة |
| نقاط التوقف (إضافة/حذف/تعطيل/تمكين/قائمة/قفز) | ✅ تتوقف التنفيذ فعلياً عند النقطة |
| نظام التتبع (الكتلة الحالية/المُنفذة/غير المُنفذة/الترتيب/الزمن/المدخلات/المخرجات/الشرط/النجاح/الفشل/الخطأ) | ✅ مع قفز من مدخل إلى الكتلة |
| لوحة المتغيرات (اسم/نوع/قيمة/نطاق/مصدر/حالة) | ✅ قيم حقيقية، حجب القيم السرية |
| سجل التنفيذ (ترتيب/نوع/كتلة/حالة/رسالة/خطأ/بحث/تصفية/مسح/نسخ/قفز/عربية) | ✅ منفصل عن سجل التدقيق |
| تكامل المحرك (Block Studio/Rules/Workflow/Action) | ✅ الدخول في نقطة موحدة دون كسر التوافق |
| إدارة الأخطاء (توقف/تحديد المسؤول/رسالة/تفصيل/قفز) | ✅ |
| الأداء/الثبات (لا تجمد/لا تسرب/لا تغيير بيانات إنتاجية/لا حجب محرك) | ✅ DryRun يفصل التصحيح عن البيانات |
| الاختبارات | ✅ **22/22** اختبار مصحح تمر، كامل suite **566/1/567** (الفشل الوحيد `B09_Logo` موجود مسبقاً ويعتمد على البيئة) |

## 2. الملفات والclasses الجديدة

- **`src/HudHud360.Engines/Blocks/BlockDebugModels.cs`** — DTOs للتصحيح: `BlockTraceKind` (Enter/Exit/Condition/Flow/Error/Stop/Resume)، `BlockTraceStatus`، `BlockTraceEvent`، `BlockVariableView`، `BlockLogEntry`، `BlockBreakpoint`، `BlockDebugDecision`، `BlockStepMode`.
- **`src/HudHud360.Engines/Blocks/BlockDebugController.cs`** — وحدة تحكم منفصلة عن الـ UI (قابلة للاختبار)، مرتبطة بالمحرك. تحتوي على:
  - نقاط التوقف: `SetBreakpoint` / `RemoveBreakpoint` / `ToggleBreakpoint` / `SetBreakpointEnabled` / `GetBreakpoints` / `HasBreakpoint`.
  - التتبع/المتغيرات/سجل التصحيح المؤقت (منفصل عن سجل التدقيق).
  - `EnterNode` مُعطى بـ `SemaphoreSlim` يُوقف thread المحرك فعلياً عند التوقف.
  - أوامر: `Continue` / `StepInto` / `StepOver` / `StepOut` (تعود `bool`، تُطلق البوابة فقط عند التوقف)، `Stop` / `Restart` / `ClearView` / `CopyError`، و `WaitForPause`.
  - الرؤى: `GetTrace` / `GetLog` / `SearchLog` / `GetVariables` (يحجب `FieldType.Secret` كـ ••••).
- **`src/HudHud360.App/Studio/BlockDebugger.cs`** — واجهة المصحح (أربعة ألواح: تتبع التنفيذ، المتغيرات، سجل التنفيذ، نقاط التوقف) مع شريط أدوات التحكم، ونافذة تحديث دوري (`DispatcherTimer`) دون تجمد، ودعم قفز إلى الكتلة المحددة على الشبكة.

## 3. تعديلات المحرك

**`src/HudHud360.Engines/Blocks/BlockEngine.cs`** — تم دمج التصحيح في نواة التنفيذ الحقيقية:
- `BlockRunContext.Debug` (`BlockDebugController?`): `RunAsync` ينشئ المتحكم، يستدعى `StartRun`/`FinishRun`، ويلفّ التنفيذ بـ try/catch (`OperationCanceledException` → "أُلغي التنفيذ"، `Exception` → `ReportError` + `FailedNodeId` + `FinishRun`).
- `Runner.CaptureInputs(node)` — يقرأ مدخلات الكتلة من ذاكرة المخرجات/المصدر الخارجي/خصائص العقدة (لا يُعيد تقييم).
- `Runner.Execute` و `Runner.EvaluatePure` مُدمجان ببوابة `EnterNode` (عند Abort تُلقى `OperationCanceledException`)، catch يبلغ عن الأخطاء، finally يستدعى `ExitNode`.
- كتلة `cond.if` تستدعى `ReportCondition`.

## 4. أدوات التحكم المطبقة

تشغيل، توقف، متابعة، دخول خطوة، تخطي خطوة، خروج خطوة، إعادة، نقاط توقف (إضافة/حذف/تبديل/قائمة/قفز)، متابعة حتى نقطة توقف.

## 5. كتل مُختبرة

`auto.start`، `calc.bool`، `cond.if`، `cond.compare`، `valid.assert`، `data.query`، `action.message`، `notify.send`، `txn.run` — أنواع مُتنوعة من التركيب والبيانات والشرطي والتحقق.

## 6. نتائج الاختبارات

- فئة `Category=BlockDebugger`: **22 Pass / 0 Fail**.
- كامل suite: **566 Pass / 1 Fail / 567** — الفشل الوحيد `B09_Logo_assets` موجود مسبقاً، يعتمد على البيئة، لا علاقة له بهذا العمل.

## 7. المشكلات التي اكتشفت وأُصلحت

1. **`WaitForPause` يعود false رغم التوقف** — علّجته أعلام `_started`/`_finished` وجعلت `WaitForPause` يعود false عند `_finished`.
2. **`EnterNode` يعود قبل أن يُعطي** — كان هناك `return` داخل `lock` يُخرج الدالة قبل `_gate.Wait()`. أُعيد كتابة `EnterNode` ليُعطي خارج القفل.
3. **عمق الخريطة خطأ** — `EnterCall`/`ExitCall` كانت تضخم العمق لكل استدعاء. صار العمق = `ctx.Depth` (عمق تداخل الخريطة)، وحُلّت اختبارات دخول/تخطي/خروج الخطوة.
4. **`FailedNodeId` يُنسب للعقدة الخاطئة** — أصبح `FailedNodeId = ex is BlockFailure bf ? bf.NodeId : runner.CurrentNode`.
5. **أسبقية العمليات في واجهة تبديل نقطة التوقف** — أُصلح التعبير لتجميع العقدة المحددة أولاً.
6. **اختلاف تطبيع الأحرف العربية (NFC/NFD) في التأكيدات** — أُضيفت مقارنة مطبّقة في الاختبارات.
7. **رسم اختبار Multi_type غير صالح** (عقد مخرجات صافية لا تُوصل) — أُضيف `cond.if` لتجميع مخرجات `cond.compare`.

## 8. الحدود التقنية المتبقية

- التصحيح يُنفذ في وضع **DryRun** لضمان عدم تغيير بيانات الإنتاج أثناء التصحيح (وبالتالي المتغيرات/المخرجات تُعرض من تنفيذ فعلي دون كتابة).
- تعديل قيم المتغيرات أثناء التنفيذ غير مدعوم (كما هو مطلوب: لا يُسمح إلا عند دعم المحرك له بأمان).
- Jump-to-block يركّز ويميز العقدة على الشبكة؛ القفز المطلق إلى الإحداثيات ممكن لكن التمييز هو الآلية القياسية.
- واجهة WPF تعمل على Windows desktop (المشروع يعتمد على WPF).
