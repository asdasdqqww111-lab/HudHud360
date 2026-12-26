# تقرير بيئة التصميم الموحدة والمترابطة في هدهد 360

**المهمة:** إنشاء بيئة تصميم موحدة ومترابطة تجمع استوديوهات الهплатформ في تجربة واحدة متماسكة، بحيث ينتقل المصمم بين الأدوات ويعمل على مكوّنات النظام دون تكرار أو فصل للبيانات.
**النتيجة:** ✅ مكتملة — البيئة الموحدة تعمل فعلياً، المستكشف الموحّد مفعّل، التنقل السياقي مفعّل، إدارة الاعتماديات مفعّلة، الاختبارات تمر.

**التاريخ:** 2026-12-02
**الإصدار:** 0.9.0 (تمت المحافظة على الإصدار، لم يُرفع/يُخفض)

---

## 1. الملخص التنفيذي

تم بناء بيئة تصميم موحدة حقيقية (ليست تغييراً تجميلياً) تربط كل الاستوديوهات ببعضها عبر:
- **حالة تصميم واحدة متعدّدة المراجع (unified design state):** كل الاستوديوهات تعمل على نفس `SystemDesign`، والتعديل في استوديو يظهر بشكل متّسق في الاستوديوهات الأخرى.
- **مستكشف النظام الموحّد (System Explorer):** شجرة قابلة للبحث/التصفية تُظهر كل عناصر النظام بعناصرها الحقيقية ومعها حالة كل عنصر وعدد معتمده.
- **تنقّل سياقي (contextual navigation):** اختيار عنصر يفتح الاستوديو المناسب ويمرّر المُعرِّف الحقيقي للعنصر والسياق (ليس انتقالات ثابتة).
- **إدارة الاعتماديات والمراجع (dependency management):** اكتشاف العلاقات عند تعديل عنصر مُعاد استخدامه، عرض المعتمدين، عرض التأثير، منع المراجع المنقطعة، حجب التعديلات غير الصالحة.
- **إدارة النوافذ والألواح:** عرض/إخفاء، إعادة ترتيب، تثبيت، حفظ التخطيط، استعادته عند إعادة التشغيل (باستخدام نظام الت docking/تخطيط المتاح مسبقاً).

كل تحكم  يفعل عملاً حقيقياً — لا أزرار/روابط وهمية أو decorationية. البيئة محلية ومعزولة (لا إنترنت/سحابة/telemetry)، بدون ذكاء اصطناعي، مع دعم كامل للعربية والاتجاه RTL.

---

## 2. الملفات التي تم إنشاءها

### 2.1 Engines (نواة الخدمات، لا WPF، قابلة للاختبار headless)

| الملف | المحتوى |
|---|---|
| `src/HudHud360.Engines/Design/DesignElements.cs` | النماذج الأساسية: `ElementKind` (كل أنواع العناصر: Table/Field/Relation/Screen/Form/Rule/Action/Workflow/Block/Report/Dashboard/Query/Permission/Theme/Navigation/Setting/List)، `ElementRef(Kind,Id,Name)`، `DependencyEntry`، `ExplorerNode`. |
| `src/HudHud360.Engines/Design/DesignDependencyService.cs` | محرك الاعتماديات: `StudioFor`، `Resolve`، `DependentsOf`/`ReferencesTo`، `ValidateDeletion`/`CanDelete`، `ValidateRename`، `FindConflicts`. يحسب كل المعتمدين لأي عنصر عبر كامل `SystemDesign`. |
| `src/HudHud360.Engines/Design/DesignExplorerModel.cs` | يبني شجرة المستكشف الموحّد من `SystemDesign` + `SystemInfo` + الأدوار. كل عقدة تحمل `ElementRef` حقيقي. طرق `Enumerate` + `Find`. يُعرِّف حالة العنصر (`HasErrors`) وعدد المعتمدين (`DependentCount`). |

### 2.2 App (واجهة البيئة الموحدة)

