using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;

// هدهد ٣٦٠ — self-contained installer. The program and data roots are deliberately
// separate: upgrades replace only Program, while %LOCALAPPDATA%\HudHud360 keeps data.
const string AppName = "هدهد ٣٦٠";
const string ExeName = "HudHud360.exe";
string installRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HudHud360");
string programRoot = Path.Combine(installRoot, "Program");
string previous = Path.Combine(installRoot,".previous-program");
bool verifyOnly = args.Contains("--verify-only",StringComparer.OrdinalIgnoreCase);
bool noLaunch = args.Contains("--no-launch",StringComparer.OrdinalIgnoreCase);
string stagingRoot = Path.Combine(verifyOnly ? Path.GetTempPath() : installRoot, $".install-{Guid.NewGuid():N}");

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine($"{AppName} — برنامج التثبيت");
Console.WriteLine($"البرنامج: {programRoot}");
Console.WriteLine($"البيانات (لا تُمس): {installRoot}");

var asm = Assembly.GetExecutingAssembly();
var resName = asm.GetManifestResourceNames().SingleOrDefault(n => n.EndsWith("Payload.app.zip", StringComparison.Ordinal));
if (resName is null)
{
    Console.Error.WriteLine("الحمولة المضمنة غير موجودة. أنشئ Payload/app.zip ثم أعد نشر المثبّت.");
    return 1;
}

var requiredFiles = new[]
{
    "HudHud360.exe", "HudHud360.dll", "HudHud360.deps.json", "HudHud360.runtimeconfig.json",
    "HudHud360.PluginHost.exe", "HudHud360.Agent.exe"
};

try
{
    if (!verifyOnly) Directory.CreateDirectory(installRoot);
    using var updateLock=verifyOnly ? null : new FileStream(Path.Combine(installRoot,".update.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    if(!verifyOnly && !Directory.Exists(programRoot) && Directory.Exists(previous)) Directory.Move(previous,programRoot);
    Directory.CreateDirectory(stagingRoot);

    using var stream = asm.GetManifestResourceStream(resName)!;
    using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
    var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in zip.Entries)
    {
        var relative = SafeRelativePath(entry.FullName);
        if (relative is null) throw new InvalidDataException($"مسار غير آمن في الحمولة: {entry.FullName}");
        if (entry.Length < 0) throw new InvalidDataException($"حجم غير صالح في الحمولة: {entry.FullName}");
        if (string.IsNullOrEmpty(entry.Name)) continue;
        if (!files.Add(relative)) throw new InvalidDataException($"ملف مكرر في الحمولة: {relative}");
    }

    var missing = requiredFiles.Where(file => !files.Contains(file)).ToArray();
    if (missing.Length != 0)
        throw new InvalidDataException("ملفات البرنامج المطلوبة مفقودة من الحمولة: " + string.Join(", ", missing));

    // Extract to a private staging directory first. No user-data path is in the archive destination.
    foreach (var entry in zip.Entries)
    {
        var relative = SafeRelativePath(entry.FullName);
        if (relative is null || string.IsNullOrEmpty(entry.Name)) continue;
        var destination = Path.Combine(stagingRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var input = entry.Open();
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
        if(output.Length!=entry.Length)throw new InvalidDataException(relative);
    }
    if (verifyOnly) { Console.WriteLine($"تم التحقق من استخراج {files.Count} ملفاً دون تثبيت."); return 0; }
    // Switch program directories on the same volume. Do not touch databases or portable installations.
    if(File.Exists(Path.Combine(programRoot,"portable.flag")) || Directory.Exists(Path.Combine(programRoot,"HudHud360Data")))
        throw new IOException("هذا مجلد نسخة محمولة. انقل النسخة المحمولة مع بياناتها قبل التثبيت.");
    if(Directory.Exists(previous))Directory.Move(previous,Path.Combine(installRoot,$".previous-{Guid.NewGuid():N}"));
    if(Directory.Exists(programRoot)) Directory.Move(programRoot,previous);
    try{Directory.Move(stagingRoot,programRoot);}
    catch
    {
        if(Directory.Exists(previous)&&!Directory.Exists(programRoot))Directory.Move(previous,programRoot);
        throw;
    }

    var app = Path.Combine(programRoot, ExeName);
    if (!File.Exists(app)) throw new InvalidDataException("بعد الاستخراج لم يوجد ملف تشغيل البرنامج.");
    CreateShortcut(app, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName), AppName);
    CreateShortcut(app, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), $"{AppName}.lnk"), AppName);
    Console.WriteLine("تم تثبيت البرنامج وتحديث الاختصارات. بيانات المستخدم محفوظة.");

    if (noLaunch) return 0;
    try { Process.Start(new ProcessStartInfo(app) { UseShellExecute = true }); }
    catch (Exception ex) { Console.WriteLine("تعذّر التشغيل التلقائي: " + ex.Message); }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("فشل التثبيت: " + ex.Message);
    return 1;
}
finally
{
    try { if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, recursive: true); } catch { }
}

static string? SafeRelativePath(string raw)
{
    if (string.IsNullOrWhiteSpace(raw)) return null;
    var normalized = raw.Replace('\\', '/');
    if (normalized.StartsWith('/') || normalized.Contains('\0') || Path.IsPathRooted(normalized)) return null;
    var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
    if(parts.Length==0 || parts.Any(part => part is "." or ".." || part.Contains(':') || part.EndsWith(' ') || part.EndsWith('.')))return null;
    return string.Join('/', parts);
}

static void CreateShortcut(string targetExe, string linkPath, string description)
{
    try
    {
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        if (!OperatingSystem.IsWindows()) return;
        var wsh = Type.GetTypeFromProgID("WScript.Shell");
        if (wsh is null) return;
        dynamic shell = Activator.CreateInstance(wsh)!;
        dynamic link = shell.CreateShortcut(linkPath);
        link.TargetPath = targetExe;
        link.Description = description;
        link.WorkingDirectory = Path.GetDirectoryName(targetExe);
        link.Save();
    }
    catch (Exception e) { Console.Error.WriteLine($"تعذّر إنشاء الاختصار: {e.Message}"); }
}
