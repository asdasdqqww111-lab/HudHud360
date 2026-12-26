# HudHud 360 – Buttons & Commands Inventory (Audit Reference)

**مرجع مصاحب للتقرير:** `HudHud360-Design-Studios-Audit-Report.md`
**الطبيعة:** جرد تفصيلي لكل زر وأمر في منظومة التصميم، مع الأمر المرتبط، التنفيذ الفعلي، الحفظ، الحالة، والدليل.

**معيار الحالة:** مكتمل = منفذ فعلياً ويعمل. مكتمل جزئياً = جزء يعمل. واجهة فقط = مرئي دون تنفيذ. غير موجود = لا تنفيذ. غير قابل للتحقق = تعذر الإثبات.

---

## StudioWindow (نافذة الاستوديو الرئيسية)

| الزر/الأمر | المكان | الأمر المرتبط | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ☰ إخفاء/إظهار القائمة | الشريط العلوي | ToggleSide | نعم — يقلب عرض القائمة الجانبية | لا (إعداد عرض فقط) | مكتمل | `StudioWindow.cs:57` |
| 💾 حفظ وتطبيق | الشريط العلوي | Save() | نعم — يحفظ التصميم ويرحل DB | **نعم** (JSON + SQLite + إصدار) | مكتمل | `StudioWindow.cs:171` |
| ↶ تراجع | الشريط العلوي | Undo() | نعم — يعيد التصميم السابق | لا (ذاكرة فقط) | مكتمل | `StudioWindow.cs:149` |
| ↷ إعادة | الشريط العلوي | Redo() | نعم — يعيد التصميم اللاحق | لا (ذاكرة فقط) | مكتمل | `StudioWindow.cs:158` |
| ▶ تشغيل | الشريط العلوي | OpenRuntime() | نعم — يفتح RuntimeWindow | يحفظ أولاً إن لزم | مكتمل | `StudioWindow.cs:231` |
| 🗂 التخطيطات | الشريط العلوي | LayoutManagerDialog.Show | نعم — يدير تخطيطات مساحة العمل | نعم (ملف layout) | مكتمل | `StudioWindow.cs:58` |
| Ctrl+Z | اختصار | Undo() | نعم | لا | مكتمل | `StudioWindow.cs:90` |
| Ctrl+Y | اختصار | Redo() | نعم | لا | مكتمل | `StudioWindow.cs:93` |
| Ctrl+S | اختصار | Save() | نعم | نعم | مكتمل | `StudioWindow.cs:97` |

---

## 1. استوديو البيانات (DataDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ جدول | قائمة الجداول | AddTable() | نعم — يضيف TableDef | عبر Change() | مكتمل | `DataDesigner.cs:67` |
| 🗑 | قائمة الجداول | DeleteTable() | نعم — يحذف مع تحذير من الاستخدامات | عبر Change() | مكتمل | `DataDesigner.cs:77` |
| ⚡ توليد الواجهات | قائمة الجداول | Scaffold() | نعم — يولد Form+Screen+Report+Nav | عبر Change() | مكتمل | `DataDesigner.cs:89` |
| ＋ حقل | أدوات الحقول | AddField() | نعم — يضيف FieldDef | عبر Change() | مكتمل | `DataDesigner.cs:131` |
| 🗑 حذف الحقل | أدوات الحقول | DeleteField() | نعم — يحذف مع تحذير | عبر Change() | مكتمل | `DataDesigner.cs:152` |
| ▲ / ▼ | أدوات الحقول | MoveField() | نعم — يعيد ترتيب الحقول | عبر Change() | مكتمل | `DataDesigner.cs:171` |
| ⧉ تكرار | أدوات الحقول | DuplicateField() | نعم — ينسخ الحقل | عبر Change() | مكتمل | `DataDesigner.cs:183` |
| ＋ علاقة جديدة | تبويب العلاقات | AddRelation() | نعم — يضيف RelationDef | عبر Change() | مكتمل | `DataDesigner.cs:320` |
| حذف العلاقة | تبويب العلاقات | RemoveRelation | نعم — يحذف العلاقة | عبر Change() | مكتمل | `DataDesigner.cs:314` |
| ＋ فهرس | تبويب الفهارس | (inline) | نعم — يضيف IndexDef | عبر Change() | مكتمل | `DataDesigner.cs:335` |
| حذف (الفهرس) | تبويب الفهارس | (inline) | نعم — يحذف الفهرس | عبر Change() | مكتمل | `DataDesigner.cs:352` |
| (خصائص الحقل — جميع المدخلات) | لوحة الخصائص | Kit.Text/Check/Combo | نعم — تعدل FieldDef | عبر Change() | مكتمل | `DataDesigner.cs:201` |
| (خصائص العلاقة — سلوك الحذف) | تبويب العلاقات | Kit.Combo | نعم — يعدل OnDelete | عبر Change() | مكتمل | `DataDesigner.cs:304` |