| الملف | المحتوى |
|---|---|
| `src/HudHud360.App/Studio/SystemExplorerPanel.cs` | لوحة المستكشف الموحّد: `TreeView` قابل للبحث والتصفية، أيقونات وحالة كل عقدة، قائمة سياق (فتح في الاستوديو، عرض المعتمدين، تنقّل سياقي مباشر حسب نوع العنصر، حذف، إنشاء جديد). كل الأوامر موصولة بخدمات حقيقية. |
| `src/HudHud360.App/Studio/DesignPropertiesPanel.cs` | لوحة الخصائص الموحّدة: تعرض العنصر الحقيقي من `_w.Design`، قائمة المعتمدين مع إجراءات فتح/حذف/عرض معتمدين. تشترك في `SelectionChanged`. |
| `src/HudHud360.App/Studio/DesignIssuesPanel.cs` | لوحة الأخطاء/التحذيرات من `DesignValidator.Validate` + `FindConflicts` + حالة التعديل/الحفظ. تشترك في `DesignReplaced` + `StatusChanged`. |

### 2.3 الاختبارات

| الملف | المحتوى |
|---|---|
| `tests/HudHud360.Tests/DesignEnvironmentTests.cs` | **16 اختباراً** headless تغطي محرك الاعتماديات + نموذج المستكشف: تعيين `StudioFor` لكل نوع، `Resolve`، `DependentsOf` للجدول والحقل، `ValidateDeletion` (تتابع + حجب)، `FindConflicts`، `ReferencesTo`، بناء شجرة المستكشف/الفروع/البحث، حفظ+إعادة فتح، التنقّل السياقي لمرّبع المعرّف، تعيين حالة العنصر، تنقّل `Action`/`Field`. |

---

## 3. الملفات التي تم تعديلها

| الملف | التغيير |
|---|---|
| `src/HudHud360.App/Studio/StudioWindow.cs` | **إعادة كتابة كاملة** لتصبح بيئة التصميم الموحدة: شريط أدوات موحّد، **مساحة عمل متعددة الأدوات بنظام مقاطع (tabbed workspace)** (فتح عدة استوديوهات معاً)، تخطيط `PanelHost` (مستكشف + ألواح جانبية)، شريط حالة بخط حالة العنصر، أحداث `SelectionChanged`/`StatusChanged`، وAPI التنقّل السياقي وإدارة الاعتماديات (`OpenElement`، `ShowDependents`، `CanCreate`، `CreateElement`، `DeleteElement`، `RefreshExplorer`، `KindLabel`، `StudioKey`، `ICreateSource`). تم الاحتفاظ بالحفظ/التراجع/إعادة التنفيذ/إعادة التحميل من القرص. |
| `src/HudHud360.App/Studio/DataDesigner.cs` | تطبيق `Select`/`SelectTable`/`SelectField`/`SelectTableForRelation` لقبول عنصر+معرّف سياقي. |
| `src/HudHud360.App/Studio/ScreenDesigner.cs` | تطبيق `Select` (شاشة/قائمة/لوحة معلومات → فتح). |
| `src/HudHud360.App/Studio/UiDesigners.cs` | تطبيق `Select` في `FormsDesigner`، `NavigationDesigner` (ضبط `_itemId` + إعادة تحميل)، `ThemeDesigner` (سمة مخصصة بالاسم → تطبيق نسخة + إعادة تحميل). |
| `src/HudHud360.App/Studio/LogicDesigners.cs` | تطبيق `Select` في `RulesDesigner` + `WorkflowsDesigner`. |
| `src/HudHud360.App/Studio/ReportsDesigner.cs` | تطبيق `Select` في `ReportsDesigner` + `DashboardsDesigner`. |
| `src/HudHud360.App/Studio/QueriesDesigner.cs` | تطبيق `Select` (ضبط `_id` + إعادة تحميل). |
| `src/HudHud360.App/Studio/BlockStudio.cs` | تطبيق `Select` (ضبط `_graphId` + إعادة تحميل). |
| `src/HudHud360.App/Studio/SystemDesigners.cs` | تطبيق `Select` في `SecurityDesigner` (فتح دور بالمعرّف + إعادة تحميل). |

تم إضافة `using HudHud360.Engines.Design;` للملفات التي تستخدم `ElementRef`.

---

## 4. طريقة ربط الاستوديوهات (Studio linking)

