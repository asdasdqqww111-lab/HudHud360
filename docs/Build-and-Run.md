# البناء والتشغيل

## المتطلبات للمطور
- .NET SDK 10.0.100 أو أحدث (حسب `global.json`، يسمح بـ latestFeature دون إصدارات تجريبية).
- Windows 10 1809+ / Windows 11 لتشغيل الواجهة (WPF). المكتبات والاختبارات تُبنى وتعمل على Linux/macOS أيضاً.
- اختياري: Visual Studio 2026 / Rider، و Inno Setup 6 لبناء المُثبّت.

## الأوامر
```powershell
dotnet restore HudHud360.sln
dotnet build HudHud360.sln -c Release
dotnet test tests\HudHud360.Tests -c Release
dotnet run --project src\HudHud360.App          # Windows فقط
```
> على أجهزة بذاكرة قليلة استخدم `-m:1` لتقليل استهلاك الذاكرة.

## قياس الأداء (قابل للتكرار)
```powershell
dotnet run -c Release --project tests\HudHud360.Benchmarks -- --scale 1 --reps 3 --out docs\perf\benchmark-windows-scale1.md
dotnet run -c Release --project tests\HudHud360.Benchmarks -- --scale 4 --reps 3 --out docs\perf\benchmark-windows-scale4.md
```
- يعمل على مجلد بيانات مؤقت ويحذفه بعد الانتهاء، ولا يلمس بياناتك. استخدم Release دائماً (التقرير يذكر الإعداد المستخدم).
- زمن بدء الواجهة: يُكتب سطر «زمن البدء حتى ظهور مدير الأنظمة» في سجل اليوم. التفاصيل في `docs/Performance-Report.md`.

## التراخيص والإشعارات
```bash
dotnet restore HudHud360.sln
python3 scripts/gen-notices.py      # يعيد توليد THIRD-PARTY-NOTICES.txt ويفشل إن وُجد ترخيص غير معروف
dotnet list HudHud360.sln package --vulnerable --include-transitive
```
- **مستوى ترخيص QuestPDF** يُحدَّد وقت البناء، والافتراضي Community (للجهات المؤهلة فقط، راجع `docs/Dependencies.md`):
  `dotnet publish src\HudHud360.App -c Release -r win-x64 --self-contained true -p:QuestPdfLicense=Professional`
  القيم المسموحة: `Community` و`Professional` و`Enterprise`.
- السكربتان `publish.sh` و`publish.ps1` ينسخان `THIRD-PARTY-NOTICES.txt` ومجلد `licenses\` إلى الناتج، و`publish.sh` يعيد توليد الإشعارات أولاً.

## الوكيل المحلي (اختياري)
- `HudHud360.Agent.exe --once` يشغّل دورة واحدة ثم يخرج (للتجربة). ولا يفعل شيئاً ما لم تُفعَّل الموافقة من مدير الأنظمة.
- خدمة Windows تُنشأ فقط إذا اختار المستخدم مهمة «الوكيل المحلي» في المُثبّت، وهي غير محددة افتراضياً.

## التغليف
| الناتج | الأمر | ملاحظات |
|---|---|---|
| نسخة محمولة + مُثبّت | `powershell -ExecutionPolicy Bypass -File scripts\publish.ps1` | يشغل الاختبارات أولاً ويتوقف إن فشلت، وينتج النسخة المحمولة وحزمة `setup.zip` بعد التحقق من الحمولة؛ Inno Setup اختياري للمثبت التقليدي |
| نسخة محمولة من Linux | `scripts/publish.sh` | ينشر win-x64 ذاتي الاحتواء، يتحقق من الملفات، يبني `src/HudHud360.Installer/Payload/app.zip` من **كل** ناتج النشر، ثم ينتج الحزم وبصمات SHA-256 |
| المُثبّت يدوياً | `ISCC.exe /DAppVersion=1.0.2 /DPublishDir=..\artifacts\publish\HudHud360 installer\HudHud360.iss` | |

- النشر **ذاتي الاحتواء** (Self-contained, win-x64): لا يحتاج المستخدم لتثبيت .NET.
- **المحمولة:** ملف `portable.flag` بجوار البرنامج ← البيانات في `HudHud360Data\` بجواره.
- قبل نشر المثبّت المضمّن، يجب أن يحتوي `src/HudHud360.Installer/Payload/app.zip` على ناتج النشر الكامل. السكربتان تنشئانه وتتحققان من سلامة ZIP والملفات التنفيذية المطلوبة؛ تشغيل نشر المثبّت يدوياً بدونه مرفوض. حزمة التثبيت تستخرج البرنامج إلى `%LocalAppData%\HudHud360\Program`، بينما تبقى البيانات في `%LocalAppData%\HudHud360` ولا تُحذف عند التحديث أو الإصلاح أو إزالة البرنامج.

## التشغيل لأول مرة
1. شغّل `HudHud360.exe` ← يفتح «مدير الأنظمة».
2. «نظام جديد» ← فارغ أو من قالب ← حدد اسم المسؤول وكلمة مروره (تُطلب عند أول فتح للنظام).
3. «تصميم» يفتح الاستوديو، و«تشغيل» يفتح بيئة التشغيل.

## السجلات
- سجلات التطبيق: `<DataRoot>\Logs\` (ملف يومي). سجل كل نظام: `Data\Systems\{SystemID}\Logs\`.
- لا تُرسل أي سجلات خارج الجهاز.
