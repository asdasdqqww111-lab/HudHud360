# تقرير التحقق الهندسي — الالتزام b879a34

**الفرع:** `arena/80c72e92-hudhud360` · **الهدف:** مراجعة الالتزام `b879a34` وبناء/اختبار/حزم فعلياً وإصلاح ما يظهر.
**التاريخ:** 2026-12-26 · **البيئة:** Linux (Debian) في حاضنة Arena — بلا Windows، بلا .NET SDK، والشبكة الخارجية مقيدة بنطاق ضيّق (github.com وpypi.org وأمثالهما فقط).

> **الحكم الصريح: غير جاهز للإنتاج.** لم يُنفَّذ أي بناء أو اختبار .NET فعلي في هذه البيئة (استحالة موثقة أدناه)، لذلك كل نتائج التشغيل هنا **Not Run** ما لم يُذكر عكس ذلك صراحة. ما أُنجز: مراجعة diff كاملة، فحص ساكن منهجي، 43 حالة اختبار جديدة، 5 إصلاحات مؤكدة من المراجعة، مدقق Office مستقل (تم التحقق من الأداة نفسها)، وWorkflow GitHub Actions على `windows-latest` ينفذ Restore/Build/Test/Publish كاملاً عند تشغيله.

---

## 1. مراجعة التغييرات (Diff Review)

**المنهج:** مقارنة `b879a34` بالمصدر الأصلي المستخرج من الأرشيف (`HudHud360-1.1.0-Source`) بـ `diff -rq` و`diff -u` لكل ملف.

| البند | النتيجة |
|---|---|
| ملفات `src` المعدّلة | 39 ملفًا، تغييرات جراحية (+1 إلى +41 سطرًا لكل ملف) |
| ملفات جديدة | 5: `PasswordStrength.cs`، `ShellOpenGuard.cs`، `OperationSync.cs`، `OperationOffice.cs`، `Presentations/PowerPointService.cs` (+ `VocabularyTokenizer.cs` لم يكن في الأصل) |
| محذوفات | **لا شيء** — لا حذف ملفات ولا وظائف من الأصل |
| Tests/Docs | 3 ملفات اختبارات معدّلة + 4 وثائق بلافتات تصحيح HH-002 |
| نهايات الأسطر/BOM | **لا انجراف**: كل الملفات المعدّلة حافظت على LF وغياب BOM كما الأصل |
| ربط التغييرات بمشاكل موثقة | كل تغيير مربوط ببند HH من تقرير التدقيق (HH-002/006/007/008/009/010/011/012/016/018/020) |

**أهم ما فحصته المراجعة سطرًا بسطر:** `WorkflowEngine` (تحويل async صحيح، الجسر `RunSync` عبر `Task.Run` فقط للواجهات المتزامنة)، `PasswordHasher` وخدمتا كلمات المرور (ترتيب `PushHistory` قبل الاستبدال صحيح)، `SystemContext.UpgradeSettings` (تطبيع idempotent)، `UserService.SaveUser` (حفظ التاريخ في مسار بلا كلمة مرور جديدة)، عقد المكتب و`OperationPlan` (حدود العقد ورفض retries/تخطي).

## 2. البناء (Build)

**لم يُنفَّذ — استحالة بيئية موثقة بالأوامر الفعلية:**

```
$ which dotnet mono msbuild csc        → (لا شيء)
$ dotnet --list-sdks                   → bash: dotnet: command not found
$ ls /usr/share/dotnet ~/.dotnet ~/.nuget/packages → No such file or directory
$ curl -sS -I --max-time 10 https://api.nuget.org/v3/index.json
  → curl: (35) OpenSSL SSL_connect: SSL_ERROR_SYSCALL
$ curl ... https://builds.dotnet.microsoft.com / https://dot.net / https://deb.debian.org
  → (35) SSL_ERROR_SYSCALL (الكل)
```

المشروع يستهدف `net10.0` مع `global.json` ‏SDK ‏`10.0.100`؛ لا يمكن تثبيت SDK ولا استعادة حزم NuGet من هذه الحاضنة. لذلك:

| الخطوة | النتيجة |
|---|---|
| Restore | **Not Run** (لا SDK، وnuget.org محجوب) |
| Build (Release) | **Not Run** |
| Test | **Not Run** |
| Publish | **Not Run** |
| بديل مُسلَّم | `.github/workflows/windows-verify.yml` (12 خطوة على windows-latest: restore → build Release → test+TRX → WPF smoke → `publish.ps1` → OfficeSmoke → تحقق Python مستقل → رفع الحزم) — صيغة YAML تم التحقق منها آليًا محليًا |