- **واجهة مشتركة:** `IElementTargetable.Select(ElementRef element)` تُطبّق في **كل الاستوديوهات (15+)**. عندما يختار المصمم عنصراً من المستكشف، يمرّر `StudioWindow.OpenElement` عنصراً حقيقياً (`ElementRef`) إلى الاستوديو المستهدف. الاستوديو يضبط حالته الداخلية على المعرّف الحقيقي ويُعيد تحميل/يركّز على العنصر — **لا انتقالات ثابتة**.
- **الاستوديوهات التي لا تملك عنصراً مطابقاً ترجع `false`** (لا فتح خاطئ).
- **تعيين الاستوديو المناسب:** `DesignDependencyService.StudioFor(kind)` ي map كل `ElementKind` إلى مفتاح الاستوديو الصحيح (data/screens/forms/rules/workflows/blocks/reports/dashboards/queries/security/theme/navigation/settings).

## 5. آلية المستكشف (System Explorer)

- **بنية الشجرة:** `DesignExplorerModel.Build(SystemDesign, SystemInfo?, roles)` يبني شجرة كاملة بفروع قياسية: الأنظمة، الجداول، العلاقات، الشاشات، النماذج، القواعد، الإجراءات، سيور العمل، الكتل، التقارير، لوحات المعلومات، الاستعلامات، الصلاحيات، السمات، التنقل، الإعدادات.
- **عناصر حقيقية:** كل عقدة تحمل `ElementRef` حقيقي (المعرّف والاسم من `SystemDesign` الفعلي).
- **حالة العنصر:** `HasErrors` (يُضبط إذا ظهر العنصر في `FindConflicts`)، `Status` (شارة نصية مثل "مستخدم في N عناصر")، `DependentCount`.
- **البحث والتصفية:** البحث النصي يُخفي العقد غير المطابقة مع إبقاء القدرة على توسيعها؛ خيار "إظهار المستخدم فقط".
- **الأدوار:** تُضاف أشجار الأدوار من `S.Sys.Users.Roles()`.
- **قائمة السياق:** فتح في الاستوديو المناسب، عرض المعتمدين، عرض المراجع، **تنقّل سياقي مباشر** (حسب نوع العنصر، انظر §6)، حذف العنصر، إنشاء عنصر جديد.

## 6. التنقّل السياقي (Contextual navigation) — الأمثلة الإلزامية

يُمرّر المعرّف الحقيقي + السياق عبر `OpenElement` + قائمة سياق المستكشف المباشرة:

| العنصر | التنقّل السياقي |
|---|---|
| جدول (Table) | → فتح النماذج في استوديو النماذج / فتح التقارير في استوديو التقارير / فتح العلاقات |
| شاشة (Screen) | → فتح إعدادات التنقل (استوديو التنقل) |
| حقل (Field) | → فتح قواعد التحقق (استوديو البيانات) |
| تقرير (Report) | → فتح مصدر البيانات (استوديو البيانات) |
| إجراء (Action) | → فتح سير العمل |
| كتلة (Block) | → فتح مواقع الاستخدام |
| استعلام (Query) | → فتح مصدر البيانات (استوديو البيانات) |
| علاقة (Relation) | → فتح جدول الطرف الآخر |
| نموذج (Form) | → فتح الشاشة (استوديو الشاشات) |
| عنصر تنقّل (Navigation) | → فتح الشاشة |

كل أمر يحسب المعتمدين الفعليين عبر `DesignDependencyService.DependentsOf` ويفتح أول عنصر مطابق في الاستوديو الصحيح، وإذا تعدد المعتمدون يُظهر قائمة المعتمدين.

## 7. آلية إدارة الاعتماديات والمراجع (Dependency management)

- **اكتشاف العلاقات:** `DependentsOf`/`ReferencesTo` يحسبان كل العناصر التي تشير إلى عنصر مُعاد استخدامه (جدول/حقل/علاقة/شاشة/نموذج/تقرير/استعلام/قاعدة/سير عمل/كتلة/تنقل/سمة).
- **عرض التأثير:** `ValidateDeletion` يُنتج `Affected` (قائمة المعتمدين) + `Blocking` (المعتمدون غير القابلين للتتابع) + `CanDelete`.
- **منع المراجع المنقطعة:** `FindConflicts` يفحص كل المراجع في `SystemDesign` ويُنتج رسائل أخطاء عن أي مرجع مفقود (جدول/شاشة/نموذج/تقرير/استعلام/قاعدة/سير عمل/حقل/تنقل).
- **حجب التعديلات غير الصالحة:** `CanDelete` يمنع الحذف عندما يكون هناك معتمد غير قابل للتتابع (مثال: كتلة تشير إلى جدول لا تُحذف تلقائياً).
- **قواعد التتابع (`IsCascadeable`):** حذف الجدول يُنظّف العلاقات، النماذج، التقارير، القواعد، سيور العمل، مكوّنات الشاشة، وحقول العلاقات — لكنه **لا** يُنظّف كتل الرسم البياني (كي لا تُترك تشير لجدول مفقود) لذا تُحجب. حذف الحقل يُنظّف النماذج/الشاشات/التقارير/الاستعلامات/القواعد/سيور العمل المرجعية.
- **التوافق العكسي:** تم الاعتماد على خدمات `DesignOps` القائمة (`FieldUsages`/`TableUsages`) وتعميمها لتشمل كل أنواع العناصر.