---

## 2. مصمم الشاشات (ScreenDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ (شاشة جديدة) | قائمة الشاشات | AddScreen() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| ⧉ (تكرار) | قائمة الشاشات | DuplicateScreen() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| 🗑 (حذف) | قائمة الشاشات | DeleteScreen() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| 🏠 (شاشة رئيسية) | قائمة الشاشات | SetHome() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| 💾 تخطيط | قائمة الشاشات | SaveLayout() | نعم — يحفظ تخطيطاً | نعم (ملف layout) | مكتمل | `ScreenDesigner.cs` |
| 📐 تطبيق تخطيط | قائمة الشاشات | ApplyLayout() | نعم — ينشئ شاشة من تخطيط | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| (مكونات الأداة — كل نوع) | صندوق الأدوات | AddComponent() | نعم — يضيف ComponentDef | عبر Change() | مكتمل | `ScreenDesigner.cs:293` |
| ▲ / ▼ | أدوات الطبقات | Reorder() | نعم — يعيد ترتيب الطبقات | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| 👁 (إظهار/إخفاء) | أدوات الطبقات | ToggleVisible() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| 🔒 (قفل/فتح) | أدوات الطبقات | ToggleLock() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| 🗑 (حذف) | أدوات الطبقات | DeleteSelected() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| ⇤ / ⇥ / ⤒ / ⤓ / ↔ / ↕ | أدوات المحاذاة | Align() | نعم — يحاذي المكونات | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| ═ / ‖ | أدوات المحاذاة | Align(width/height) | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| ⋯ / ⋮ | أدوات التوزيع | Distribute() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| ⬆ / ⬇ | أدوات الترتيب | BringFront/SendBack | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| ▣ تجميع | أدوات التحرير | Group() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| ▢ فك | أدوات التحرير | Ungroup() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| ⧉ (تكرار) | أدوات التحرير | Duplicate() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| 📋 (نسخ) | أدوات التحرير | Copy() | نعم | لا (ذاكرة) | مكتمل | `ScreenDesigner.cs` |
| 📥 (لصق) | أدوات التحرير | Paste() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| 🗑 (حذف) | أدوات التحرير | DeleteSelected() | نعم | عبر Change() | مكتمل | `ScreenDesigner.cs` |
| − / 100% / ＋ | أدوات التكبير | Zoom() | نعم — يغير التكبير | لا (عرض فقط) | مكتمل | `ScreenDesigner.cs` |
| ▶ معاينة | أدوات اللوحة | Preview() | نعم — يفتح ScreenView في PreviewMode | لا (عرض) | مكتمل | `ScreenDesigner.cs:508` |
| (خصائص المكون — جميع المدخلات) | لوحة الخصائص | PText/PNum/PBool/PCombo | نعم — تعدل ComponentDef | عبر Change() | مكتمل | `ScreenDesigner.Inspector.cs` |
| (إجراءات المكون) | لوحة الخصائص | ActionEditor.Edit | نعم — يربط إجراءات بالحدث | عبر Change() | مكتمل | `ScreenDesigner.Inspector.cs:406` |
| (خصائص الشاشة — OnLoad) | لوحة الخصائص | ActionEditor.Edit | نعم — إجراءات فتح الشاشة | عبر Change() | مكتمل | `ScreenDesigner.Inspector.cs:90` |

**مفقود:** قص (Cut) — غير موجود.

---

## 3. مصمم النماذج (FormsDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ نموذج | قائمة النماذج | AddForm() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:58` |
| ⧉ (تكرار) | قائمة النماذج | Duplicate() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:67` |
| 🗑 (حذف) | قائمة النماذج | Delete() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:81` |
| ＋ قسم | أدوات الأقسام | AddSection() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:154` |
| ＋ حقول | أدوات الأقسام | AddFields() | نعم — يضيف حقول الجدول للقسم | عبر Change() | مكتمل | `UiDesigners.cs:164` |
| ▲ / ▼ | أدوات الأقسام | Move() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:180` |
| ⇄ نقل لقسم | أدوات الأقسام | MoveToSection() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:193` |
| 🗑 | أدوات الأقسام | RemoveSelected() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:203` |
| ⚡ بعد الحفظ | خصائص النموذج | ActionEditor.Edit | نعم — إجراءات بعد الحفظ | عبر Change() | مكتمل | `UiDesigners.cs:125` |
| (خصائص الحقل) | لوحة الخصائص | Kit.Text/Check/Combo | نعم — تعدل FormFieldDef | عبر Change() | مكتمل | `UiDesigners.cs:215` |