**فحوص ساكنة بديلة نُفذت فعلًا:** مسح موازنة أقواس/سلاسل على 336 ملف `*.cs` (سليم عدا ملفين بحدود أداة في كود لم يُمسّ)، تحقق رمزي لكل الدعوات الجديدة مقابل تعريفاتها، `async void` = 0، `GetResult()` محصور في جسر `RunSync`.

## 3. PowerPoint وOffice

**ما أُضيف:** عقد `ExportExcel`/`CreateWord`/`CreatePresentation` (سابقًا)، وخدمة `PowerPointService`، واختباران جديدان هذا الإجراء: `Office_node_failure_writes_no_partial_file` (فشل قالب/عرض فارغ لا يترك ملفًا جزئيًا)، `ExportExcel_with_unknown_table_fails_validation_before_writing`.

**التدقيق الساكن لـ PowerPointService:** خريطة أجزاء قياسية كاملة ([Content_Types].xml، presentation، master/layouts ×2، theme، slides، rels متوافقة، core/app props)، إصدار 500 شريحة كحد، قراءة عكسية للتحقق. وجد الفحص قوسًا ناقصًا في `CoreProps` أُصلح سابقًا.

**التحقق المستقل (أداة `tools/verification/verify_office_files.py` — python-pptx/python-docx/openpyxl + فحص ZIP):**
- **اختبار ذاتي للأداة محليًا: 32/32 PASS** ضد عيّنات مولّدة بمكتبات Python بنفس العلامات المحتوائية (whitespace/الأرقام/العربية كلها مرت).
- **ملفات المنتج الحقيقية: Not Run هنا** — تُولَّد في CI عبر `tools/OfficeSmoke` (مسارات إنتاج حقيقية) ثم تُفحص بالأداة نفسها (خطوتا Workflow الأخيرتان).
- صحة المسارات/الصلاحيات/عدم الكتابة في Preview: مغطاة باختبارات xUnit (Not Run هنا، تعمل في CI).

## 4. الأمان

**إصلاح مؤكد من المراجعة:** `PasswordHasher.DefaultIterations` كان **310,000** لا 600,000 كما وُثّق سابقًا (OWASP الحالي ≥600k) — **صُحّح إلى 600,000** مع اختبار حارس `Production_work_factor_meets_current_guidance`.

**اختبارات جديدة (`SecurityHardeningTests.cs` — 31 حالة):** مصفوفة قواعد التركيب (غياب كل فئة، مسافة ليست رمزًا، مساواة اسم المستخدم، قواعد مخففة)، تنسيق التجزئة وفرادة الملح والتحقق من الزمن الثابت، كشف القدمات (`NeedsRehash`)، منع إعادة الاستخدام عبر التاريخ والتقليم، مصفوفة `ShellOpenGuard` (حظر exe/ps1/msi/lnk/msix/psm1، تأكيد الروابط والمجهول، سماح المجلدات حتى باسم تنفيذي)، واختباران خدميان (سجل إعادة استخدام المنصة والنظام يرفض القديم والضعيف والمطابق للحالي). كلها **Not Run** هنا.

**تغطية قائمة سابقة (راجعتها):** `SecurityTests`/`PermissionTests`/`RbacTests` تغطي صلاحيات الجداول والحقول والأدوار وعزل الإضافات (`PluginIsolationTests`) وسجل التدقيق — التنفيذ الفعلي متروك لـ CI.

## 5. ONNX والتوكنيزر

**اختبارات جديدة (`TokenizerTests.cs` — 9 حالات):** ذهاب/عودة عربي وإنجليزي عبر المعرفات، كلمة مجهولة تتفكك لأحرف (4 معرفات لـ «ملاس»، كلها داخل المفردات — لا معرفات مخترعة)، تواريخ/أوقات/أرقام كوحدة واحدة، توحيد إملائي عربي (أحمد/إحداثيات)، حفظ/تحميل بنفس المعرفات، رفض ملفات مفردات مشوّهة، وبوابة ONNX: بلا نموذج+مفردات لا توليد ولا معرفات زائفة.

**إصلاحان من المراجعة:** `Train` كان يعدّد `corpus` مرتين (يفسد مع المولّدات الكسولة) — أصبح ماديًا مرة واحدة؛ `Load` يقبل أي JSON — أصبح يتحقق بنيويًا (بادئا pad/unk، لا فراغات، لا ازدواج) ويرفض المشوّه.

## 6. قواعد البيانات

**اختبارات جديدة (`DbMigrationTests.cs` — حالتان):** قاعدة v2 بزرعة حارسة تُرقّى إلى v3 (ينشأ `_hh_operation_requests` ويُكتب فيه وتبقى البيانات و`db_version=3`، والتكرار idempotent)، وقاعدة جديدة تولد بالإصدار الحالي.