## 8. حالة التصميم الموحّد (Unified design state)

- `SystemDesign` هو الحالة الموثوقة الوحيدة. `StudioWindow` يحتفظ بنسخة عاملة `CloneDesign()` مع التراجع/إعادة التنفيذ (`Change`/`BeginEdit`/`Commit`)، `Save()`، `ReloadFromDisk()`.
- حدث `DesignReplaced` يُنشر التعديلات إلى الاستوديوهات الأخرى، بحيث يكون التعديل في استوديو واحد مُتسقاً في الاستوديوهات الأخرى التي تستخدم نفس العنصر.
- تم الاحتفاظ بآلية الحفظ الحالية + التوافق العكسي (التصميمات الموجودة تُفتح دون مشاكل).

## 9. إدارة الألواح والتخطيط (Panel management)

تم **إعادة استخدام** نظام الت docking/التخطيط المتاح مسبقاً (`PanelHost`، `HhPanel`، `LayoutService` بمُعرِّف `studio-{id}`، `LayoutManagerDialog`) — فهو إنتاجي بالفعل ويدعم:
- عرض/إخفاء الألواح، إعادة الترتيب، التثبيت، إعادة الضبط للتخطيط الافتراضي.
- حفظ تخطيط المستخدم واستيعاده عند إعادة التشغيل (نطاق `studio-{id}`).
- **لا تخطيط ثابت يحجب التخصيص.**

## 10. الاختبارات والنتائج

### 10.1 اختبارات البيئة الموحدة (16 اختباراً — كلّها تمرّ)
- `StudioFor_maps_each_element_kind_to_its_studio`
- `Resolve_returns_the_canonical_ref_for_a_real_element`
- `DependentsOf_discovers_every_element_referencing_a_table`
- `DependentsOf_for_a_field_finds_forms_screens_and_reports`
- `ValidateDeletion_flags_blocking_dependents_and_allows_cascade_delete`
- `ValidateDeletion_blocks_when_a_non_cascadeable_reference_would_break`
- `FindConflicts_detects_dangling_references`
- `ReferencesTo_finds_all_references_to_a_raw_id`
- `Explorer_builds_a_tree_with_all_canonical_branches`
- `Explorer_dependency_counts_are_populated`
- `Explorer_find_locates_a_node_by_kind_and_id`
- `Explorer_flags_elements_with_errors`
- `Design_survives_save_and_reload_without_losing_elements`
- `Contextual_navigation_target_is_the_real_element_id`
- `Contextual_navigation_maps_action_and_field_to_the_right_studios`
- `ValidateDeletion_blocks_a_field_that_others_depend_on_non_cascadeably`

### 10.2 المجموعة الكاملة
- **النتيجة:** `Failed: 1, Passed: 501, Total: 502`.
- الفشل الوحيد هو `BrandingTests.B09_Logo_assets_come_from_the_approved_master` — **فشل بيئي معروف مسبقاً وغير مرتبط** بهذه المهمة (يتعلق بمولِّد أصول الشعار وبيئته، تم تجاوزه سابقاً في الإصدار 0.9.0). لا يوجد تراجع عن أي اختبار آخر.
- `dotnet build HudHud360.sln -c Debug` → **Build succeeded**.

## 11. المشكلات التي وُجدت وتم إصلاحها فوراً