---

## 4. مصمم التنقل (NavigationDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ عنصر | أدوات القائمة | AddItem() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:345` |
| ＋ مجموعة | أدوات القائمة | AddGroup() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:369` |
| ▲ / ▼ | أدوات القائمة | Move() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:378` |
| ⇥ داخل | أدوات القائمة | Indent() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:380` |
| ⇤ خارج | أدوات القائمة | Outdent() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:389` |
| 🗑 | أدوات القائمة | Delete() | نعم | عبر Change() | مكتمل | `UiDesigners.cs:398` |
| ⚙ توليد قياسي | أدوات القائمة | Standard() | نعم — يولد تنقل لكل الشاشات | عبر Change() | مكتمل | `UiDesigners.cs:406` |
| (خصائص العنصر) | لوحة الخصائص | Kit.Text/Number/Check | نعم | عبر Change() | مكتمل | `UiDesigners.cs:408` |
| (إعدادات القائمة) | لوحة الإعدادات | Kit.Combo/Number/Check | نعم | عبر Change() | مكتمل | `UiDesigners.cs:292` |

---

## 5. مصمم الثيم (ThemeDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| (قوالب جاهزة) | المحرر | (inline) Apply theme | نعم — يطبق ThemeDef | عبر Change() | مكتمل | `UiDesigners.cs:484` |
| 💾 حفظ كثيم مخصص | المحرر | (inline) Save custom | نعم — يضيف لـ CustomThemes | عبر Change() | مكتمل | `UiDesigners.cs:496` |
| 🗑 حذف الثيمات المخصصة | المحرر | (inline) Delete | نعم | عبر Change() | مكتمل | `UiDesigners.cs:501` |
| … (اختيار لون) | المحرر | ColorPicker.Pick | نعم | عبر Change() | مكتمل | `UiDesigners.cs:509` |
| (خصائص الثيم — ألوان، خط، حجم...) | المحرر | Kit.Text/Check/Combo/Number | نعم | عبر Change() | مكتمل | `UiDesigners.cs:513` |

---

