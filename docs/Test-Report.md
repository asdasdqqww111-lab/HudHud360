# تقرير الاختبارات

> **تصحيح 2026-12-26 (جولة التحقق على Windows):** هذا التقرير تاريخي (2026-12-02، Linux، 379 اختبارًا). أحدث نتيجة تشغيل فعلية: **811/811 ناجحة على Windows** عبر GitHub Actions (Restore/Build/Test/Publish/Inno/Office) — التفاصيل والحكم في `docs/Verification-Report-96c9fbf.md`. لا تعتمد أعداد هذا الملف التاريخي للوضع الحالي.

- **التاريخ:** 2026-12-02 19:42 (UTC)
- **البيئة:** Debian 13 (Linux x64)، معالجان، .NET SDK 10.0.404 / Runtime 10.0.15، xUnit 2.9.3
- **الأمر:** `dotnet test tests/HudHud360.Tests -c Release -m:1 --logger trx`
- **النتيجة الآلية:** **379 Passed / 0 Failed / 0 Skipped — المجموع 379**. كل الاختبارات القديمة باقية وتنجح. تطور العدد عبر الإصدارات: 57 في 1.0.0، ثم 120 في جولة التدقيق، ثم 162 في 1.1.0، ثم 240 في 1.2.0، ثم 275 في 1.3.0، ثم 311 في 1.4.0، ثم 322 في 1.4.1، ثم 358 في 1.5.0، ثم 379 في 1.5.1.
- الملف الخام: `docs/test-results.trx`
- البناء: الحل كامل (14 مشروعاً) يُبنى في Release بـ **0 تحذيرات و0 أخطاء** (Release، 2026-12-02).
- فحص الثغرات: `dotnet list HudHud360.sln package --vulnerable --include-transitive` → لا توجد حزم معرضة (14/14 مشروعاً).

## ما الذي تغطيه الاختبارات الآلية
تعمل كل الاختبارات على المحركات الحقيقية: SQLite حقيقي في مجلد مؤقت، وعمليات حقيقية لمضيف الإضافات، وملفات XLSX/DOCX حقيقية. لا يوجد Mock لقاعدة البيانات.

| المجموعة | العدد | ماذا تثبت |
|---|---|---|
| سيناريوهات القبول الخمسة + المخطط والسجلات + التقارير + السلامة + المنصة + المساعد | 57 | كما في الإصدار 1.0.0 |
| `SecurityBypassTests` | 11 | محاولات تجاوز صلاحيات الإجراءات باستدعاء المحركات مباشرة: نوع إجراء ممنوع، زر ممنوع، تجاوز صلاحية الجدول عبر محرك الإجراءات، سير العمل، مخططات الكتل، الإضافات… كلها تُرفض وتُسجَّل في التدقيق |
| `LocalizationTests` | 4 | إعدادات العرض (تاريخ/أرقام/اتجاه/لغة) وقائمة الثقافات المسموحة، ووجود ترجمة إنجليزية لكل نص ثابت في بيئة التشغيل |
| `PluginIsolationTests` | 5 | الإضافة البرمجية محظورة افتراضياً، وتعمل في عملية منفصلة بلا وصول للقاعدة، مع مهلة وحد للحجم وحد للذاكرة، ورفض الملف إذا تغيّر بصمته |
| `AgentTests` | 6 | الوكيل المحلي: لا يعمل دون موافقة، دورة كاملة دون تكرار النسخ، الإيجارات (حصرية/تجديد/انتهاء)، سباق 16 خيطاً بفائز واحد، تبادل التخطي بين التطبيق والوكيل، عزل فشل نظام عن الباقي |
| `FormulaEngineTests` | 19 | محرك الصيغ: الأولويات، الدوال، النصوص، الأخطاء كقيم وانتشارها، النطاقات والتجميع والبحث (VLOOKUP/INDEX/MATCH/SUMIF/COUNTIF/SUMPRODUCT) |
| `WorkbookTests` | 11 | إعادة الحساب التزايدي (يُحسب التابعون فقط)، كشف الحلقات والتعافي منها، المراجع بين الأوراق، إعادة تسمية ورقة مع إعادة كتابة الصيغ، إزاحة المراجع عند التعبئة، حفظ/فتح JSON، XLSX ذهاباً وإياباً مع الصيغ |
| `DocumentModelTests` | 2 | DOCX ذهاباً وإياباً (عناوين، تنسيق، لون، محاذاة، قوائم نقطية ومرقمة، فاصل صفحة، جداول، RTL)، JSON، عدّ الكلمات، البحث والاستبدال |
| `OfficeServiceAndQueryTests` | 2 | صلاحيات الملفات المكتبية في طبقة الخدمة (عرض/تعديل)، رفض اجتياز المسار، التدقيق، **بقاء الملفات بعد النسخ والاستعادة**؛ منشئ الاستعلامات: ربط وتجميع، ربط عكسي، قيم بمعاملات (محاولة حقن)، منع الحقول السرية والمخفية، صلاحية الجدول، نطاق السجلات في الربط LEFT دون تسريب، صلاحية تشغيل الاستعلام |
| `LicenseConfigTests` | 1 | مستوى ترخيص QuestPDF يأتي من خاصية البناء وقيمته الافتراضية Community |
| `SessionGuardTests` | 2 | الجلسة المفتوحة تلتقط سحب صلاحية فوراً، وتنتهي عند تعطيل الحساب ولا يمكن استئنافها؛ الخروج التلقائي بعد عدم النشاط، وإعادة ضبط المؤقت بالنشاط، و0 = معطّل |


## التصنيفات (§34) — `dotnet test --filter Category=<التصنيف>`
| التصنيف | العدد | النتيجة | المحتوى |
|---|---|---|---|
| UnitTests | 14 | ✅ 14/14 | محرك التعبيرات، الترجمة، إعداد الترخيص |
| IntegrationTests | 30 | ✅ 30/30 | سيناريوهات القبول، المخطط والسجلات على SQLite حقيقي، السلامة، إدارة المنصة، الوكيل |
| EngineTests | 74 | ✅ 74/74 | الصيغ، الجدول الإلكتروني (26 اختباراً للميزات والطباعة)، الأتمتة، التقارير، المساعد |
| SecurityTests | 62 | ✅ 62/62 | الصلاحيات ومحاولات التجاوز، عزل الإضافات، حارس الجلسة، أساسيات التشفير، صلاحيات الملفات المكتبية، و**35 اختباراً لحسابات المنصة والتشغيل المقيّد** (`RbacTests`) |
| CompatibilityTests | 17 | ✅ 17/17 | XLSX ذهاباً وإياباً وتقارير التحويل، DOCX ذهاباً وإياباً (صور، روابط، رأس/تذييل، ترقيم، إعداد صفحة) وتقرير العناصر غير المدعومة |
| UITests | 78 | **Passed** (منطق + فحص ثابت) / رسم WPF: **Not Run** | تباين WCAG، وتصحيح السمات، وسلامة `Platform.xaml`، والخطوط الصغيرة، ومخزن التخطيط (راجع `docs/UI-Report.md` §10). الرسم والسحب الفعليان يحتاجان Windows |
| PerformanceTests | — | منفصلة | مشروع `tests/HudHud360.Benchmarks` (ليس ضمن xUnit حتى لا تتأثر الأرقام). النتائج المقاسة في `docs/perf/` و`docs/Performance-Report.md` |