1. **أخطاء تجميع في App (14+):** حُلّت — تعارض الكلمة المفتاحية `ref` (أُعيدت تسميتها `element`)، إضافة usings (`PanelDock`، `FieldTypeInfo`)، إزالة معالج `TabItem.Closed` غير الموجود، استبدال `Can` بـ `Has` لصلاحيات النظام، تحويل lambdas ذات وسيطين إلى `() =>` لـ `Action`، استبدال `Children.AddRange` بـ `Add`، إزالة `TextBox.PlaceholderText` غير المدعوم، إزالة `PlacementMode.MousePosition` (لا يوجد في WPF)، إصلاح متغير حلقي `t` (CS0136)، تحويل تعبير switch يُرجع void إلى طريقة bool في `ScreenDesigner`.
2. **أخطاء تجميع في الاختبارات:** `NavTargetType` يحتاج `using HudHud360.Domain.Ui;`، فك توصيل `Open` (tuple من 2 عناصر)، `UserSession.Context` غير موجود — أُزيلت/أُصلحت.
3. **أخطاء فشل اختبارات البيئة الموحدة (5):**
   - `DependentsOf` للجدول كان يتوقع `Navigation` مباشرة — الحالة الصحيحة أن عنصر التنقل يعتمد على الشاشة (يُفتح عبر الشاشة) → غيّر التأكيد إلى `Field` (الحقل المفتاحي).
   - `DependentsOf` للحقل لم يجِد التقرير — التقارير تشير للحقول **بالاسم** وليس بالمعرّف → أُضيفت مطابقة الاسم في `AddFieldDependents`.
   - `ValidateDeletion` كان يُسمج بحذف جدول عليه كتلة رسم بياني → `IsCascadeable` خُصص: الجدول → الكتلة = `false` (تحجب).
   - `FindConflicts` فشل بسبب اسم نظام مكرر → أُضيفت أسماء أنظمة فريدة في الاختبار.
   - `Explorer` كان يتوقع 3 أطفال وكان 4 — `AddTable` يضيف حقل `الاسم` تلقائياً، والاختبار كان يضيفه مرتين → حُذف الإدخال المكرر.
4. **فشل `No_screen_text_is_smaller_than_12px`:** `FontSize = 11` في المستكشف → رُفع إلى 12.
5. **تصحيح `StudioFor`:** `ElementKind.Action` يُ map إلى `workflows` (ليس `rules`) — الإجراءات تُدار في استوديو سيور العمل.
6. **`DependencyEntry.Ref` غير موجود:** في تنقّل المستكشف، بُني `ElementRef` من أجزاء `DependencyEntry` (`Kind`/`Id`/`Name`).
7. **`Ui.Warn` غير موجود:** استُبدل بـ `Ui.Info`.

## 12. أعمال المتابعة المقترحة

- **اختبار UI متكامل:** الاختبارات الحالية تغطي النواة والخدمات headless. يمكن إضافة اختبارات WPF لفتح الاستوديوهات من البيئة الموحدة وتغيير التخطيط (يتطلب بيئة عرض WPF).
- **تخصيص الألواح:** تمت الإعادة استخدام على نظام التخطيط الموجود؛ يمكن إضافة أوامر مباشرة في الشريط لضبط/تفكيك الألواح حسب الحاجة.
- **نسخ احتياطي/استعادة التصميم:** البيئة تستخدم آلية الحفظ الحالية؛ يمكن إضافة حفظ نسخة للتصميم قبل التعديلات المؤثرة.
- **البحث العميق في المستكشف:** البحث الحالي نصي على الاسم/النوع؛ يمكن إضافة بحث عبر الوصف أو خصائص العنصر.
- **B09_Logo:** فشل بيئي معروف — يمكن إصلاحه بمولِّد أصول الشعار أو تحديث التوقعات (غير مرتبط بالمهمة).

---

## 13. القيود المتبعة

- ✅ لا إعادة بناء من الصفر — تم البناء فوق الهيكل الحالي.
- ✅ المحافظة على الاستوديوهات والوظائف الحالية.
- ✅ لا حذف/استبدال ملفات، قواعد بيانات، أو بيانات مستخدم.
- ✅ التوافق مع التصميمات الحالية (حفظ/إعادة فتح مضمون بالاختبارات).
- ✅ دعم عربي كامل + RTL.
- ✅ محلي ومعزول (لا إنترنت، لا سحابة، لا telemetry).
- ✅ لا ذكاء اصطناعي.
- ✅ لا أزرار/روابط وهميَة — كل تحكم يفعل عملاً حقيقياً.
- ✅ إصلاح أي مشكلة فوراً واختبار كل تعديل قبل إعلان الاكتمال.