**مراجعة ساكنة للترحيل:** آلة الحالات في `SystemDbInitializer` إضافة-فقط (`CREATE TABLE IF NOT EXISTS` في V3)؛ قاعدة قديمة v2 تأخذ V3 فقط، وجديدة v0 تأخذ V1+V2+V3 بمعاملة واحدة. النسخ/الاستعادة وتنظيف المتقاعدات: مساراتها (قفل صيانة حصري + نسخة أمان تلقائية + تدقيق) رُوجعت سطرًا بسطر؛ **التنفيذ Not Run** هنا.

## 7. Windows

**غير متوفر إطلاقًا في هذه البيئة — Not Run بلا ادعاء.** المُسلَّم: Workflow أعلاه يشغّل `WindowsSmoke` على windows-latest بخطوة best-effort موثقة السبب (قد لا يوفّر الـ runner سطح مكتب تفاعليًا؛ فشلها لا يخفي نتائج البناء/الاختبارات). الاختبار اليدوي الكامل (Splash ← دخول ← استوديوهات ← عربي/RTL ← ثيمات ← إغلاق) يبقى مطلوبًا على جهاز Windows فعلي.

## 8. الحزم

**Not Run هنا** (نفس عائق SDK). رُوجع `scripts/publish.ps1` ساكنًا: بوابة اختبارات قبل الحزم، نشر App/PluginHost/Agent ذاتي الاحتواء win-x64، فحوص ملفات مطلوبة غير فارغة، سلامة مسارات ZIP، حمولة `app.zip` للمثبّت C#، نسخة محمولة + بصمات SHA-256. خطوة CI «Package» تنفذ السكربت كاملاً وترفع `release/*.zip` والبصمات. اختبار التشغيل من مسار مختلف/التثبيت/الإزالة دون مساس بالبيانات: **لم يُنفَّذ** ويحتاج جهازًا/VM نظيفًا.

## 9. إصلاحات هذه الجولة (مع اختبارات الانحدار)

| # | الخلل | الإصلاح | اختبار الانحدار |
|---|---|---|---|
| 1 | PBKDF2 بـ 310k بدل 600k | `DefaultIterations = 600_000` | `Production_work_factor_meets_current_guidance` |
| 2 | `Train` يعدّد corpus مرتين | تجميع في قائمة `List` مرة واحدة | `Arabic_and_english_roundtrip_through_ids` |
| 3 | `Load` يقبل مفردات مشوّهة بصمت | تحقق بنيوي + `InvalidDataException` | `Load_rejects_malformed_vocabularies` |
| 4 | فراغ يُحسب رمزًا في القوة | `IsSymbol` يستبعد المسافات | `Compliant_password_passes_and_each_missing_class_fails_once` |
| 5 | امتدادات حزم تنفيذية غير محظورة | إضافة msix/appx/psm1/psd1 للحظر | مصفوفة `ShellOpenGuardTests` |
| 6 | خطأ YAML في Workflow (نقطتان في اسم خطوة) | تنقيح الاسم + تحقق آلي | تحقق `yaml.safe_load` محليًا |

## 10. الأعداد والجاهزية

| المؤشر | القيمة |
|---|---|
| حالات اختبار ساكنة (منهج grep على tests/: ‏545 Fact + ‏31 Theory + ‏200 InlineData) | **776** (الملف التاريخي `Tests-1.1.tsv` المشتق من TRX يسرد 741 بمنهجية مختلفة قليلًا) |
| حالات جديدة في هذه الجولة | **43** |
| **Passed / Failed / Skipped منفذة فعليًا هنا** | **0 / 0 / — (Not Run: بيئة لا SDK ولا Windows)** |
| فحص أداة التحقق المستقلة (Office) | 32/32 PASS (اختبار ذاتي للأداة، لا لملفات المنتج) |

**درجة الجاهزية الإنتاجية (بالأدلة): غير جاهز — «مرشح مكتمل ساكنًا».** الكود اكتملت مراجعته وإصلاحاته الموثقة، لكن لا توجد أي أدلة تنفيذ على أي منصة. أول دليل حقيقي = تشغيل Workflow المرفقة. بعده يلزم: WindowsSmoke على سطح مكتب تفاعلي، اختبار تثبيت/إزالة على VM نظيف، واختبار نموذج ONNX حقيقي.

### الخطوات التالية الفورية
1. تشغيل `windows-verify.yml` من تبويب Actions (أو بدفعه إلى الفرع).
2. مراجعة TRX والتحقق من Office (خطوتا Python) وحزم `release/`.
3. أي فشل يظهر هناك: إصلاح + اختبار انحدار + إعادة تشغيل — عندها فقط تُحدَّث هذه الوثيقة بالأرقام الحقيقية.