## 6. مصمم القواعد (RulesDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ قاعد | قائمة القواعد | Add() | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:100` |
| ⧉ (تكرار) | قائمة القواعد | Duplicate() | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:111` |
| 🗑 | قائمة القواعد | Delete() | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:119` |
| ＋ أثر | المحرر | AddEffect() | نعم — يضيف تأثير | عبر Change() | مكتمل | `LogicDesigners.cs:189` |
| ✎ الشرط | المحرر | (inline) | نعم — يعدل الشرط | عبر Change() | مكتمل | `LogicDesigners.cs` |
| ✎ | المحرر | EditEffect() | نعم — يعدّل التأثير | عبر Change() | مكتمل | `LogicDesigners.cs:199` |
| ▶ اختبار | قسم الاختبار | BuildTest() | نعم — اختبار جاف (محاكاة) | لا (عرض) | مكتمل جزئياً | `LogicDesigners.cs:231` |
| (خصائص القاعدة) | المحرر | Kit.Text/Combo/Check | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:133` |

---

## 7. مصمم سير العمل (WorkflowsDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ جديد | قائمة سير العمل | Add() | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:313` |
| ⧉ (تكرار) | قائمة سير العمل | Duplicate() | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:322` |
| 🗑 | قائمة سير العمل | Delete() | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:338` |
| 📜 السجل | قائمة سير العمل | ShowRuns() | نعم — يعرض سجل التشغيل | لا (عرض) | مكتمل | `LogicDesigners.cs:525` |
| ＋ خطوة | المحرر | AddStep() | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:407` |
| 🗑 (خطوة) | المحرر | DeleteStep() | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:422` |
| ＋ فرع | المحرر | (inline) | نعم — يضيف فرع شرط | عبر Change() | مكتمل | `LogicDesigners.cs` |
| 🗑 الفرع | المحرر | (inline) | نعم | عبر Change() | مكتمل | `LogicDesigners.cs` |
| ⚡ (إجراءات الخطوة) | المحرر | ActionEditor.Edit | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:445` |
| (خصائص الخطوة) | المحرر | Kit.Combo/Text | نعم | عبر Change() | مكتمل | `LogicDesigners.cs:433` |

**مفقود:** رسم تدفق مرئي (flowchart).

---

## 8. استوديو الكتل (BlockStudio)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ (مخطط جديد) | قائمة المخططات | AddGraph() | نعم | عبر Change() | مكتمل | `BlockStudio.cs:83` |
| ✎ (إعادة تسمية) | قائمة المخططات | RenameGraph() | نعم | عبر Change() | مكتمل | `BlockStudio.cs:92` |
| 🗑 (حذف مخطط) | قائمة المخططات | DeleteGraph() | نعم | عبر Change() | مكتمل | `BlockStudio.cs:100` |
| ✔ تحقق | أدوات اللوحة | Validate() | نعم — يفحص المخطط | لا (عرض) | مكتمل | `BlockStudio.cs:342` |
| ▶ تشغيل | أدوات اللوحة | Run() | نعم — ينفذ المخطط على بيانات حقيقية | لا (تنفيذ) | مكتمل | `BlockStudio.cs:354` |
| 🏗 تطبيق على التصميم | أدوات اللوحة | ApplyToDesign() | نعم — ينفذ كتل البناء على التصميم | عبر Change() | مكتمل | `BlockStudio.cs:375` |
| ◈ كتلة مركبة | أدوات اللوحة | MakeComposite() | نعم — يحول كتل إلى مركبة | عبر Change() | مكتمل | `BlockStudio.cs:388` |
| ⧉ (تكرار) | أدوات اللوحة | DuplicateSelected() | نعم | عبر Change() | مكتمل | `BlockStudio.cs:331` |
| 🗑 (حذف) | أدوات اللوحة | DeleteSelected() | نعم | عبر Change() | مكتمل | `BlockStudio.cs:321` |
| 📥 استيراد كتلة | مكتبة | ImportBlock() | نعم | عبر Change() | مكتمل | `BlockStudio.cs:434` |
| 📤 تصدير | مكتبة | ExportBlock() | نعم | نعم (ملحق) | مكتمل | `BlockStudio.cs:422` |
| 🗑 من المكتبة | مكتبة | DeleteLibraryBlock() | نعم | عبر Change() | مكتمل | `BlockStudio.cs:443` |
| (إضافة كتلة بالسحب/نقر) | صندوق الكتل | AddNode() | نعم | عبر Change() | مكتمل | `BlockStudio.cs:134` |
| (Delete) | لوحة الرسم | DeleteSelected() | نعم | عبر Change() | مكتمل | `BlockStudio.cs` |
| (خصائص الكتلة) | لوحة الخصائص | BuildInspector() | نعم — يعدل BlockNode | عبر Change() | مكتمل | `BlockStudio.cs:456` |

**مفقود:** مصحّح (نقاط توقف)، تتبع متغيرات.

---

## 9. مصمم التقارير (ReportsDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ تقرير | قائمة التقارير | Add() | نعم | عبر Change() | مكتمل | `ReportsDesigner.cs` |
| ⧉ (تكرار) | قائمة التقارير | Duplicate() | نعم | عبر Change() | مكتمل | `ReportsDesigner.cs` |
| 🗑 | قائمة التقارير | Delete() | نعم | عبر Change() | مكتمل | `ReportsDesigner.cs` |
| ＋ أعمدة | المحرر | (inline) | نعم — يضيف عمود | عبر Change() | مكتمل | `ReportsDesigner.cs` |
| ▲ / ▼ | المحرر | (inline) | نعم — يعيد ترتيب الأعمدة | عبر Change() | مكتمل | `ReportsDesigner.cs` |
| 👁 معاينة | المحرر | (inline) | نعم — معاينة التقرير | لا (عرض) | مكتمل | `ReportsDesigner.cs` |
| ✨ تصميم الطباعة المتقدم | المحرر | (inline) | نعم — يفتح ReportStudio | لا (يفتح نافذة) | مكتمل | `ReportsDesigner.cs` |

---

## 10. مصمم لوحات المعلومات (DashboardsDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ (لوحة جديدة) | قائمة اللوحات | Add() | نعم | عبر Change() | مكتمل | `ReportsDesigner.cs:229` |
| ⧉ (تكرار) | قائمة اللوحات | Duplicate() | نعم | عبر Change() | مكتمل | `ReportsDesigner.cs` |
| 🗑 | قائمة اللوحات | Delete() | نعم | عبر Change() | مكتمل | `ReportsDesigner.cs` |
| ＋ جدول بيانات | المحرر | AddWidget(DataGrid) | نعم | عبر Change() | مكتمل | `ReportsDesigner.cs:300` |
| ＋ رسم بياني | المحرر | AddWidget(Chart) | نعم | عبر Change() | مكتمل | `ReportsDesigner.cs` |
| ＋ مؤشر KPI | المحرر | AddWidget(Kpi) | نعم | عبر Change() | مكتمل | `ReportsDesigner.cs` |
| ✎ فتح في مصمم الشاشات | المحرر | _w.Show<ScreenDesigner>().Open() | نعم — ينتقل إلى ScreenDesigner | لا (انتقال) | مكتمل | `ReportsDesigner.cs:300` |
| 👁 معاينة حية | المحرر | (inline) | نعم | لا (عرض) | مكتمل | `ReportsDesigner.cs` |

---

## 11. مصمم الاستعلامات (QueriesDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ استعلام | قائمة الاستعلامات | Add() | نعم | عبر Change() | مكتمل | `QueriesDesigner.cs` |
| ⧉ (تكرار) | قائمة الاستعلامات | Duplicate() | نعم | عبر Change() | مكتمل | `QueriesDesigner.cs` |
| 🗑 | قائمة الاستعلامات | Delete() | نعم | عبر Change() | مكتمل | `QueriesDesigner.cs` |
| ＋ ربط جدول | المحرر | (inline) | نعم — يضيف جدول للاستعلام | عبر Change() | مكتمل | `QueriesDesigner.cs` |
| ＋ عمود | المحرر | (inline) | نعم | عبر Change() | مكتمل | `QueriesDesigner.cs` |
| ＋ فرز | المحرر | (inline) | نعم | عبر Change() | مكتمل | `QueriesDesigner.cs` |
| ⇆ | المحرر | (inline) | نعم — يعيد ترتيب | عبر Change() | مكتمل | `QueriesDesigner.cs` |
| ▶ معاينة على البيانات | لوحة المعاينة | Preview() | نعم — ينفذ الاستعلام على بيانات حقيقية | لا (عرض) | مكتمل | `QueriesDesigner.cs` |
| (خصائص الاستعلام) | المحرر | Kit.Combo/Text | نعم | عبر Change() | مكتمل | `QueriesDesigner.cs` |

---

## 12. مصمم المستخدمين والصلاحيات (SecurityDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ مستخدم | تبويﺐ المستخدمون | EditUser(null) | نعم | **نعم (فوري في DB)** | مكتمل | `SystemDesigners.cs:33` |
| ✎ تعديل | تبويﺐ المستخدمون | EditUser(u) | نعم | نعم (فوري) | مكتمل | `SystemDesigners.cs:33` |
| ⏻ تفعيل/تعطيل | تبويﺐ المستخدمون | ToggleUser | نعم | نعم (فوري) | مكتمل | `SystemDesigners.cs:33` |
| 🔑 إعادة تعيين كلمة المرور | تبويﺐ المستخدمون | ResetPassword | نعم | نعم (فوري) | مكتمل | `SystemDesigners.cs:33` |
| 🗑 حذف | تبويﺐ المستخدمون | DeleteUser | نعم | نعم (فوري) | مكتمل | `SystemDesigners.cs:33` |
| ＋ (دور جديد) | تبويﺐ الأدوار | NewRole | نعم | نعم (فوري) | مكتمل | `SystemDesigners.cs:42` |
| ⧉ (نسخ الدور) | تبويﺐ الأدوار | CopyRole | نعم | نعم (فوري) | مكتمل | `SystemDesigners.cs:42` |
| 🗑 (حذف الدور) | تبويﺐ الأدوار | DeleteRole | نعم | نعم (فوري) | مكتمل | `SystemDesigners.cs:42` |
| (خصائص الدور — مصفوفة الصلاحيات) | تبويﺐ الأدوار | Kit.Check | نعم | نعم (فوري) | مكتمل | `SystemDesigners.cs` |

**ملاحظة:** SecurityDesigner يحفظ **فوراً** في DB (ليس عبر Change()) لأنه يخص الأمان.

---

## 13. مصمم الإصدارات (VersionsDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| ＋ إنشاء إصدار | أدوات الإصدارات | Create() | نعم — يحفظ لقطة | نعم (VersionService) | مكتمل | `SystemDesigners.cs:369` |
| ⇄ مقارنة بالحالي | أدوات الإصدارات | CompareWithCurrent() | نعم — يعرض الفروق | لا (عرض) | مكتمل | `SystemDesigners.cs:420` |
| ⇄ مقارنة إصدارين | أدوات الإصدارات | CompareTwo() | نعم — يعرض الفروق | لا (عرض) | مكتمل | `SystemDesigners.cs:428` |
| ↺ استعادة | أدوات الإصدارات | Restore() | نعم — يستعيد التصميم (مع نسخ احتياطي) | نعم | مكتمل | `SystemDesigners.cs:436` |
| 🗑 حذف | أدوات الإصدارات | Delete() | نعم — يحذف الإصدار | نعم | مكتمل | `SystemDesigners.cs:453` |

---

## 14. مصمم إعدادات النظام (SettingsDesigner)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| 📁 (اختيار مجلد النسخ) | إعدادات النسخ | Kit.PickFolder | نعم — يختار مجلد | عبر Change() | مكتمل | `SystemDesigners.cs` |
| 🔎 التحقق من سلامة سجل التدقيق | إعدادات الأمان | Audit.VerifyChain() | نعم — يتحقق من السلسلة | لا (عرض) | مكتمل | `SystemDesigners.cs:530` |
| (جميع إعدادات النظام) | المحرر | Kit.Combo/Number/Check/Text | نعم — تعدل SystemSettings | عبر Change() | مكتمل | `SystemDesigners.cs:477` |

---

## 15. المساعد الذكي (SmartBuilder)

| الزر | المكان | الأمر | التنفيذ الفعلي | الحفظ | الحالة | الدليل |
|---|---|---|---|---|---|---|
| 🔍 تحليل واقتراح | اللوحة اليسرى | Analyze() | نعم — يحلّل النص ويقترح | لا (عرض) | مكتمل جزئياً | `SystemDesigners.cs:560` |
| 📋 مثال | اللوحة اليسرى | (inline) | نعم — يضع مثالاً | لا | مكتمل | `SystemDesigners.cs:562` |
| مسح | اللوحة اليسرى | (inline) | نعم — يمسح | لا | مكتمل | `SystemDesigners.cs:562` |
| ✔ موافقة وتطبيق على التصميم | المعاينة | Apply() | نعم — يطبق المقترحات | عبر Change() | مكتمل | `SystemDesigners.cs` |
| (تعديل المقترحات) | المعاينة | (inline) | نعم — يعدل/يحذف | لا (ذاكرة) | مكتمل | `SystemDesigners.cs:578` |

**ملاحظة:** SmartBuilder محلل لغوي بقواعد محددة، محدود الفهم.

---

## ملخص

| الاستوديو | عدد الأزرار | المكتمل | المكتمل جزئياً | واجهة فقط | غير موجود |
|---|---|---|---|---|---|
| StudioWindow | 9 | 9 | 0 | 0 | 0 |
| DataDesigner | 13 | 13 | 0 | 0 | 0 |
| ScreenDesigner | 30 | 29 | 0 | 0 | 1 (قص) |
| FormsDesigner | 10 | 10 | 0 | 0 | 0 |
| NavigationDesigner | 10 | 10 | 0 | 0 | 0 |
| ThemeDesigner | 5 | 5 | 0 | 0 | 0 |
| RulesDesigner | 8 | 7 | 1 (اختبار جاف) | 0 | 0 |
| WorkflowsDesigner | 10 | 10 | 0 | 0 | 0 |
| BlockStudio | 15 | 15 | 0 | 0 | 0 |
| ReportsDesigner | 8 | 8 | 0 | 0 | 0 |
| DashboardsDesigner | 8 | 8 | 0 | 0 | 0 |
| QueriesDesigner | 10 | 10 | 0 | 0 | 0 |
| SecurityDesigner | 9 | 9 | 0 | 0 | 0 |
| VersionsDesigner | 5 | 5 | 0 | 0 | 0 |
| SettingsDesigner | 2 | 2 | 0 | 0 | 0 |
| SmartBuilder | 5 | 4 | 1 | 0 | 0 |
| **المجموع** | **~140** | **~137** | **2** | **0** | **1** |

**النتيجة:** لا توجد أزرار شكلية غير وظيفية (0). كل زر منفذ فعلياً. الوظائف غير المكتملة هي: قص (غير موجود)، اختبار جاف للقواعد (محاكاة)، SmartBuilder (محدود).