## الإضافات في 1.5.1 — تدقيق المخازن (21 حالة، `WarehouseAuditTests`)
| # | ما يُفحص | قبل الإصلاح |
|---|---|---|
| A01 | 8 طلبات متزامنة لإنشاء تسوية من جرد واحد تنتج تسوية واحدة | **فشل** |
| A02 | 8 طلبات ترحيل متزامنة لمستند واحد تنتج ترحيلاً واحداً | نجح |
| A03 | 6 صادرات متزامنة مع منع السالب لا تكسر الرصيد | نجح |
| A04 | فشل الترحيل ثم إعادة المحاولة تُرحّل مرة واحدة، والفشل مدقَّق | نجح |
| A05 | نطاق المخازن في المحرك والحفظ والقوائم وGet والتجميع والإحصاءات | **فشل** |
| A06 | الحساب المحلي المعطَّل لا يرحّل من جلسة مفتوحة | **فشل** |
| A07 | الصلاحية المسحوبة تسري على جلسة مفتوحة | **فشل** |
| A08 | حساب المنصة المعطَّل | نجح |
| A09 | جلسة من نظام آخر مرفوضة | نجح |
| A10 | الحقل المخفي لا يظهر في كرت الصنف، والتصدير والطباعة بلا صلاحية مرفوضان | **فشل** |
| A11 | منع التسلسل الدائري في التصنيفات | **فشل** |
| A12 | الكمية المعدودة لا تكون سالبة | **فشل** |
| A13 | جردان على اللقطة نفسها لا يطبّقان الفرق مرتين، مع مسار التصحيح | **فشل** |
| A14 | فحص السلامة يكشف التلاعب بأطراف التحويل واتجاه الأثر | **فشل** |
| A15 | صنف متكرر بوحدات وكميات سالبة وصفرية في مستند واحد | نجح |
| A16 | تحويل بوحدة أخرى وعكسه مع حفظ التاريخ | نجح |
| A17 | جرد بفروق موجبة وسالبة | نجح |
| A18 | الدقة والتقريب (0.1×10، غرام، طن، 10⁹، نصف غرام، صفر منازل) | نجح |
| A19 | الأرصدة المخزّنة وكرت الصنف والإحصاءات وتجميع اللوحة تطابق المحرك على بيانات عشوائية | نجح |
| A20 | نسخة احتياطية واستعادتها كنظام منفصل، والأصل لا يتغير | نجح |
| A21 | جرد مرفوض يُصحَّح ويُعاد إرساله، ورفض الجرد يتطلب صلاحية الجدول، والحركات العادية لا تمنع التسوية | جديد (بعد الموافقة) |

المجموع الحالي: **379/379** في `docs/test-results.trx`.

## الإضافات في 1.5.0 — قالب «هدهد — إدارة المخازن» (36 حالة، `WarehouseTemplateTests`)
| # | ما يُفحص |
|---|---|
| W01 | القالب مسجّل باسمه، والنظام الناتج يأخذ اسم «هدهد لإدارة المخازن» افتراضياً، ووحدة المخازن مفعّلة، والتصميم يجتاز المدقق، وكل الجداول فارغة |
| W02 | كل الجداول والحقول التي يعتمد عليها المحرك موجودة بأنواعها الصحيحة، ولا يوجد جدول EAV |
| W03 | العلاقات مفاتيح أجنبية حقيقية في SQLite (البنود والحركات والتصنيف الأب)، و30 علاقة على الأقل |
| W04 | كل نظام له قاعدة بيانات مستقلة، والقالب الأصلي لا يتأثر |
| W05 | عدد المخازن غير محدود (اختُبر بسبعة) |
| W06 | رفض المعامل صفراً أو سالباً، ورفض أي معامل غير ١ للوحدة الأساسية، ورفض تكرار الصنف والوحدة |
| W07 | رفض وحدة غير معرّفة للصنف |
| W08 | التحويل إلى الوحدة الأساسية وقت الإدخال (٣ كراتين × ١٢ = ٣٦) |
| W09 | الرصيد يبدأ من صفر، والوارد يضيف، والصادر يطرح |
| W10 | الكمية السالبة تعكس الأثر في الوارد والصادر |
| W11 | الكمية الصفرية لا تُنشئ حركة |
| W12 | الرصيد السالب مسموح افتراضياً ويظهر في الإحصاءات |
| W13 | منع الرصيد السالب عند تفعيله في الإعدادات، دون أي تغيير جزئي |
| W14 | المسودة وبانتظار الاعتماد والمعتمد بلا أثر؛ الترحيل وحده يغيّر الرصيد |
| W15 | التقريب المركزي حسب الإعدادات، ورفض قيمة غير صالحة لعدد المنازل |
| W16 | الانتقالات المسموحة فقط، والرفض والإلغاء يتطلبان سبباً |
| W17 | لا ترحيل مزدوج |
| W18 | المستند المرحّل وبنوده وحركاته لا تُعدَّل ولا تُحذف ولا تُؤرشف |
| W19 | الجداول التي يكتبها المحرك وحده ترفض الكتابة اليدوية حتى من المسؤول |
| W20 | العكس يعيد الرصيد، ويحفظ الحركة الأصلية والعكسية معاً، ولا يتكرر |
| W21 | رقم المستند مستقل عن المعرّف، والتسلسل لكل نوع، وتخصيص البادئة، ونوع المستند لا يتغير بعد إنشائه |
| W22 | التحويل يرفض أن يكون المصدر هو الوجهة، ويرفض الكمية الصفرية والسالبة |
| W23 | التحويل يطرح من المصدر ويضيف للوجهة، ولا يُحسب ضمن الوارد والصادر |
| W24 | التحويل ذري: فشل أي بند يلغي العملية كاملة، ويُسجَّل الفشل في سجل التدقيق |
| W25 | اعتماد الجرد لا يغيّر الأرصدة؛ تتغير فقط بترحيل التسوية الناتجة عنه (مرة واحدة) |
| W26 | الجرد المرسل للاعتماد مقفل، ويجب إدخال الكمية الفعلية لكل البنود |
| W27 | كرت الصنف: ترتيب حسب التاريخ ثم وقت الترحيل ثم رقم الحركة، والرصيد التراكمي، والرصيد الافتتاحي للفترة |
| W28 | تصدير كرت الصنف إلى CSV وXLSX وPDF، مع تسجيل التصدير في سجل التدقيق |
| W29 | مقارنة الأرصدة وإعادة احتسابها، وفحص السلامة يكتشف تلف الأرصدة المخزّنة |
| W30 | الصنف المستخدم لا يُحذف بل يُعطَّل، والمخزن المستخدم لا يُحذف، والمعامل التاريخي محفوظ |
| W31 | تنبيهات حد إعادة الطلب والرصيد السالب تُولَّد من الأرصدة الفعلية وتُغلق تلقائياً |
| W32 | الأدوار السبعة موجودة، ومدير النظام التشغيلي ليس مديراً للمنصة |
| W33 | فصل المهام بين مسؤول الوارد والمراجع |
| W34 | حدود دور القراءة فقط ودور مسؤول الصادر ودور مسؤول الجرد |
| W35 | سجل التدقيق (المستخدم والعملية والقيم القديمة والجديدة والنتيجة وسلامة السلسلة)، ورفض حذف حقل يعتمد عليه المحرك، وربط الأزرار والتقارير واللوحة بكائنات حقيقية، وترتيب حقول الوارد، وألوان القالب |
| W36 | أزرار شاشة الوارد تعمل فعلاً عبر محرك الإجراءات، والصلاحية تُفرض فيه، وتصفية اللوحة بالفترة والمخزن |

