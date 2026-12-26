> **تصحيح وثائقي (HH-002) — 2026-12-26:** هوية الإصدار القانونية في الكود هي **1.1.0** (`Directory.Build.props`، و`PlatformService.AppVersion` مشتق من نسخة التجميعة). عدد حالات الاختبار **741** حالة ساكنًا (`docs/Tests-1.1.tsv`)، ولم يُشغَّل أي اختبار في بيئة Linux هذه — كل نتائج التشغيل المذكورة أدناه تاريخية وغير مُتحقق منها حتى إعادة التشغيل على Windows (HH-001). بنود تاريخية تدّعي ميزات غير موجودة في هذا الكود (مثل UnifiedAppDefEngine وActionDebugger) لا تُعدّ وصفًا للكود الحالي. التفاصيل: `HudHud360_Comprehensive_Engineering_Audit.md` (HH-002).

# هدهد ٣٦٠

**1.1.0 — مرشح قبول Windows x64 مبني على RC5 المصحح**: [تقرير التنفيذ والاختبارات](docs/Release-1.1.md) · [خريطة المحركات والحدود](docs/Engine-Map-1.1.md) · [قائمة الاختبارات](docs/Tests-1.1.tsv). الأقسام التالية تخص إصدارات سابقة. لا تتطلب الحزم المنشورة تثبيت SDK. لاختبار واجهة WPF على Windows شغّل `scripts/test-typography.ps1`.

**Studios RC5 — إصدار اختبار:** [الاستخدام وحدود القبول](docs/Studios-RC5.md) · [فهرس الحقول](docs/RC5-Fields.tsv) · [أدوات الشاشة](docs/RC5-Tools.tsv) · [نتائج الاختبارات](docs/RC5-Tests.tsv). الإصدارات أدناه تاريخية.

**استديو الشاشات — ScreenStudio RC4:** [دليل الاستخدام والتحقق](docs/ScreenStudio-RC4.md) · [جرد الأدوات](docs/RC4-Tools.tsv) · [الاختبارات](docs/RC4-Tests.tsv). تقارير RC3 وما قبلها تاريخية.

**Studios RC3 — إصدار اختبار جزئي:** [التقرير الهندسي وحدود التغطية](docs/Studios-RC3.md) · [جرد التفاعل الساكن](docs/RC3-Controls.tsv) · [نتائج اختبارات المحركات](docs/RC3-Tests.tsv). النتائج الأقدم تخص إصداراتها فقط.

**تحديث محرر الإجراءات — Actions RC2:** [دليل الميزات وخطوات اختبار القوائم والنماذج](docs/Actions-RC2.md). نتائج RC1 أدناه تخص النسخة السابقة.

**نسخة اختبار استديو العمليات المعقدة — ComplexOperations-RC1** مبنية على 1.0.2. راجع [تقرير التنفيذ والقبول](docs/ComplexOperations-RC1.md) لنتائج هذه النسخة وحدودها؛ سجلات الإصدارات السابقة لا تصف هذا التعديل.

منشئ تطبيقات سطح مكتب لـ Windows **بدون برمجة / بأقل برمجة**، يعمل **محلياً بالكامل** بدون خادم أو إنترنت. صمّم قواعد بيانات حقيقية (SQLite) وشاشات ونماذج وقواعد وسير عمل وتقارير ولوحات معلومات وصلاحيات، ثم شغّلها كنظام مستقل.

- C# 14 / .NET 10 LTS، WPF، MVVM، DI، SQLite، EF Core + Dapper، xUnit.
- واجهة عربية بالكامل من اليمين لليسار.

## البدء السريع
```powershell
dotnet build HudHud360.sln -c Release
dotnet test tests\HudHud360.Tests
dotnet run --project src\HudHud360.App      # Windows
powershell -File scripts\publish.ps1         # محمولة + مُثبّت
```

## المحتويات
| المسار | الوصف |
|---|---|
| `src/` | 11 مشروعاً: Domain, Core, Security, Data, Office, Engines, Reporting, App (WPF), PluginSdk, PluginHost, Agent |
| `tests/HudHud360.Tests` | 741 حالة اختبار في بناء 1.1.0. اختبار الواجهة المنفصل: `tests/HudHud360.WindowsSmoke` |
| `scripts/` | سكربتات البناء والتغليف (PowerShell / Bash) |
| `installer/HudHud360.iss` | سكربت مُثبّت Inno Setup 6 |
| `release/` | النسخة المحمولة الجاهزة + بصمة SHA-256 |
| `docs/` | التوثيق |

## التوثيق
- [البنية المعمارية](docs/Architecture.md)
- [دليل المستخدم](docs/User-Guide.md)
- [البناء والتشغيل](docs/Build-and-Run.md)
- [متطلبات التشغيل](docs/Requirements.md)
- [سجل الاعتماديات والإصدارات](docs/Dependencies.md)
- [تقرير الاختبارات](docs/Test-Report.md)
- [تقرير الحالة: المكتمل وغير المكتمل](docs/Status-Report.md)
- [المستخدمون والصلاحيات والتشغيل المقيّد](docs/RBAC-Report.md)
- [محرك التقارير المتقدم والتصميم والطباعة](docs/Reporting-Report.md)
- [تقرير الأمان](docs/Security-Report.md)

## الحالة باختصار
**الإصدار 1.0.2** — تحسينات الواجهة والأداء. راجع `docs/Interface-1.0.2.md` لحدود التحقق واختبارات قبول Windows.

**أول تشغيل:** يُطلب إنشاء حساب مدير المنصة. لا يوجد حساب افتراضي. التفاصيل في [تقرير الحالة](docs/Status-Report.md).