كل الحالات تعمل على نظام حقيقي يُنشأ من القالب، وعلى المحرك الحقيقي وقاعدة SQLite حقيقية، وبمستخدمين حقيقيين يسجّلون الدخول بأدوار المنصة.

النتيجة: **379/379** ناجحة على Linux (Release). ملف TRX في `docs/test-results.trx`.

## الإضافات في 1.4.1 — الهوية والشعار (11 حالة، `BrandingTests`)
| # | ما يُفحص |
|---|---|
| B01 | الاسم الرسمي «هدهد ٣٦٠» بأرقام عربية مشرقية، دون أي رقم لاتيني |
| B02 | لا يظهر «هدهد 360» ولا «HudHud 360» ولا أي اسم بديل في نصوص الواجهة (C# وXAML والمثبّت والحزمة) |
| B03 | لا يوجد «Build Without Limits» ولا أي شعار مشابه |
| B04 | لا توجد نصوص حشو مثل «يعمل محلياً بالكامل» و«بدون إنترنت» و«Powered by» و«/ QuestPDF» |
| B05 | الواجهة الإنجليزية تعرض الاسم الرسمي نفسه |
| B06 | رسائل الأمان والموافقة والتحذير ما زالت موجودة بنصها |
| B07 | عناوين النوافذ والترويسات تأخذ الاسم من `Brand.Name` |
| B08 | أيقونة التطبيق تحتوي كل مقاسات Windows (16 و20 و24 و32 و40 و48 و64 و96 و128 و256) |
| B09 | `logo.png` مطابق بايتاً ببايت لمخرَج أداة الأصول، وكل المقاسات المشتقة صحيحة، وشاشة البدء 480×300 |
| B10 | كل إشارة إلى ملف شعار في الكود موجودة فعلاً، ولا توجد أصول غير مستخدمة أو قديمة |
| B11 | المثبّت: UTF-8 مع BOM، والأيقونة، وصور المعالج بمقاساتها، والاختصارات بالاسم الرسمي، والمعرّفات التقنية لم تتغير |

النتيجة: **322/322** ناجحة على Linux (Release). ملف TRX في `docs/test-results.trx`.

## الإضافات في 1.4.0 — محرك التقارير المتقدم (36 حالة)
`ReportEngineTests`: R01–R24، وهي 27 حالة لأن R16 يعمل بأربعة ترميزات. `ReportSecurityTests`: P01–P09.

| الاختبار | ماذا يثبت |
|---|---|
| R01 | القوالب الخمسة عشر تُبنى وتمر بالتحقق وتُرسم إلى PDF |
| R02 | الحفظ، وإعادة الفتح، والإصدارات، والاستعادة، والحذف المرن |
| R03 | عمليات المصمم: التحريك، وتغيير الحجم، والمحاذاة، والتجميع، والطبقات، والنسخ واللصق، والتراجع والإعادة |
| R04 | الجدول الطويل يكرر رأسه، فلا قص ولا صفوف مفقودة، وترقيم الصفحات صحيح |
| R05 | إجمالي الصفحات يبقى صحيحاً عند تغيير الخط أو الهوامش |
| R06 | الترقيم: الصيغ، ورقم البداية، والإخفاء في الأولى، والإنجليزية |
| R07 | الورق والاتجاه والهوامش ونسخة الصفحة الأولى تصل إلى المخرج |
| R08 | تاريخ الطباعة وتاريخ الإنشاء وتاريخ البيانات منفصلة ومنسقة |
| R09 | النص من اليمين إلى اليسار ومن اليسار إلى اليمين، والخطوط العربية المضمّنة |
| R10 | رأس المجموعة وتذييلها، والمجاميع الفرعية، والإبقاء معاً، والتوقيعات في الصفحة الأخيرة |
| R11 | الصور والشعار والعلامة المائية والباركود وQR والرسم البياني والأشكال تنتج عناصر رسم |
| R12 | الفيض والخروج عن المساحة والتداخل تُبلَّغ ولا تُخفى |
| R13 | المعاينة = المخرج: PDF والصور لهما نفس صفحات التخطيط |
| R14 | PDF يُكتب ذرياً باسم ملف مخصص |
| R15 | XLSX يحافظ على الأنواع والعناوين والمجاميع وإعداد الصفحة |
| R16 | CSV بترميز وفاصل صريحين، مع تحييد الصيغ (4 حالات) |
| R17 | أخطاء التصدير لا تترك ملفات جزئية، والإلغاء يوقف الإنشاء |
| R18 | التقرير الكلاسيكي يُنسخ احتياطياً قبل التحويل ويبقى دون تعديل |
| R19 | حزمة التصميم تُصدَّر وتُستورد مع الصور، وترفض التلاعب |
| R20 | القوالب الظاهرة، وتفضيلات الطباعة لكل تقرير مع الرجوع لآخر إعداد للمستخدم |
| R21 | القواعد الشرطية وشروط الظهور مُتحقق منها ومطبقة |
| R22 | البيانات الكبيرة: 3000 صف تُقرأ متدفقة مع التقدم ضمن ميزانية زمنية |
| R23 | نطاقات الطباعة مُتحقق منها، وصور الطباعة تطابق الصفحات المختارة |
| R24 | PDF لصفحات مختارة من نفس التخطيط، و`Reset` يمسح سجل التراجع |
| P01–P09 | الصلاحيات، انظر `docs/Reporting-Report.md` §9 |

**لم يُختبر:** واجهة المصمم والمعاينة ومركز الطباعة (WPF)، والطباعة على طابعة حقيقية.

## الإضافات في 1.3.0 — `RbacTests` (35 اختباراً، T01–T35)
تستدعي خدمات المنصة والأنظمة مباشرة بلا واجهة. القائمة الكاملة مصنفة حسب المحور في `docs/RBAC-Report.md` §9.

| المحور | الاختبارات |
|---|---|
| البناء محجوز لمدير المنصة | T01–T04 |
| الهوية والتلاعب بالمعرّفات | T05–T08 |
| صلاحيات البيانات (تصدير، طباعة، حقول مخفية، بحث، تصفية، مرفقات) | T09–T14، T34 |
| منع التصعيد | T15–T17، T32 |
| الإبطال الفوري (حساب، تخصيص، جلسات، أدوار) | T18–T20، T31، T33 |
| لا تجاوز (إجراءات، تقارير، استعلامات، ملفات أنظمة أخرى، سجل الأمان) | T21–T23 |
| السلوك حسب الحساب | T24–T26، T35 |
| المصادقة (إعداد أول، قفل، تأكيد هوية، آخر مدير، ترقية الأدوار) | T27–T30 |

## الإضافات منذ تقرير الـ120
| المجموعة | العدد | ماذا تثبت |
|---|---|---|
| `SpreadsheetFeatureTests` | 26 | الدمج، الحدود، التنسيق الشرطي (تراكب القواعد)، الفرز والتصفية (دون ابتلاع صف الإجمالي)، البحث والاستبدال، التعبئة، التجميد، الإخفاء، الحماية، التحقق من البيانات، الإدراج/الحذف مع إزاحة الصيغ، المخططات والجداول المحورية، دوال SUMIFS/COUNTIFS/MINIFS/MAXIFS/AVERAGEIFS/LOOKUP، تقسيم صفحات الطباعة (صفوف مكررة، صفوف مخفية، احتواء العرض، منطقة الطباعة) |
| `XlsxCompatibilityTests` | 10 | تصدير/استيراد XLSX لكل الخصائص المدعومة، وتحذيرات صريحة لما لا يُحوَّل (المخططات، الجداول المحورية، الماكرو) |
| `DocumentEngineTests` | 5 | DOCX ذهاباً وإياباً لصورة PNG (البايتات والأبعاد والنص البديل)، رابط، يتوسطه خط، A4 أفقي بهوامش غير متماثلة في مستند RTL، رأس وتذييل، حقول PAGE/NUMPAGES الحقيقية؛ رفض الروابط غير الآمنة مع تحذير؛ تقرير استيراد للحواشي والتعليقات وتتبع التغييرات والخلايا المدمجة والماكرو (لا تُنفَّذ)؛ ترقية JSON من الصيغة 1 إلى 2؛ كشف نوع الصورة من محتواها وحد 10 م.ب |
| `SchemaAndRecordTests.Secret_fields_only_allow_emptiness_filters` | 1 | التصفية على قيمة حقل سري تُرفض برسالة واضحة بدل إرجاع نتيجة فارغة صامتة؛ «فارغ/غير فارغ» يعمل |

## ما لم يُختبر (Not Run)
| البند | الحالة | السبب |
|---|---|---|
| تشغيل واجهة WPF: المدير، أقسام الاستوديو الـ15، بيئة التشغيل، محررا الجداول والمستندات، منشئ الاستعلامات | **Not Run** | لا يوجد جهاز Windows. الواجهة تُبنى دون أخطاء أو تحذيرات، لكن البناء ليس دليلاً على صحة التشغيل |
| السحب والإفلات، التحجيم، المعاينة، الطباعة، الحافظة، العرض RTL/LTR الفعلي | **Not Run** | تتطلب Windows |
| شاشات 1.3: الدخول، والإعداد الأول، و«أنظمتي»، ومركز الأمان، ومصفوفة الأدوار، و«مستخدمو النظام»، وإعادة إصدار الجلسة في نافذة مفتوحة | **Not Run** | المنطق الذي تستدعيه مُختبر في `RbacTests`؛ الشاشات نفسها تُبنى فقط |
| تثبيت/تشغيل خدمة Windows للوكيل (`sc.exe`) | **Not Run** | منطق الوكيل نفسه مُختبر بالكامل وشُغِّل فعلياً على Linux بالخيار `--once` |
| ترجمة المُثبّت (Inno Setup) والتثبيت/التحديث/الإصلاح/الإزالة على Windows نظيف | **Not Run** | يحتاج ISCC وWindows |
| تشغيل النسخة المحمولة | **Built, Not Run** | أُعيد إنتاج الملف المضغوط في هذه الجولة ولم يُشغَّل |
| DPAPI | **Not Run** | على Linux يُستخدم البديل `KeyFileProtector` |
| Job Object لعملية الإضافة (حد الذاكرة على مستوى النواة في Windows) | **Not Run** | على Linux يعمل حارس الذاكرة البديل (256 م.ب) وهو مُختبر |
| زمن بدء الواجهة واستهلاكها للذاكرة | **Not Run** | أرقام المحركات المقاسة فعلياً في `docs/Performance-Report.md` |

## النتائج التفصيلية (من ملف TRX)

| الاختبار | النتيجة |
|---|---|
| AcceptanceScenarioTests.Scenario1_create_system_end_to_end | ✅ Passed |
| AcceptanceScenarioTests.Scenario2_runtime_data_persists_after_close_and_reopen | ✅ Passed |
| AcceptanceScenarioTests.Scenario3_second_system_is_fully_isolated | ✅ Passed |
| AcceptanceScenarioTests.Scenario4_backup_and_restore_with_safety_copy | ✅ Passed |
| AcceptanceScenarioTests.Scenario5_package_export_and_import_as_new_system | ✅ Passed |
| AgentTests.A_failing_job_is_logged_and_does_not_stop_other_jobs | ✅ Passed |
| AgentTests.Agent_does_nothing_without_explicit_consent | ✅ Passed |
| AgentTests.Agent_skips_jobs_held_by_the_desktop_app_and_app_scheduler_skips_jobs_held_by_agent | ✅ Passed |
| AgentTests.Concurrent_contenders_get_exactly_one_lease | ✅ Passed |
| AgentTests.Lease_is_exclusive_until_released_or_expired | ✅ Passed |
| AgentTests.With_consent_agent_backs_up_ticks_workflows_checks_integrity_and_logs_runs | ✅ Passed |
| AutomationTests.Action_sequence_runs_in_order_and_stops_on_failure | ✅ Passed |
| AutomationTests.Block_graph_validates_types_and_executes_data_flow | ✅ Passed |
| AutomationTests.Build_blocks_apply_tables_relations_screens_to_design | ✅ Passed |
| AutomationTests.Composite_block_wraps_inner_graph | ✅ Passed |
| AutomationTests.Multi_level_approval_task_flow | ✅ Passed |
| AutomationTests.Rules_hide_require_and_block_save | ✅ Passed |
| AutomationTests.Workflow_approval_step_waits_then_resumes_after_approve | ✅ Passed |
| AutomationTests.Workflow_delay_is_resumed_by_tick | ✅ Passed |
| AutomationTests.Workflow_on_record_created_with_condition_notify_and_set_field | ✅ Passed |
| DocumentEngineTests.Docx_import_reports_footnotes_comments_track_changes_merged_cells_and_macros | ✅ Passed |
| DocumentEngineTests.Docx_round_trip_keeps_image_link_strike_page_setup_header_footer_and_page_numbers | ✅ Passed |
| DocumentEngineTests.Export_reports_warnings_and_returns_compatibility_report_type | ✅ Passed |
| DocumentEngineTests.Image_type_detection_and_size_limit | ✅ Passed |
| DocumentEngineTests.Json_format_1_is_upgraded_and_images_round_trip_through_json | ✅ Passed |
| DocumentModelTests.Docx_round_trip_keeps_structure_formatting_and_rtl | ✅ Passed |
| DocumentModelTests.Json_round_trip_word_count_and_replace | ✅ Passed |
| ExpressionTests.Arithmetic_and_functions(expr: "(1 + 2) * 3", expected: 9) | ✅ Passed |
| ExpressionTests.Arithmetic_and_functions(expr: "1 + 2 * 3", expected: 7) | ✅ Passed |
| ExpressionTests.Arithmetic_and_functions(expr: "10 / 4", expected: 2.5) | ✅ Passed |
| ExpressionTests.Arithmetic_and_functions(expr: "IF(5 > 3, 1, 0)", expected: 1) | ✅ Passed |
| ExpressionTests.Arithmetic_and_functions(expr: "ROUND(2.345, 2)", expected: 2.3500000000000001) | ✅ Passed |
| ExpressionTests.Arithmetic_and_functions(expr: "١٢ + ٣", expected: 15) | ✅ Passed |
| ExpressionTests.Condition_tree_evaluation | ✅ Passed |
| ExpressionTests.Unknown_functions_and_code_are_rejected | ✅ Passed |
| ExpressionTests.Variables_comparisons_and_logic | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=(1+2)*3", expected: 9) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=-2^2", expected: 4) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=1+2*3", expected: 7) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=10/4", expected: 2.5) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=2^3^2", expected: 64) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=50%", expected: 0.5) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=DATE(2026,12,2)", expected: 46358) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=IF(1>2,\"a\",5)", expected: 5) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=LEN(\"هدهد\")", expected: 4) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=MOD(-3,2)", expected: 1) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=ROUND(-2.5,0)", expected: -3) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=ROUND(2.345,2)", expected: 2.3500000000000001) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=SUM(1,2;3)", expected: 6) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=SUM(1،2،3)", expected: 6) | ✅ Passed |
| FormulaEngineTests.Arithmetic_functions_and_precedence(f: "=YEAR(46358)", expected: 2026) | ✅ Passed |
| FormulaEngineTests.Errors_are_values_and_propagate | ✅ Passed |
| FormulaEngineTests.Ranges_aggregates_and_lookups | ✅ Passed |
| FormulaEngineTests.Sumproduct_exact | ✅ Passed |
| FormulaEngineTests.Text_and_logic | ✅ Passed |
| IntegrityTests.Attachments_reject_blocked_types_and_detect_modified_content | ✅ Passed |
| IntegrityTests.Audit_chain_detects_direct_database_tampering | ✅ Passed |
| IntegrityTests.Corrupted_backup_fails_verification | ✅ Passed |
| IntegrityTests.Xlsx_round_trip_export_then_import | ✅ Passed |
| LayoutTests.Corrupt_file_and_backup_fall_back_to_defaults_without_throwing | ✅ Passed |
| LayoutTests.Corrupt_file_falls_back_to_the_backup_and_keeps_a_copy_of_the_bad_file | ✅ Passed |
| LayoutTests.Export_import_validates_and_never_overwrites | ✅ Passed |
| LayoutTests.Global_defaults_apply_under_system_layouts | ✅ Passed |
| LayoutTests.Named_layouts_save_switch_copy_rename_delete | ✅ Passed |
| LayoutTests.Panel_states_and_values_round_trip_through_disk | ✅ Passed |
| LayoutTests.Reset_of_one_screen_keeps_other_screens_and_named_layouts | ✅ Passed |
| LayoutTests.Sanitize_repairs_sizes_offscreen_windows_and_double_maximise | ✅ Passed |
| LayoutTests.Scope_names_cannot_escape_the_layouts_folder | ✅ Passed |
| LayoutTests.Unversioned_files_are_migrated | ✅ Passed |
| LayoutTests.Writes_are_atomic_and_keep_the_previous_file_as_backup | ✅ Passed |
| LicenseConfigTests.QuestPdf_license_tier_comes_from_the_build_property_and_defaults_to_community | ✅ Passed |
| LocalizationTests.Display_options_apply_date_format_and_number_culture_with_safe_fallbacks | ✅ Passed |
| LocalizationTests.Every_static_runtime_string_has_an_english_translation | ✅ Passed |
| LocalizationTests.System_settings_drive_report_formatting_and_legacy_number_culture_is_neutralised | ✅ Passed |
| LocalizationTests.Translation_falls_back_to_arabic_and_keeps_decorations | ✅ Passed |
| OfficeServiceAndQueryTests.Join_query_groups_and_respects_table_record_and_field_security | ✅ Passed |
| OfficeServiceAndQueryTests.Office_files_enforce_permissions_audit_and_survive_backup_restore | ✅ Passed |
| PermissionTests.Login_lockout_after_failed_attempts | ✅ Passed |
| PermissionTests.Record_scope_own_limits_visible_rows | ✅ Passed |
| PermissionTests.Table_and_field_permissions_are_enforced_in_the_service_layer | ✅ Passed |
| PlatformManagementTests.All_templates_build_valid_designs_without_demo_data | ✅ Passed |
| PlatformManagementTests.Copy_rename_favorite_and_delete_with_confirmation | ✅ Passed |
| PlatformManagementTests.Global_search_is_permission_aware | ✅ Passed |
| PlatformManagementTests.Platform_auto_backup_runs_when_due | ✅ Passed |
| PlatformManagementTests.Versioning_snapshots_and_restores_design_only | ✅ Passed |
| PluginIsolationTests.Action_step_runs_plugin_function_and_respects_action_permissions | ✅ Passed |
| PluginIsolationTests.Code_is_blocked_until_admin_allows_it_and_tampering_is_detected | ✅ Passed |
| PluginIsolationTests.Hang_is_killed_at_timeout_and_crash_or_throw_does_not_affect_the_app | ✅ Passed |
| PluginIsolationTests.Oversized_response_is_rejected_and_host_killed | ✅ Passed |
| PluginIsolationTests.Plugin_runs_in_a_different_process_with_clean_environment_and_empty_working_folder | ✅ Passed |
| RbacTests.T01_User_cannot_create_copy_import_or_delete_systems_and_attempts_are_logged | ✅ Passed |
| RbacTests.T02_User_cannot_open_template_block_or_plugin_libraries | ✅ Passed |
| RbacTests.T03_User_cannot_read_audit_settings_users_or_security_policy | ✅ Passed |
| RbacTests.T04_User_cannot_change_the_design_even_with_a_role_that_claims_design_or_administrator | ✅ Passed |
| RbacTests.T05_Direct_service_calls_need_a_live_platform_session | ✅ Passed |
| RbacTests.T06_Studio_entry_point_is_refused_for_users_even_when_called_directly | ✅ Passed |
| RbacTests.T07_Unassigned_system_is_invisible_and_cannot_be_opened | ✅ Passed |
| RbacTests.T08_Tampered_system_ids_are_resolved_and_refused | ✅ Passed |
| RbacTests.T09_Export_and_print_need_their_rights | ✅ Passed |
| RbacTests.T10_Hidden_and_secret_fields_are_removed_before_results_are_returned | ✅ Passed |
| RbacTests.T11_Search_never_matches_inside_hidden_fields_and_needs_the_search_right | ✅ Passed |
| RbacTests.T12_User_filters_need_the_filter_right_and_cannot_probe_hidden_fields | ✅ Passed |
| RbacTests.T13_Attachments_follow_the_attach_right_and_the_record_scope | ✅ Passed |
| RbacTests.T14_Saving_an_attachment_copy_needs_the_export_right | ✅ Passed |
| RbacTests.T15_Operational_manager_cannot_grant_a_role_above_his_own_rights | ✅ Passed |
| RbacTests.T16_Nobody_can_raise_their_own_rights_or_touch_a_platform_administrator | ✅ Passed |
| RbacTests.T17_Local_user_accounts_inside_a_system_cannot_be_used_to_escalate | ✅ Passed |
| RbacTests.T18_Disabling_an_account_ends_its_sessions_immediately_and_keeps_its_history | ✅ Passed |
| RbacTests.T19_Withdrawn_or_not_yet_valid_assignments_close_access_at_once | ✅ Passed |
| RbacTests.T20_Ending_sessions_or_resetting_a_password_signs_the_account_out_everywhere | ✅ Passed |
| RbacTests.T21_Actions_reports_and_queries_cannot_bypass_table_rights | ✅ Passed |
| RbacTests.T22_Files_of_other_systems_cannot_be_reached_through_backup_restore_or_packages | ✅ Passed |
| RbacTests.T23_Security_log_is_append_only_and_tampering_is_detected | ✅ Passed |
| RbacTests.T24_User_home_receives_only_assigned_systems_and_their_notifications | ✅ Passed |
| RbacTests.T25_Platform_administrator_can_do_everything_without_a_system_assignment | ✅ Passed |
| RbacTests.T26_Operational_manager_is_confined_to_his_own_system | ✅ Passed |
| RbacTests.T27_First_run_setup_happens_once_and_there_is_no_default_account | ✅ Passed |
| RbacTests.T28_Lockout_generic_errors_and_reauthentication_for_sensitive_operations | ✅ Passed |
| RbacTests.T29_Last_platform_administrator_cannot_be_removed_or_disabled | ✅ Passed |
| RbacTests.T30_Legacy_roles_keep_their_behaviour_after_upgrade | ✅ Passed |
| RbacTests.T31_Disabled_role_grants_nothing_and_applies_to_open_sessions_at_once | ✅ Passed |
| RbacTests.T32_Built_in_administrator_role_cannot_be_disabled_or_downgraded | ✅ Passed |
| RbacTests.T33_Editing_a_role_re_issues_open_sessions_with_the_new_rights | ✅ Passed |
| RbacTests.T34_Exported_and_printed_data_obey_the_filter_right_and_hidden_fields | ✅ Passed |
| RbacTests.T35_New_systems_have_no_local_password_accounts_and_are_reached_only_through_the_platform | ✅ Passed |
| ReportingTests.Csv_escaping_quotes_separators_and_formula_prefixes | ✅ Passed |
| ReportingTests.Csv_import_with_automap_preview_validation_and_undo | ✅ Passed |
| ReportingTests.Report_groups_and_totals_and_hides_secret_fields | ✅ Passed |
| ReportingTests.Table_export_produces_valid_files(format: "csv") | ✅ Passed |
| ReportingTests.Table_export_produces_valid_files(format: "pdf") | ✅ Passed |
| ReportingTests.Table_export_produces_valid_files(format: "xlsx") | ✅ Passed |
| SchemaAndRecordTests.Archive_restore_duplicate_and_bulk_update | ✅ Passed |
| SchemaAndRecordTests.Creating_a_table_creates_a_real_sqlite_table_with_columns | ✅ Passed |
| SchemaAndRecordTests.Crud_with_validation_audit_and_secret_encryption | ✅ Passed |
| SchemaAndRecordTests.Many_to_many_creates_junction_table_with_unique_pair | ✅ Passed |
| SchemaAndRecordTests.Relations_enforce_restrict_and_cascade | ✅ Passed |
| SchemaAndRecordTests.Removing_a_field_retires_the_column_instead_of_dropping_data | ✅ Passed |
| SchemaAndRecordTests.Renaming_a_field_and_changing_its_type_preserves_data | ✅ Passed |
| SchemaAndRecordTests.Secret_fields_only_allow_emptiness_filters | ✅ Passed |
| SchemaAndRecordTests.Sql_injection_in_values_and_search_is_harmless | ✅ Passed |
| SchemaAndRecordTests.Unique_field_rejects_duplicates_and_autonumber_increments | ✅ Passed |
| SecurityBypassTests.Action_engine_cannot_be_used_to_exceed_table_permissions | ✅ Passed |
| SecurityBypassTests.Deactivated_or_deleted_user_session_is_rejected_on_refresh | ✅ Passed |
| SecurityBypassTests.Denied_action_type_cannot_run_even_with_table_permission_and_is_audited | ✅ Passed |
| SecurityBypassTests.Denied_button_key_blocks_the_whole_sequence | ✅ Passed |
| SecurityBypassTests.Lockout_expires_after_LockoutMinutes_and_blocks_correct_password_meanwhile | ✅ Passed |
| SecurityBypassTests.Non_admin_cannot_manage_users_or_roles_directly | ✅ Passed |
| SecurityBypassTests.Read_only_and_hidden_fields_cannot_be_written_or_read_directly | ✅ Passed |
| SecurityBypassTests.Record_scope_cannot_be_bypassed_by_guessing_ids | ✅ Passed |
| SecurityBypassTests.Role_merge_denies_only_when_every_role_denies | ✅ Passed |
| SecurityBypassTests.Weak_passwords_are_rejected_by_the_service_layer | ✅ Passed |
| SecurityBypassTests.Workflow_and_block_graph_permissions_are_enforced_in_engines | ✅ Passed |
| SecurityPrimitivesTests.Aead_password_roundtrip_and_tamper_detection | ✅ Passed |
| SecurityPrimitivesTests.Field_type_catalog_has_30_types_with_arabic_names | ✅ Passed |
| SecurityPrimitivesTests.Identifiers_are_validated_and_quoted | ✅ Passed |
| SecurityPrimitivesTests.Password_hash_is_salted_and_verifiable | ✅ Passed |
| SessionGuardTests.Idle_session_is_logged_out_after_the_configured_minutes_and_activity_resets_the_timer | ✅ Passed |
| SessionGuardTests.Open_session_picks_up_role_changes_and_ends_when_account_is_deactivated | ✅ Passed |
| SmartBuilderTests.Apply_creates_real_tables_after_approval_and_reuses_existing_tables | ✅ Passed |
| SmartBuilderTests.Empty_or_unknown_text_produces_no_changes | ✅ Passed |
| SmartBuilderTests.Parses_tables_fields_types_and_relations | ✅ Passed |
| SpreadsheetFeatureTests.Chart_data_reads_categories_series_and_skips_hidden_rows | ✅ Passed |
| SpreadsheetFeatureTests.Conditional_formatting_overrides_style_and_updates_with_values | ✅ Passed |
| SpreadsheetFeatureTests.Data_validation_rejects_invalid_input_and_reports_existing | ✅ Passed |
| SpreadsheetFeatureTests.Deleting_referenced_rows_gives_REF_and_shrinks_ranges | ✅ Passed |
| SpreadsheetFeatureTests.Filter_hides_rows_by_values_and_operators | ✅ Passed |
| SpreadsheetFeatureTests.Find_and_replace_respect_options_and_formulas | ✅ Passed |
| SpreadsheetFeatureTests.Insert_rows_and_columns_adjust_references_everywhere | ✅ Passed |
| SpreadsheetFeatureTests.Json_format1_files_still_load | ✅ Passed |
| SpreadsheetFeatureTests.Json_format2_round_trips_all_features | ✅ Passed |
| SpreadsheetFeatureTests.Merge_warns_before_losing_data | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_and_lookup_functions(formula: "=AVERAGEIFS(C1:C5,A1:A5,\"صنعاء\")", expected: 43.333333333333336) | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_and_lookup_functions(formula: "=COUNTIFS(A1:A5,\"صنعاء\",C1:C5,\">10\")", expected: 2) | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_and_lookup_functions(formula: "=LOOKUP(100,E1:E4,F1:F4)", expected: 40) | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_and_lookup_functions(formula: "=LOOKUP(2,E1:F4)", expected: 20) | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_and_lookup_functions(formula: "=LOOKUP(3,E1:E4,F1:F4)", expected: 20) | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_and_lookup_functions(formula: "=MAXIFS(C1:C5,A1:A5,\"تعز\")", expected: 0) | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_and_lookup_functions(formula: "=MAXIFS(C1:C5,B1:B5,\"آجل\")", expected: 50) | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_and_lookup_functions(formula: "=MINIFS(C1:C5,A1:A5,\"صنعاء\")", expected: 5) | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_and_lookup_functions(formula: "=SUMIFS(C1:C5,A1:A5,\"صنعاء\",B1:B5,\"نقد\")", expected: 105) | ✅ Passed |
| SpreadsheetFeatureTests.Multi_criteria_errors | ✅ Passed |
| SpreadsheetFeatureTests.Notes_hide_freeze_and_borders | ✅ Passed |
| SpreadsheetFeatureTests.Pivot_groups_aggregates_and_refreshes | ✅ Passed |
| SpreadsheetFeatureTests.Print_layout_paginates_with_repeat_rows_hidden_rows_and_fit_to_width | ✅ Passed |
| SpreadsheetFeatureTests.Protection_blocks_locked_cells_and_needs_the_password | ✅ Passed |
| SpreadsheetFeatureTests.Sort_is_stable_typed_and_keeps_blanks_last | ✅ Passed |
| SpreadsheetFeatureTests.Structure_edits_move_merges_hidden_rows_and_rules | ✅ Passed |
| UiThemeTests.Any_user_theme_is_corrected_to_readable_colours(primary: "#111111", bg: "#111111", surface: "#111111", text: "#111111", muted: "#111111", dark: True) | ✅ Passed |
| UiThemeTests.Any_user_theme_is_corrected_to_readable_colours(primary: "#EEEEEE", bg: "#F5F5F5", surface: "#DDDDDD", text: "#E0E0E0", muted: "#FAFAFA", dark: False) | ✅ Passed |
| UiThemeTests.Any_user_theme_is_corrected_to_readable_colours(primary: "#FFFF00", bg: "#00FFFF", surface: "#FF00FF", text: "#FFFFFF", muted: "#000000", dark: False) | ✅ Passed |
| UiThemeTests.Any_user_theme_is_corrected_to_readable_colours(primary: "#FFFFFF", bg: "#FFFFFF", surface: "#FFFFFF", text: "#FFFFFF", muted: "#FFFFFF", dark: True) | ✅ Passed |
| UiThemeTests.Any_user_theme_is_corrected_to_readable_colours(primary: "not-a-colour", bg: "", surface: "#12", text: "#GGGGGG", muted: "#00000000", dark: True) | ✅ Passed |
| UiThemeTests.Drawing_text_helpers_clamp_to_the_minimum_font_size | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "Button") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "Calendar") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "CheckBox") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ComboBox") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ComboBoxItem") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ContextMenu") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "DataGrid") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "DataGridCell") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "DataGridColumnHeader") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "DataGridRow") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "DatePicker") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "DatePickerTextBox") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "Expander") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "GridSplitter") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "GroupBox") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "Label") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ListBox") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ListBoxItem") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ListView") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ListViewItem") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "Menu") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "MenuItem") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "PasswordBox") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ProgressBar") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "RadioButton") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "RichTextBox") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ScrollBar") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "Slider") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "TabControl") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "TabItem") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "TextBox") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ToggleButton") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "ToolTip") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "TreeView") | ✅ Passed |
| UiThemeTests.Every_standard_control_has_a_themed_implicit_style(type: "TreeViewItem") | ✅ Passed |
| UiThemeTests.Every_theme_resource_key_used_in_the_ui_exists | ✅ Passed |
| UiThemeTests.Identity_palette_uses_the_exact_specified_colours_and_needs_no_correction | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "Button") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "CheckBox") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "ComboBox") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "ComboBoxItem") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "DataGridRow") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "DatePicker") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "ListBoxItem") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "ListViewItem") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "MenuItem") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "PasswordBox") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "RadioButton") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "TabItem") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "TextBox") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "ToggleButton") | ✅ Passed |
| UiThemeTests.Interactive_controls_define_a_readable_disabled_state_without_opacity(type: "TreeViewItem") | ✅ Passed |
| UiThemeTests.Legacy_v1_default_theme_is_shown_with_the_new_identity | ✅ Passed |
| UiThemeTests.No_screen_text_is_smaller_than_12px | ✅ Passed |
| UiThemeTests.Platform_light_theme_passes_every_pair | ✅ Passed |
| UiThemeTests.Platform_xaml_contains_no_scattered_colour_literals | ✅ Passed |
| UiThemeTests.Platform_xaml_fallback_brushes_equal_the_identity_palette | ✅ Passed |
| UiThemeTests.Platform_xaml_has_no_duplicate_keys_and_static_resources_are_defined_before_use | ✅ Passed |
| UiThemeTests.Text_is_never_dimmed_with_opacity | ✅ Passed |
| UiThemeTests.Two_hundred_random_themes_all_pass_after_correction | ✅ Passed |
| UiThemeTests.Wcag_ratio_matches_reference_values | ✅ Passed |
| WorkbookTests.Cross_sheet_references_and_sheet_add_remove | ✅ Passed |
| WorkbookTests.Cycles_are_detected_and_recover_when_broken | ✅ Passed |
| WorkbookTests.Dependents_recalculate_incrementally_and_only_affected_cells_run | ✅ Passed |
| WorkbookTests.Fill_shifts_relative_references_only(input: "='My Sheet'!A1+Sheet2!B2", dr: 1, dc: 1, expected: "='My Sheet'!B2+Sheet2!C3") | ✅ Passed |
| WorkbookTests.Fill_shifts_relative_references_only(input: "=A1", dr: -1, dc: 0, expected: "=#REF!") | ✅ Passed |
| WorkbookTests.Fill_shifts_relative_references_only(input: "=A1+$B$2+B$3+$C4", dr: 2, dc: 1, expected: "=B3+$B$2+C$3+$C6") | ✅ Passed |
| WorkbookTests.Fill_shifts_relative_references_only(input: "=LOG10(A1)", dr: 1, dc: 0, expected: "=LOG10(A2)") | ✅ Passed |
| WorkbookTests.Fill_shifts_relative_references_only(input: "=SUM(A1:A10)*\"A1\"", dr: 1, dc: 0, expected: "=SUM(A2:A11)*\"A1\"") | ✅ Passed |
| WorkbookTests.Json_round_trip_preserves_inputs_styles_and_values | ✅ Passed |
| WorkbookTests.Renaming_a_sheet_rewrites_dependent_formulas | ✅ Passed |
| WorkbookTests.Xlsx_export_import_round_trip_keeps_formulas | ✅ Passed |
| XlsxCompatibilityTests.Excel_number_formats_convert(excel: "#,##0.00;[Red]-#,##0.00", id: 0, expected: "#,##0.00") | ✅ Passed |
| XlsxCompatibilityTests.Excel_number_formats_convert(excel: "General", id: 0, expected: null) | ✅ Passed |
| XlsxCompatibilityTests.Excel_number_formats_convert(excel: "General", id: 9, expected: "0%") | ✅ Passed |
| XlsxCompatibilityTests.Excel_number_formats_convert(excel: "[$-401]dd/mm/yyyy hh:mm", id: 0, expected: "dd/MM/yyyy HH:mm") | ✅ Passed |
| XlsxCompatibilityTests.Excel_number_formats_convert(excel: "h:mm AM/PM", id: 0, expected: "h:mm tt") | ✅ Passed |
| XlsxCompatibilityTests.Excel_number_formats_convert(excel: "yyyy-mm-dd", id: 0, expected: "yyyy-MM-dd") | ✅ Passed |
| XlsxCompatibilityTests.Export_then_import_preserves_features | ✅ Passed |
| XlsxCompatibilityTests.Exported_file_opens_in_closedxml_with_expected_structures | ✅ Passed |
| XlsxCompatibilityTests.Import_of_independently_authored_workbook_maps_formats_and_reports_gaps | ✅ Passed |
| XlsxCompatibilityTests.Macro_enabled_files_are_reported_and_never_executed | ✅ Passed |
