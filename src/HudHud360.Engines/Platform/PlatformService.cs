using System.IO.Compression;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Platform;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Blocks;
using HudHud360.Engines.Design;
using HudHud360.Engines.System;
using HudHud360.Engines.Templates;
using HudHud360.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace HudHud360.Engines.Platform;

/// <summary>
/// Manager-level operations: system registry, creation from blank/template, copy, rename, delete,
/// backup/verify/restore, package export/import, integrity checks, templates, block library and plugin manifests.
/// Each system is fully isolated in its own folder and database.
/// </summary>
public sealed partial class PlatformService : IDisposable
{
    /// <summary>The single source of truth for the product version: the assembly version set by Directory.Build.props (Version).</summary>
    public static string AppVersion { get; } = FormatVersion(typeof(PlatformService).Assembly.GetName().Version);

    private static string FormatVersion(Version? v) => v is null ? "1.2.0" : $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}";
    public Runtime.HudHudCoreEngine Engine { get; }
    private readonly global::System.Collections.Concurrent.ConcurrentDictionary<SystemServices,byte> _children = new();
    public void Dispose() => Engine.Dispose();
    private readonly ISecretProtector _protector;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;
    public PlatformPaths Paths { get; }
    /// <summary>Platform identity, sessions, assignments and the security log. Every administrative method demands a platform session (PlatformService.Secured.cs).</summary>
    public Security.PlatformSecurityService Security { get; }

    public PlatformService(PlatformPaths paths, ISecretProtector protector, ILoggerFactory? loggerFactory = null)
    {
        Paths = paths;
        _protector = protector;
        _loggers = loggerFactory ?? NullLoggerFactory.Instance;
        _log = _loggers.CreateLogger("HudHud360.Platform");
        Engine=new(null,_log);
        Engine.Add("storage",()=>{paths.EnsureCreated();PlatformMigrator.Migrate(paths.PlatformDb);return paths;});
        Engine.Add("identity",()=>new Security.PlatformSecurityService(this,paths.PlatformDb,_loggers.CreateLogger("HudHud360.Security")),"storage");
        Engine.Add("systems",()=>_children,"identity");
        Engine.Add("jobs",()=>new JobCoordinator(Paths.PlatformDb),"storage");
        Engine.Add("plugins",()=>new Lazy<Plugins.PluginRuntime>(()=>new Plugins.PluginRuntime(this,PluginHostOptions,_loggers.CreateLogger("Plugins"))),"identity");
        Engine.Start();
        Security=Engine.Service<Security.PlatformSecurityService>("identity");
        Engine.OnDrained=()=>{foreach(var child in _children.Keys)child.Dispose(); _pluginRuntime?.Dispose();};
    }

    private PlatformDbContext Db() => PlatformDbContext.Create(Paths.PlatformDb);
    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    private static string Stamp() => DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");

    // ------------------------------------------------------------------ registry

    private string ResolveStorage(SystemEntry e)
    {
        if (string.IsNullOrWhiteSpace(e.SystemId) || e.SystemId is "." or ".." || e.SystemId.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new InvalidDataException("معرّف نظام غير صالح");
        var local = Paths.SystemFolder(e.SystemId);
        return File.Exists(new SystemPaths(local).Database) || !Directory.Exists(e.StoragePath) ? local : e.StoragePath;
    }

    private SystemInfo ToInfo(SystemEntry e) => new()
    {
        SystemId = e.SystemId, Name = e.Name, Description = e.Description, Color = e.Color, Icon = e.Icon, HasLogo = e.HasLogo, StoragePath = ResolveStorage(e),
        TemplateId = e.TemplateId, CreatedAt = e.CreatedAt, ModifiedAt = e.ModifiedAt, LastOpenedAt = e.LastOpenedAt, LastBackupAt = e.LastBackupAt,
        DesignVersion = e.DesignVersion, AppVersion = e.AppVersion, IsFavorite = e.IsFavorite, IntegrityStatus = e.IntegrityStatus, IntegrityCheckedAt = e.IntegrityCheckedAt
    };

    private static void Copy(SystemInfo i, SystemEntry e)
    {
        e.SystemId = i.SystemId; e.Name = i.Name; e.Description = i.Description; e.Color = i.Color; e.Icon = i.Icon; e.HasLogo = i.HasLogo; e.StoragePath = i.StoragePath;
        e.TemplateId = i.TemplateId; e.CreatedAt = i.CreatedAt; e.ModifiedAt = i.ModifiedAt; e.LastOpenedAt = i.LastOpenedAt; e.LastBackupAt = i.LastBackupAt;
        e.DesignVersion = i.DesignVersion; e.AppVersion = i.AppVersion; e.IsFavorite = i.IsFavorite; e.IntegrityStatus = i.IntegrityStatus; e.IntegrityCheckedAt = i.IntegrityCheckedAt;
    }

    private void Upsert(SystemInfo info)
    {
        using var db = Db();
        var e = db.Systems.Find(info.SystemId);
        if (e is null) { e = new SystemEntry(); Copy(info, e); db.Systems.Add(e); }
        else Copy(info, e);
        db.SaveChanges();
    }

    internal List<SystemInfo> SystemsCore(string? search = null, bool favoritesOnly = false)
    {
        using var db = Db();
        var list = db.Systems.AsNoTracking().ToList().Select(ToInfo);
        if (favoritesOnly) list = list.Where(s => s.IsFavorite);
        if (!string.IsNullOrWhiteSpace(search))
            list = list.Where(s => s.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) || (s.Description ?? "").Contains(search, StringComparison.CurrentCultureIgnoreCase));
        return list.OrderByDescending(s => s.IsFavorite).ThenByDescending(s => s.LastOpenedAt ?? s.CreatedAt).ToList();
    }

    internal List<SystemInfo> RecentCore(int count = 8) =>
        SystemsCore().Where(s => s.LastOpenedAt is not null).OrderByDescending(s => s.LastOpenedAt).Take(count).ToList();

    internal SystemInfo GetCore(string systemId)
    {
        using var db = Db();
        var e = db.Systems.AsNoTracking().FirstOrDefault(x => x.SystemId == systemId) ?? throw new HudHudException(ErrorCategory.NotFound, "النظام غير موجود في سجل الأنظمة.");
        return ToInfo(e);
    }

    private void EnsureUniqueName(string name, string? exceptId = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new HudHudException(ErrorCategory.Validation, "اسم النظام مطلوب.");
        if (name.Trim().Length > 120) throw new HudHudException(ErrorCategory.Validation, "اسم النظام طويل جداً (الحد 120 حرفاً).");
        if (SystemsCore().Any(s => s.SystemId != exceptId && string.Equals(s.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase)))
            throw new HudHudException(ErrorCategory.Conflict, $"يوجد نظام باسم «{name.Trim()}» مسبقاً.");
    }

    // ------------------------------------------------------------------ creation

    internal (SystemDesign Design, List<RoleTemplate> Roles) DesignForTemplateCore(string? templateId)
    {
        if (string.IsNullOrWhiteSpace(templateId))
        {
            var d = new SystemDesign();
            DesignOps.EnsureStandardNavigation(d);
            return (d, []);
        }
        if (templateId.StartsWith("custom:"))
        {
            using var db = Db();
            var key = templateId[7..];
            var t = db.Templates.AsNoTracking().FirstOrDefault(x => x.Id == key) ?? throw new HudHudException(ErrorCategory.NotFound, "القالب غير موجود.");
            var p = Json.Deserialize<CustomTemplatePayload>(t.Json);
            return (p.Design, p.Roles);
        }
        if (templateId.StartsWith("plugin:"))
        {
            if (HiddenTemplateIds().Contains(templateId)) throw new HudHudException(ErrorCategory.NotFound, "القالب غير موجود.");
            var parts = templateId.Split(':', 3);
            var plugin = PluginsCore().FirstOrDefault(p => p.Id == parts.ElementAtOrDefault(1) && p.Enabled) ?? throw new HudHudException(ErrorCategory.NotFound, "الإضافة غير موجودة أو معطلة.");
            var pt = Json.Deserialize<PluginManifest>(plugin.ManifestJson).Templates.FirstOrDefault(t => t.Id == parts.ElementAtOrDefault(2)) ?? throw new HudHudException(ErrorCategory.NotFound, "القالب غير موجود في الإضافة.");
            return (Json.DeepClone(pt.Payload.Design), pt.Payload.Roles);
        }
        // Custom templates saved via SaveSystemAsTemplate are stored under their raw id; accept both the raw id and
        // the legacy "custom:" prefix so a template created in Template Studio can be used to create a system.
        using (var db = Db())
        {
            var custom = db.Templates.AsNoTracking().FirstOrDefault(x => x.Id == templateId && x.Category != "_temp");
            if (custom is not null)
            {
                var cp = Json.Deserialize<CustomTemplatePayload>(custom.Json);
                return (cp.Design, cp.Roles);
            }
        }
        // A built-in template the administrator deleted permanently stays deleted: its definition ships with
        // the program, so a tombstone row in the platform database makes resolution fail here - across
        // restarts and updates - until the template is explicitly restored.
        if (HiddenTemplateIds().Contains(templateId)) throw new HudHudException(ErrorCategory.NotFound, "القالب غير موجود.");
        var tpl = TemplateCatalog.Find(templateId) ?? throw new HudHudException(ErrorCategory.NotFound, "القالب غير موجود.");
        var r = tpl.Build();
        return (r.Design, r.Roles);
    }

    internal SystemInfo CreateSystemCore(NewSystemRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name) && req.TemplateId is { } tid && TemplateCatalog.Find(tid) is { DefaultSystemName: { Length: > 0 } dn }) req.Name = dn;
        EnsureUniqueName(req.Name);
        var (design, roles) = DesignForTemplateCore(req.TemplateId);
        var info = new SystemInfo { Name = req.Name.Trim(), Description = req.Description, Color = req.Color, Icon = req.Icon, TemplateId = req.TemplateId, AppVersion = AppVersion };
        info.StoragePath = Paths.SystemFolder(info.SystemId);
        try
        {
            using var ctx = SystemContext.Create(info, design, _protector, _loggers.CreateLogger($"System.{info.SystemId}"));
            var audit = new AuditService(ctx);
            var users = new Security.UserService(ctx, audit);
            // 1.3: people sign in with platform accounts; a local administrator is only created when explicitly requested (legacy API)
            if (string.IsNullOrEmpty(req.AdminPassword)) users.EnsureBuiltInRoles();
            else users.CreateInitialAdmin(req.AdminUserName, req.AdminDisplayName, req.AdminPassword);
            users.ApplyRoleTemplates(roles);
            audit.Write(null, "إنشاء النظام", newValues: new { info.Name, Template = req.TemplateId ?? "فارغ" }, source: "مدير الأنظمة");
            info.DesignVersion = ctx.DesignVersion;
            ctx.WriteManifest();
        }
        catch
        {
            SqliteDb.ReleaseAll();
            ArchiveTools.DeleteDirectoryRobust(info.StoragePath);
            throw;
        }
        Upsert(info);
        LogEvent("Info", "إنشاء", $"تم إنشاء النظام «{info.Name}»", info.SystemId);
        return info;
    }

    /// <summary>Opens a system (the caller then logs a user in). Every open system has its own context and services.</summary>
    internal SystemServices OpenCore(string systemId, IExportService? exporter = null)
    {
        var info = GetCore(systemId);
        if (!Directory.Exists(info.StoragePath)) throw new HudHudException(ErrorCategory.NotFound, $"مجلد النظام «{info.Name}» غير موجود: {info.StoragePath}");
        var ctx = SystemContext.Open(info, _protector, _loggers.CreateLogger($"System.{info.SystemId}"));
        info.LastOpenedAt = DateTime.UtcNow;
        info.DesignVersion = ctx.DesignVersion;
        Upsert(info);
        ctx.DesignChanged += (_, _) => { var i = GetCore(systemId); i.DesignVersion = ctx.DesignVersion; i.ModifiedAt = DateTime.UtcNow; Upsert(i); };
        try
        {
            var isolated=new Plugins.PluginRuntime(this,PluginHostOptions,_loggers.CreateLogger("Plugins"));
            var system=new SystemServices(ctx, exporter, LibraryBlocksCore) { PluginInvoker = isolated };
            system.Engine.OnDrained=()=>{_children.TryRemove(system,out _);isolated.Dispose();};
            _children.TryAdd(system,0);
            return system;
        }
        catch {ctx.Dispose();throw;}
    }
    /// <summary>Cross-process job leases and run log (shared with the optional local agent).</summary>
    public JobCoordinator Jobs => Engine.Service<JobCoordinator>("jobs");

    private global::HudHud360.Engines.Plugins.PluginRuntime? _pluginRuntime;
    /// <summary>Options for the isolated plugin host (tests point HostFolder at the build output). Set before first use.</summary>
    public global::HudHud360.Engines.Plugins.PluginHostOptions PluginHostOptions { get; set; } = new();
    public global::HudHud360.Engines.Plugins.PluginRuntime PluginRuntime =>
        _pluginRuntime = Engine.Service<Lazy<Plugins.PluginRuntime>>("plugins").Value;

    internal void UpdateInfoCore(string systemId, string name, string? description, string color, string? icon)
    {
        EnsureUniqueName(name, systemId);
        var info = GetCore(systemId);
        info.Name = name.Trim(); info.Description = description; info.Color = color; info.Icon = icon; info.ModifiedAt = DateTime.UtcNow;
        Upsert(info);
        UpdateManifestInfo(info);
        LogEvent("Info", "تعديل", $"تم تحديث بيانات النظام «{info.Name}»", systemId);
    }

    internal void SetFavoriteCore(string systemId, bool favorite)
    {
        var info = GetCore(systemId); info.IsFavorite = favorite; Upsert(info);
    }

    internal void SetLogoCore(string systemId, string? imagePath)
    {
        var info = GetCore(systemId);
        var target = new SystemPaths(info.StoragePath).Logo;
        if (imagePath is null) { if (File.Exists(target)) File.Delete(target); info.HasLogo = false; }
        else
        {
            var ext = Path.GetExtension(imagePath).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp")) throw new HudHudException(ErrorCategory.Validation, "صيغة الشعار يجب أن تكون PNG أو JPG أو BMP.");
            if (new FileInfo(imagePath).Length > 5 * 1024 * 1024) throw new HudHudException(ErrorCategory.Validation, "حجم الشعار يجب ألا يتجاوز 5 ميغابايت.");
            File.Copy(imagePath, target, true);
            info.HasLogo = true;
        }
        info.ModifiedAt = DateTime.UtcNow;
        Upsert(info);
        UpdateManifestInfo(info);
    }

    private static void UpdateManifestInfo(SystemInfo info)
    {
        var p = new SystemPaths(info.StoragePath);
        if (!File.Exists(p.Manifest)) return;
        var m = Json.Deserialize<SystemManifest>(File.ReadAllText(p.Manifest));
        m.Info = info;
        var tmp = p.Manifest + ".tmp";
        File.WriteAllText(tmp, Json.Serialize(m));
        File.Move(tmp, p.Manifest, true);
    }

    internal long SizeCore(string systemId) => ArchiveTools.DirectorySize(GetCore(systemId).StoragePath);

    /// <summary>Creates an independent copy (new SystemID, own folder, data copied via the SQLite backup API).</summary>
    internal SystemInfo CopySystemCore(string systemId, string newName)
    {
        EnsureUniqueName(newName);
        var src = GetCore(systemId);
        var sp = new SystemPaths(src.StoragePath);
        var copy = new SystemInfo { Name = newName.Trim(), Description = src.Description, Color = src.Color, Icon = src.Icon, HasLogo = src.HasLogo, TemplateId = src.TemplateId, DesignVersion = src.DesignVersion, AppVersion = AppVersion };
        copy.StoragePath = Paths.SystemFolder(copy.SystemId);
        var dp = new SystemPaths(copy.StoragePath);
        try
        {
            dp.EnsureCreated();
            new SqliteDb(sp.Database).BackupTo(dp.Database);
            ArchiveTools.CopyDirectory(sp.Attachments, dp.Attachments);
            ArchiveTools.CopyDirectory(sp.Office, dp.Office);
            ArchiveTools.CopyDirectory(Path.GetDirectoryName(sp.KeyFile)!, Path.GetDirectoryName(dp.KeyFile)!);
            if (File.Exists(sp.Logo)) File.Copy(sp.Logo, dp.Logo, true);
            using (var ctx = SystemContext.Open(copy, _protector))
            {
                ctx.WriteManifest();
                new AuditService(ctx).Write(null, "إنشاء نسخة من نظام", newValues: new { From = src.Name, To = copy.Name }, source: "مدير الأنظمة");
            }
        }
        catch
        {
            SqliteDb.ReleaseAll();
            ArchiveTools.DeleteDirectoryRobust(copy.StoragePath);
            throw;
        }
        Upsert(copy);
        LogEvent("Info", "نسخ", $"تم نسخ «{src.Name}» إلى «{copy.Name}»", copy.SystemId);
        return copy;
    }

    /// <summary>Deletes a system after the user typed its exact name. A safety backup is kept in the platform Backups folder by default.</summary>
    internal string? DeleteSystemCore(string systemId, string typedName, bool keepSafetyBackup = true)
    {
        var info = GetCore(systemId);
        if (!string.Equals(typedName?.Trim(), info.Name, StringComparison.Ordinal))
            throw new HudHudException(ErrorCategory.Validation, "الاسم المكتوب لا يطابق اسم النظام؛ لم يتم الحذف.");
        string? safety = null;
        if (keepSafetyBackup && File.Exists(new SystemPaths(info.StoragePath).Database))
        {
            Directory.CreateDirectory(Path.Combine(Paths.Backups, "Deleted"));
            safety = Path.Combine(Paths.Backups, "Deleted", $"{Safe(info.Name)}_{info.SystemId[..8]}_{Stamp()}.hhbak");
            WriteBackupArchive(info, safety, "before-delete", null, "نسخة أمان قبل حذف النظام");
        }
        SqliteDb.ReleaseAll();
        ArchiveTools.DeleteDirectoryRobust(info.StoragePath);
        using (var db = Db())
        {
            var e = db.Systems.Find(systemId);
            if (e is not null) db.Systems.Remove(e);
            db.SaveChanges();
        }
        LogEvent("Warning", "حذف", $"تم حذف النظام «{info.Name}»" + (safety is null ? "" : $" (نسخة أمان: {safety})"), systemId);
        return safety;
    }

    private static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));

    // ------------------------------------------------------------------ integrity

    internal IntegrityReport CheckIntegrityCore(string systemId)
    {
        var info = GetCore(systemId);
        var r = new IntegrityReport();
        var p = new SystemPaths(info.StoragePath);
        if (!File.Exists(p.Database)) { r.Problems.Add("ملف قاعدة البيانات مفقود."); Save(); return r; }
        if (!File.Exists(p.Manifest)) r.Problems.Add("ملف البيان System.json مفقود.");
        try
        {
            using var ctx = SystemContext.Open(info, _protector);
            var db = ctx.Db.CheckIntegrity();
            r.Checks.Add(db.Count == 0 ? "سلامة قاعدة البيانات: سليمة" : "سلامة قاعدة البيانات: توجد مشكلات");
            r.Problems.AddRange(db);
            var plan = ctx.Schema.Plan(ctx.Design);
            r.Checks.Add(plan.HasChanges ? "تطابق البنية مع التصميم: غير متطابق" : "تطابق البنية مع التصميم: متطابق");
            if (plan.HasChanges) r.Problems.Add("بنية قاعدة البيانات لا تطابق التصميم: " + plan.Summary);
            var audit = new AuditService(ctx);
            var chain = audit.VerifyChain();
            r.Checks.Add(chain.Intact ? $"سلسلة سجل التدقيق: سليمة ({chain.Count} حدث)" : "سلسلة سجل التدقيق: تم اكتشاف تعديل");
            if (!chain.Intact) r.Problems.Add($"سلسلة سجل التدقيق مكسورة عند الحدث رقم {chain.BrokenAt}.");
            var att = new Files.AttachmentService(ctx, audit, new Notifications.NotificationService(ctx)).VerifyAll();
            r.Checks.Add(att.Count == 0 ? "المرفقات: سليمة" : $"المرفقات: {att.Count} مشكلة");
            r.Problems.AddRange(att);
        }
        catch (HudHudException ex) { r.Problems.Add(ex.Message); }
        catch (Microsoft.Data.Sqlite.SqliteException ex) { r.Problems.Add("تعذر فتح قاعدة البيانات: " + ex.Message); }
        Save();
        return r;

        void Save()
        {
            info.IntegrityStatus = r.Status; info.IntegrityCheckedAt = DateTime.UtcNow;
            Upsert(info);
        }
    }

    /// <summary>Retired physical tables/columns that still hold data (maintenance visibility, HH-018).</summary>
    internal List<string> RetiredItemsCore(string systemId)
    {
        var info = GetCore(systemId);
        using var ctx = SystemContext.Open(info, _protector);
        return ctx.Schema.ListRetired();
    }

    /// <summary>
    /// Permanently drops retired tables after an automatic safety backup. The system must be closed
    /// (exclusive maintenance lease), same as restore — see <see cref="RestoreCore"/>.
    /// </summary>
    internal (int Count, string SafetyBackup) PurgeRetiredCore(string systemId, string userName)
    {
        var info = GetCore(systemId);
        using var maintenance = SystemContext.Lease(info.StoragePath, exclusive: true);
        var safety = BackupCore(systemId, "pre-purge-retired", note: "نسخة أمان تلقائية قبل حذف الجداول المتقاعدة").Path;
        using var ctx = SystemContext.OpenForRestore(info, _protector);
        var count = ctx.Schema.PurgeRetiredTables(userName);
        new AuditService(ctx).Write(null, "حذف الجداول المتقاعدة", newValues: new { Count = count, Safety = safety }, source: "مدير الأنظمة");
        LogEvent("Warning", "صيانة", $"حُذفت {count} جداول متقاعدة من النظام «{info.Name}» (نسخة أمان: {safety})", systemId);
        return (count, safety);
    }

    // ------------------------------------------------------------------ backup / restore

    private BackupManifest WriteBackupArchive(SystemInfo info, string destination, string kind, string? password, string? note)
    {
        var p = new SystemPaths(info.StoragePath);
        Directory.CreateDirectory(Paths.Temp);
        var tmpDb = Path.Combine(Paths.Temp, $"bk_{Stamp()}_{Guid.NewGuid():N}.db");
        var tmpZip = Path.Combine(Paths.Temp, $"bk_{Stamp()}_{Guid.NewGuid():N}.zip");
        var manifest = new BackupManifest { SystemId = info.SystemId, SystemName = info.Name, CreatedAt = Now(), Kind = kind, Note = note, DatabaseVersion = SystemDbInitializer.CurrentVersion, DesignVersion = info.DesignVersion, AppVersion = AppVersion };
        try
        {
            new SqliteDb(p.Database).BackupTo(tmpDb);
            using (var fs = File.Create(tmpZip))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                manifest.Files.Add(ArchiveTools.AddFile(zip, tmpDb, "System.db"));
                if (File.Exists(p.Manifest)) manifest.Files.Add(ArchiveTools.AddFile(zip, p.Manifest, "System.json"));
                if (File.Exists(p.Logo)) manifest.Files.Add(ArchiveTools.AddFile(zip, p.Logo, "logo.png"));
                if (File.Exists(p.KeyFile)) manifest.Files.Add(ArchiveTools.AddFile(zip, p.KeyFile, "keys/system.key"));
                manifest.Files.AddRange(ArchiveTools.AddDirectory(zip, p.Attachments, "Attachments"));
                manifest.Files.AddRange(ArchiveTools.AddDirectory(zip, p.Office, "Office"));
                if (password is not null)
                {
                    var raw = new SystemKeyRing(_protector, p.KeyFile).GetOrCreateKey();
                    ArchiveTools.AddText(zip, "keys/system.key.pw", Convert.ToBase64String(Aead.EncryptWithPassword(password, raw)));
                    manifest.PortableKeyIncluded = true;
                }
                ArchiveTools.AddText(zip, "backup.json", Json.Serialize(manifest));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            if (password is null) File.Move(tmpZip, destination, true);
            else
            {
                var bytes = File.ReadAllBytes(tmpZip);
                if (bytes.LongLength > 1024L * 1024 * 1024) throw new HudHudException(ErrorCategory.Validation, "حجم النسخة يتجاوز 1 غيغابايت؛ التشفير بكلمة مرور متاح للنسخ الأصغر فقط. أنشئ نسخة غير مشفرة واحفظها في مكان آمن.");
                File.WriteAllBytes(destination, Aead.EncryptWithPassword(password, bytes));
            }
            return manifest;
        }
        finally
        {
            if (File.Exists(tmpDb)) File.Delete(tmpDb);
            if (File.Exists(tmpZip)) File.Delete(tmpZip);
        }
    }

    internal BackupRecord BackupCore(string systemId, string kind = "manual", string? password = null, string? destinationFolder = null, string? note = null, int? retention = null)
    {
        var info = GetCore(systemId);
        if (password is not null && password.Length < 6) throw new HudHudException(ErrorCategory.Validation, "كلمة مرور النسخة يجب ألا تقل عن 6 أحرف.");
        var folder = destinationFolder ?? new SystemPaths(info.StoragePath).Backups;
        var path = Path.Combine(folder, $"{Safe(info.Name)}_{Stamp()}_{kind}.hhbak");
        WriteBackupArchive(info, path, kind, password, note);
        var verify = VerifyBackupCore(path, password);
        var rec = new BackupRecord
        {
            SystemId = systemId, SystemName = info.Name, Path = path, CreatedAt = DateTime.Now, Size = new FileInfo(path).Length, Sha256 = ArchiveTools.FileHash(path),
            Kind = kind, Encrypted = password is not null, VerifiedStatus = verify.Ok ? "تم التحقق" : "فشل التحقق: " + string.Join("؛ ", verify.Problems), Note = note
        };
        using (var db = Db()) { db.Backups.Add(rec); db.SaveChanges(); }
        info.LastBackupAt = DateTime.UtcNow; Upsert(info);
        LogEvent(verify.Ok ? "Info" : "Error", "نسخ احتياطي", $"نسخة احتياطية للنظام «{info.Name}»: {rec.VerifiedStatus}", systemId);
        if (!verify.Ok) throw new HudHudException(ErrorCategory.Integrity, "تم إنشاء النسخة لكن فشل التحقق منها: " + string.Join("؛ ", verify.Problems));
        if (kind == "auto" && retention is > 0) ApplyRetention(systemId, retention.Value);
        return rec;
    }

    private void ApplyRetention(string systemId, int keep)
    {
        using var db = Db();
        var old = db.Backups.Where(b => b.SystemId == systemId && b.Kind == "auto").OrderByDescending(b => b.CreatedAt).Skip(keep).ToList();
        foreach (var b in old)
        {
            if (File.Exists(b.Path)) File.Delete(b.Path);
            db.Backups.Remove(b);
        }
        db.SaveChanges();
    }

    internal List<BackupRecord> BackupsCore(string? systemId = null)
    {
        using var db = Db();
        var q = db.Backups.AsNoTracking().AsQueryable();
        if (systemId is not null) q = q.Where(b => b.SystemId == systemId);
        return q.OrderByDescending(b => b.CreatedAt).ToList();
    }

    /// <summary>Returns a plain zip path for a backup/package file (decrypting to a temp file when needed).</summary>
    private (string Path, bool Temp) PlainArchive(string file, string? password)
    {
        if (!File.Exists(file)) throw new HudHudException(ErrorCategory.NotFound, "الملف غير موجود.");
        var head = new byte[9];
        using (var fs = File.OpenRead(file)) _ = fs.Read(head, 0, 9);
        if (!head.AsSpan().SequenceEqual("HH360ENC1"u8)) return (file, false);
        if (string.IsNullOrEmpty(password)) throw new HudHudException(ErrorCategory.Validation, "هذا الملف مشفر؛ أدخل كلمة المرور.");
        byte[] plain;
        try { plain = Aead.DecryptWithPassword(password, File.ReadAllBytes(file)); }
        catch (global::System.Security.Cryptography.CryptographicException) { throw new HudHudException(ErrorCategory.Validation, "كلمة المرور غير صحيحة أو الملف تالف."); }
        Directory.CreateDirectory(Paths.Temp);
        var tmp = Path.Combine(Paths.Temp, $"dec_{Stamp()}_{Guid.NewGuid():N}.zip");
        File.WriteAllBytes(tmp, plain);
        return (tmp, true);
    }

    internal BackupVerification VerifyBackupCore(string file, string? password = null)
    {
        var problems = new List<string>();
        BackupManifest? manifest = null;
        (string Path, bool Temp) arc = default;
        var tmpDb = Path.Combine(Paths.Temp, $"verify_{Stamp()}_{Guid.NewGuid():N}.db");
        try
        {
            arc = PlainArchive(file, password);
            using var zip = ZipFile.OpenRead(arc.Path);
            var json = ArchiveTools.ReadText(zip, "backup.json");
            if (json is null) return new(false, [$"الملف ليس نسخة احتياطية لـ{Brand.Name}."], null);
            manifest = Json.Deserialize<BackupManifest>(json);
            if (manifest.Format != BackupManifest.FormatName) problems.Add("صيغة النسخة غير معروفة.");
            if (manifest.DatabaseVersion > SystemDbInitializer.CurrentVersion) problems.Add("النسخة أُنشئت بإصدار أحدث من البرنامج.");
            problems.AddRange(ArchiveTools.VerifyEntries(zip, manifest.Files));
            var files = manifest.Files.ToDictionary(x => x.Path, StringComparer.OrdinalIgnoreCase);
            if (!files.ContainsKey("System.db") || !files.ContainsKey("System.json") || string.IsNullOrWhiteSpace(manifest.SystemId)) problems.Add("بيان النظام ناقص");
            if (zip.Entries.Select(x => x.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != zip.Entries.Count) problems.Add("مدخلات مكررة");
            foreach (var entry in zip.Entries)
                if (entry.FullName != "backup.json" && !(arc.Temp && entry.FullName == "keys/system.key.pw") && !files.ContainsKey(entry.FullName)) problems.Add("ملف خارج البيان: " + entry.FullName);
            var metadata = Json.Deserialize<SystemManifest>(ArchiveTools.ReadText(zip, "System.json") ?? throw new InvalidDataException());
            if (metadata.Format != "HudHud360.System" || metadata.Info.SystemId != manifest.SystemId) problems.Add("هوية النظام لا تطابق بيان النسخة");
            var dbEntry = zip.GetEntry("System.db");
            if (dbEntry is null) problems.Add("قاعدة البيانات مفقودة من النسخة.");
            else
            {
                dbEntry.ExtractToFile(tmpDb, true);
                problems.AddRange(new SqliteDb(tmpDb).CheckIntegrity());
                using var c = new SqliteDb(tmpDb).Open();
                if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE name = '_hh_design'") == 0) problems.Add("قاعدة البيانات لا تحتوي تصميم نظام.");
                else _ = Json.Deserialize<SystemDesign>(c.QuerySingle<string>("SELECT json FROM _hh_design WHERE id=1"));
                foreach (var a in c.Query<(string Name, string Stored, string Hash)>("SELECT file_name, stored_path, sha256 FROM _hh_attachments WHERE deleted=0"))
                {
                    var key = "Attachments/" + a.Stored.Replace('\\', '/');
                    if (!files.TryGetValue(key, out var attached) || zip.GetEntry(key) is null) problems.Add("مرفق مفقود: " + a.Name);
                    else if (!string.Equals(attached.Sha256, a.Hash, StringComparison.OrdinalIgnoreCase)) problems.Add("بصمة المرفق غير مطابقة: " + a.Name);
                }
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or global::System.Text.Json.JsonException) { problems.Add(e.Message); }
        catch (InvalidDataException) { problems.Add("الملف تالف أو ليس أرشيفاً صالحاً."); }
        catch (HudHudException ex) { problems.Add(ex.Message); }
        catch (Microsoft.Data.Sqlite.SqliteException ex) { problems.Add("قاعدة البيانات داخل النسخة غير صالحة: " + ex.Message); }
        finally
        {
            SqliteDb.ReleaseAll();
            if (File.Exists(tmpDb)) File.Delete(tmpDb);
            if (arc.Temp && File.Exists(arc.Path)) File.Delete(arc.Path);
        }
        return new(problems.Count == 0, problems, manifest);
    }

    private static readonly string[] DataItems = ["System.db", "System.db-wal", "System.db-shm", "System.json", "logo.png", "keys", "Attachments", "Office"];

    /// <summary>
    /// Restores a backup into an existing system (the system must be closed). The backup is verified first and a
    /// safety backup of the current state is created. Backups/, Exports/, Logs/ and Reports/ folders are preserved.
    /// </summary>
    internal string RestoreCore(string systemId, string backupFile, string? password = null)
    {
        var info = GetCore(systemId);
        using var maintenance = SystemContext.Lease(info.StoragePath, exclusive: true);
        var verify = VerifyBackupCore(backupFile, password);
        if (!verify.Ok) throw new HudHudException(ErrorCategory.Integrity, "لا يمكن الاستعادة؛ النسخة غير سليمة:\n" + string.Join("\n", verify.Problems));
        var safety = BackupCore(systemId, "pre-restore", note: "نسخة أمان تلقائية قبل الاستعادة").Path;
        var root = info.StoragePath;
        var staging = Path.Combine(root, $"_restore_new_{Stamp()}");
        var old = Path.Combine(root, $"_restore_old_{Stamp()}");
        var arc = PlainArchive(backupFile, password);
        var moved = new List<string>();
        try
        {
            using (var zip = ZipFile.OpenRead(arc.Path)) ArchiveTools.ExtractSafe(zip, staging);
            File.Delete(Path.Combine(staging, "backup.json"));
            ApplyPortableKey(staging, password);
            SqliteDb.ReleaseAll();
            Directory.CreateDirectory(old);
            foreach (var item in DataItems)
            {
                var src = Path.Combine(root, item);
                if (File.Exists(src)) { File.Move(src, Path.Combine(old, item)); moved.Add(item); }
                else if (Directory.Exists(src)) { Directory.Move(src, Path.Combine(old, item)); moved.Add(item); }
            }
            foreach (var item in DataItems) if (!moved.Contains(item)) moved.Add(item);
            foreach (var entry in Directory.EnumerateFileSystemEntries(staging))
            {
                var name = Path.GetFileName(entry);
                var dst = Path.Combine(root, name);
                if (File.Exists(entry)) File.Move(entry, dst, true); else Directory.Move(entry, dst);
            }
            Directory.CreateDirectory(Path.Combine(root, "Attachments"));
            using (var ctx = SystemContext.OpenForRestore(info, _protector))
            {
                ctx.WriteManifest();
                info.DesignVersion = ctx.DesignVersion;
                new AuditService(ctx).Write(null, "استعادة نسخة احتياطية", newValues: new { File = Path.GetFileName(backupFile), verify.Manifest!.CreatedAt, Safety = safety }, source: "مدير الأنظمة");
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "فشل الاستعادة؛ جارٍ التراجع");
            SqliteDb.ReleaseAll();
            foreach (var item in DataItems)
            {
                var cur = Path.Combine(root, item);
                if (!moved.Contains(item)) continue;
                if (File.Exists(cur)) File.Delete(cur); else if (Directory.Exists(cur)) Directory.Delete(cur, true);
                var bak = Path.Combine(old, item);
                if (File.Exists(bak)) File.Move(bak, cur); else if (Directory.Exists(bak)) Directory.Move(bak, cur);
            }
            throw new HudHudException(ErrorCategory.Integrity, $"فشلت الاستعادة وتمت إعادة النظام إلى حالته السابقة. نسخة الأمان: {safety}", ex);
        }
        finally
        {
            if (arc.Temp && File.Exists(arc.Path)) File.Delete(arc.Path);
            ArchiveTools.DeleteDirectoryRobust(staging);
        }
        ArchiveTools.DeleteDirectoryRobust(old);
        info.ModifiedAt = DateTime.UtcNow; Upsert(info);
        LogEvent("Warning", "استعادة", $"تمت استعادة النظام «{info.Name}» من {Path.GetFileName(backupFile)}", systemId);
        return safety;
    }

    private void ApplyPortableKey(string folder, string? password)
    {
        var pw = Path.Combine(folder, "keys", "system.key.pw");
        if (!File.Exists(pw)) return;
        if (password is not null)
        {
            var raw = Aead.DecryptWithPassword(password, Convert.FromBase64String(File.ReadAllText(pw)));
            var keyFile = Path.Combine(folder, "keys", "system.key");
            if (File.Exists(keyFile)) File.Delete(keyFile);
            new SystemKeyRing(_protector, keyFile).ImportKey(raw);
        }
        File.Delete(pw);
    }

    /// <summary>Restores a backup as a brand-new independent system (new SystemID).</summary>
    internal SystemInfo RestoreAsNewCore(string backupFile, string newName, string? password = null)
    {
        EnsureUniqueName(newName);
        var verify = VerifyBackupCore(backupFile, password);
        if (!verify.Ok) throw new HudHudException(ErrorCategory.Integrity, "النسخة غير سليمة:\n" + string.Join("\n", verify.Problems));
        return ExtractAsNewSystem(backupFile, password, newName, "backup.json", null);
    }

    private SystemInfo ExtractAsNewSystem(string file, string? password, string newName, string manifestEntry, SystemInfo? template)
    {
        var info = new SystemInfo { Name = newName.Trim(), AppVersion = AppVersion, Color = template?.Color ?? "#C9A227", Description = template?.Description, Icon = template?.Icon, TemplateId = template?.TemplateId };
        info.StoragePath = Paths.SystemFolder(info.SystemId);
        var arc = PlainArchive(file, password);
        try
        {
            using (var zip = ZipFile.OpenRead(arc.Path)) ArchiveTools.ExtractSafe(zip, info.StoragePath);
            File.Delete(Path.Combine(info.StoragePath, manifestEntry));
            ApplyPortableKey(info.StoragePath, password);
            if (template is null && File.Exists(Path.Combine(info.StoragePath, "System.json")))
            {
                var old = Json.Deserialize<SystemManifest>(File.ReadAllText(Path.Combine(info.StoragePath, "System.json"))).Info;
                info.Color = old.Color; info.Description = old.Description; info.Icon = old.Icon; info.TemplateId = old.TemplateId;
            }
            info.HasLogo = File.Exists(Path.Combine(info.StoragePath, "logo.png"));
            new SystemPaths(info.StoragePath).EnsureCreated();
            using var ctx = SystemContext.Open(info, _protector);
            info.DesignVersion = ctx.DesignVersion;
            ctx.WriteManifest();
            new AuditService(ctx).Write(null, "استيراد/استعادة كنظام جديد", newValues: new { Source = Path.GetFileName(file), info.Name }, source: "مدير الأنظمة");
        }
        catch
        {
            SqliteDb.ReleaseAll();
            ArchiveTools.DeleteDirectoryRobust(info.StoragePath);
            throw;
        }
        finally { if (arc.Temp && File.Exists(arc.Path)) File.Delete(arc.Path); }
        Upsert(info);
        LogEvent("Info", "استيراد", $"تم إنشاء النظام «{info.Name}» من {Path.GetFileName(file)}", info.SystemId);
        return info;
    }

    // ------------------------------------------------------------------ packages (transfer between devices)

    /// <summary>
    /// Exports a system package (.hh360). With data: database snapshot + attachments (+ the encryption key protected by
    /// <paramref name="password"/>, required to read Secret fields on another device). Without data: design + roles only.
    /// </summary>
    internal string ExportPackageCore(string systemId, string destination, bool includeData, string? password = null)
    {
        var info = GetCore(systemId);
        var p = new SystemPaths(info.StoragePath);
        if (password is not null && password.Length < 6) throw new HudHudException(ErrorCategory.Validation, "كلمة مرور الحزمة يجب ألا تقل عن 6 أحرف.");
        var manifest = new PackageManifest { IncludesData = includeData, Info = Json.DeepClone(info), CreatedAt = Now(), AppVersion = AppVersion, DatabaseVersion = SystemDbInitializer.CurrentVersion, DesignVersion = info.DesignVersion };
        manifest.Info.StoragePath = ""; manifest.Info.IsFavorite = false; manifest.Info.LastOpenedAt = null; manifest.Info.LastBackupAt = null;
        Directory.CreateDirectory(Paths.Temp);
        var tmpDb = Path.Combine(Paths.Temp, $"pkg_{Stamp()}_{Guid.NewGuid():N}.db");
        var tmpZip = Path.Combine(Paths.Temp, $"pkg_{Stamp()}_{Guid.NewGuid():N}.zip");
        try
        {
            using (var fs = File.Create(tmpZip))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                if (File.Exists(p.Logo)) manifest.Files.Add(ArchiveTools.AddFile(zip, p.Logo, "logo.png"));
                if (includeData)
                {
                    new SqliteDb(p.Database).BackupTo(tmpDb);
                    manifest.Files.Add(ArchiveTools.AddFile(zip, tmpDb, "System.db"));
                    if (File.Exists(p.Manifest)) manifest.Files.Add(ArchiveTools.AddFile(zip, p.Manifest, "System.json"));
                    manifest.Files.AddRange(ArchiveTools.AddDirectory(zip, p.Attachments, "Attachments"));
                    manifest.Files.AddRange(ArchiveTools.AddDirectory(zip, p.Office, "Office"));
                    if (password is not null)
                    {
                        var raw = new SystemKeyRing(_protector, p.KeyFile).GetOrCreateKey();
                        ArchiveTools.AddText(zip, "keys/system.key.pw", Convert.ToBase64String(Aead.EncryptWithPassword(password, raw)));
                        manifest.PortableKeyIncluded = true;
                    }
                }
                else
                {
                    using var ctx = SystemContext.Open(info, _protector);
                    var roles = new Security.UserService(ctx, new AuditService(ctx)).Roles().Where(r => !r.BuiltIn)
                        .Select(r => new RoleTemplate { Name = r.Name, Description = r.Description, System = r.Permissions.System,
                            TablesByName = r.Permissions.Tables.Where(kv => ctx.Design.Table(kv.Key) is not null).ToDictionary(kv => ctx.Design.Table(kv.Key)!.Name, kv => kv.Value.Permissions),
                            Actions = new(r.Permissions.Actions) }).ToList();
                    ArchiveTools.AddText(zip, "design.json", Json.Serialize(new CustomTemplatePayload { Design = ctx.Design, Roles = roles, Color = info.Color, Icon = info.Icon ?? "▦" }));
                }
                ArchiveTools.AddText(zip, "package.json", Json.Serialize(manifest));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            File.Move(tmpZip, destination, true);
        }
        finally
        {
            SqliteDb.ReleaseAll();
            if (File.Exists(tmpDb)) File.Delete(tmpDb);
            if (File.Exists(tmpZip)) File.Delete(tmpZip);
        }
        LogEvent("Info", "تصدير", $"تم تصدير حزمة النظام «{info.Name}» ({(includeData ? "مع البيانات" : "التصميم فقط")})", systemId);
        return destination;
    }

    internal PackageManifest InspectPackageCore(string file)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            var json = ArchiveTools.ReadText(zip, "package.json") ?? throw new HudHudException(ErrorCategory.Validation, $"الملف ليس حزمة نظام {Brand.Name}.");
            var m = Json.Deserialize<PackageManifest>(json);
            if (m.Format != PackageManifest.FormatName) throw new HudHudException(ErrorCategory.Validation, "صيغة الحزمة غير معروفة.");
            if (m.DatabaseVersion > SystemDbInitializer.CurrentVersion) throw new HudHudException(ErrorCategory.Validation, $"الحزمة أُنشئت بإصدار أحدث من {Brand.Name}.");
            var problems = ArchiveTools.VerifyEntries(zip, m.Files);
            if (!m.IncludesData && zip.GetEntry("design.json") is null) problems.Add("ملف التصميم مفقود.");
            if (problems.Count > 0) throw new HudHudException(ErrorCategory.Integrity, "الحزمة تالفة:\n" + string.Join("\n", problems));
            return m;
        }
        catch (InvalidDataException ex) { throw new HudHudException(ErrorCategory.Validation, "الملف تالف أو ليس حزمة صالحة.", ex); }
    }

    /// <summary>Imports a package as a new system (platform administrators sign in to it with their platform account).</summary>
    internal SystemInfo ImportPackageCore(string file, string? newName = null, string? password = null, string? adminUser = null, string? adminPassword = null)
    {
        var m = InspectPackageCore(file);
        var name = string.IsNullOrWhiteSpace(newName) ? m.Info.Name : newName.Trim();
        if (SystemsCore().Any(s => string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase))) name = UniqueName(name);
        EnsureUniqueName(name);
        if (m.IncludesData)
        {
            if (m.PortableKeyIncluded && string.IsNullOrEmpty(password)) throw new HudHudException(ErrorCategory.Validation, "الحزمة تحتوي مفتاح تشفير محمياً بكلمة مرور؛ أدخل كلمة المرور.");
            try { return ExtractAsNewSystem(file, password, name, "package.json", m.Info); }
            catch (global::System.Security.Cryptography.CryptographicException ex) { throw new HudHudException(ErrorCategory.Validation, "كلمة مرور الحزمة غير صحيحة.", ex); }
        }
        CustomTemplatePayload payload;
        using (var zip = ZipFile.OpenRead(file)) payload = Json.Deserialize<CustomTemplatePayload>(ArchiveTools.ReadText(zip, "design.json")!);
        var issues = Data.Schema.DesignValidator.Validate(payload.Design);
        if (issues.Count > 0) throw new HudHudException(ErrorCategory.Validation, "التصميم داخل الحزمة غير صالح:\n" + string.Join("\n", issues));
        var tplId = SaveTemplateInternal($"حزمة: {m.Info.Name}", m.Info.Description, "مستوردة", payload, temporary: true);
        try
        {
            return CreateSystemCore(new NewSystemRequest { Name = name, Description = m.Info.Description, Color = m.Info.Color, Icon = m.Info.Icon, TemplateId = "custom:" + tplId, AdminUserName = adminUser ?? "admin", AdminPassword = adminPassword ?? "" });
        }
        finally { DeleteTemplateCore(tplId); }
    }

    private string UniqueName(string name)
    {
        for (var i = 2; ; i++) { var n = $"{name} ({i})"; if (SystemsCore().All(s => s.Name != n)) return n; }
    }

    // ------------------------------------------------------------------ custom templates

    internal string SaveSystemAsTemplateCore(SystemServices sys, UserSession s, string name, string? description, string category = "قوالبي")
    {
        s.Demand(SystemPermission.Design);
        var roles = sys.Users.Roles().Where(r => !r.BuiltIn).Select(r => new RoleTemplate { Name = r.Name, Description = r.Description, System = r.Permissions.System,
            TablesByName = r.Permissions.Tables.Where(kv => sys.Context.Design.Table(kv.Key) is not null).ToDictionary(kv => sys.Context.Design.Table(kv.Key)!.Name, kv => kv.Value.Permissions),
            Actions = new(r.Permissions.Actions) }).ToList();
        return SaveTemplateInternal(name, description, category, new CustomTemplatePayload { Design = sys.Context.CloneDesign(), Roles = roles, Color = sys.Context.Info.Color, Icon = sys.Context.Info.Icon ?? "▦" }, false);
    }

    private string SaveTemplateInternal(string name, string? description, string category, CustomTemplatePayload payload, bool temporary)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new HudHudException(ErrorCategory.Validation, "اسم القالب مطلوب.");
        var e = new TemplateEntry { Id = Domain.Ids.New(), Name = name.Trim(), Description = description, Category = temporary ? "_temp" : category, Json = Json.Serialize(payload, false), BuiltIn = false, CreatedAt = DateTime.Now };
        using var db = Db();
        db.Templates.Add(e); db.SaveChanges();
        return e.Id;
    }

    internal List<TemplateEntry> CustomTemplatesCore()
    {
        using var db = Db();
        return db.Templates.AsNoTracking().Where(t => t.Category != "_temp").OrderBy(t => t.Name).ToList();
    }

    private HashSet<string> HiddenTemplateIds()
    {
        using var db = Db();
        return db.HiddenTemplates.AsNoTracking().Select(x => x.TemplateId).ToHashSet();
    }

    internal List<string> HiddenTemplatesCore()
    {
        using var db = Db();
        return db.HiddenTemplates.AsNoTracking().OrderBy(x => x.TemplateId).Select(x => x.TemplateId).ToList();
    }

    /// <summary>Deletes a template for good. A custom template (a platform database row) is removed outright.
    /// A built-in catalog template or a plugin template ships inside the installed files and must never be
    /// modified there, so a tombstone row is recorded instead: the template disappears from every listing and
    /// can no longer be resolved - across restarts and updates - until an administrator restores it.
    /// Systems already created from the template are never touched.</summary>
    internal void DeleteTemplateCore(string id)
    {
        var key = id.StartsWith("custom:") ? id[7..] : id;
        using (var db = Db())
        {
            var e = db.Templates.Find(key);
            if (e is not null) { db.Templates.Remove(e); db.SaveChanges(); LogEvent("Info", "حذف", $"تم حذف القالب «{e.Name}»", null); return; }
        }
        if (TemplateCatalog.Find(key) is not null || id.StartsWith("plugin:"))
        {
            using var db = Db();
            if (db.HiddenTemplates.Find(key) is null)
            {
                db.HiddenTemplates.Add(new HiddenTemplateEntry { TemplateId = key, HiddenAt = DateTime.Now });
                db.SaveChanges();
            }
            LogEvent("Info", "حذف", $"تم حذف قالب النظام «{key}» نهائياً (يبقى مخفياً حتى تتم استعادته)", null);
        }
    }

    /// <summary>Brings back a built-in or plugin template that was permanently deleted (removes its tombstone).</summary>
    internal void RestoreBuiltInTemplateCore(string id)
    {
        var key = id.StartsWith("custom:") ? id[7..] : id;
        using var db = Db();
        var e = db.HiddenTemplates.Find(key);
        if (e is not null) { db.HiddenTemplates.Remove(e); db.SaveChanges(); }
    }

    /// <summary>Renames a template. A custom template is renamed in place. Renaming a built-in template
    /// materializes an editable custom copy under the new name (the shipped definition is never modified) and
    /// returns the copy's id; plugin templates refuse renaming with guidance to copy first.</summary>
    internal string RenameTemplateCore(string id, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) throw new HudHudException(ErrorCategory.Validation, "اسم القالب مطلوب.");
        var key = id.StartsWith("custom:") ? id[7..] : id;
        using (var db = Db())
        {
            var tracked = db.Templates.Find(key);
            if (tracked is not null && tracked.Category != "_temp")
            {
                tracked.Name = newName.Trim();
                db.SaveChanges();
                return key;
            }
        }
        if (id.StartsWith("plugin:"))
            throw new HudHudException(ErrorCategory.Validation, "قوالب الإضافات لا يمكن إعادة تسميتها مباشرة؛ انسخ القالب أولاً ثم أعد تسمية النسخة.");
        if (TemplateCatalog.Find(key) is null) throw new HudHudException(ErrorCategory.NotFound, "القالب غير موجود.");
        return DuplicateTemplateCore(key, newName.Trim());
    }

    /// <summary>Copies any template (custom, built-in or plugin) into a new editable custom template and returns
    /// its id. The copy is fully independent: editing either template later never affects the other, nor any system.</summary>
    internal string DuplicateTemplateCore(string id, string? newName = null)
    {
        var key = id.StartsWith("custom:") ? id[7..] : id;
        string sourceName, sourceDescription, category;
        CustomTemplatePayload payload;
        using (var db = Db())
        {
            var e = db.Templates.AsNoTracking().FirstOrDefault(x => x.Id == key && x.Category != "_temp");
            if (e is not null)
            {
                payload = Json.Deserialize<CustomTemplatePayload>(e.Json);
                sourceName = e.Name; sourceDescription = e.Description ?? ""; category = e.Category;
            }
            else if (id.StartsWith("plugin:"))
            {
                var (p, roles) = DesignForTemplateCore(id);
                var meta = PluginTemplatesCore().FirstOrDefault(t => t.Id == id);
                payload = new CustomTemplatePayload { Design = p, Roles = roles };
                sourceName = meta.Name ?? "قالب إضافة";
                sourceDescription = meta.Description ?? "";
                category = string.IsNullOrWhiteSpace(meta.Category) ? "قوالبي" : meta.Category;
            }
            else
            {
                var tpl = TemplateCatalog.Find(key) ?? throw new HudHudException(ErrorCategory.NotFound, "القالب غير موجود.");
                var (d, r) = DesignForTemplateCore(key);
                payload = new CustomTemplatePayload { Design = d, Roles = r, Color = tpl.Color, Icon = tpl.Icon ?? "▦" };
                sourceName = tpl.Name; sourceDescription = tpl.Description;
                category = string.IsNullOrWhiteSpace(tpl.Category) ? "قوالبي" : tpl.Category;
            }
        }
        var name = UniqueTemplateName(string.IsNullOrWhiteSpace(newName) ? $"{sourceName} (نسخة)" : newName.Trim());
        return SaveTemplateInternal(name, sourceDescription, category, payload, false);
    }

    private string UniqueTemplateName(string name)
    {
        using var db = Db();
        var names = db.Templates.AsNoTracking().Where(t => t.Category != "_temp").Select(t => t.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var candidate = name;
        for (var i = 2; names.Contains(candidate); i++) candidate = $"{name} ({i})";
        return candidate;
    }

    /// <summary>Exports any template (custom, built-in or plugin) as a design-only package (.hh360) that can be
    /// imported as a template on another device. No system data is ever included.</summary>
    internal string ExportTemplateCore(string templateId, string destination)
    {
        var (design, roles) = DesignForTemplateCore(templateId);
        var key = templateId.StartsWith("custom:") ? templateId[7..] : templateId;
        var tName = "قالب هدهد"; var tDesc = ""; var tColor = "#C9A227"; var tIcon = "▦";
        using (var db = Db())
        {
            var e = db.Templates.AsNoTracking().FirstOrDefault(x => x.Id == key);
            if (e is not null)
            {
                tName = e.Name; tDesc = e.Description ?? "";
                var p = Json.Deserialize<CustomTemplatePayload>(e.Json); tColor = p.Color; tIcon = p.Icon;
            }
        }
        if (TemplateCatalog.Find(key) is { } tpl) { tName = tpl.Name; tDesc = tpl.Description; tColor = tpl.Color; tIcon = tpl.Icon ?? "▦"; }
        else if (templateId.StartsWith("plugin:") && PluginTemplatesCore().FirstOrDefault(t => t.Id == templateId) is { } meta && meta.Name is not null)
        { tName = meta.Name; tDesc = meta.Description ?? ""; }
        var info = new SystemInfo { Name = tName, Description = string.IsNullOrWhiteSpace(tDesc) ? null : tDesc, Color = tColor, Icon = tIcon, TemplateId = templateId };
        var manifest = new PackageManifest { IncludesData = false, Info = Json.DeepClone(info), CreatedAt = Now(), AppVersion = AppVersion, DatabaseVersion = SystemDbInitializer.CurrentVersion, DesignVersion = 0 };
        Directory.CreateDirectory(Paths.Temp);
        var tmpZip = Path.Combine(Paths.Temp, $"tpl_{Stamp()}_{Guid.NewGuid():N}.zip");
        try
        {
            using (var fs = File.Create(tmpZip))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                ArchiveTools.AddText(zip, "design.json", Json.Serialize(new CustomTemplatePayload { Design = design, Roles = roles, Color = tColor, Icon = tIcon }, false));
                ArchiveTools.AddText(zip, "package.json", Json.Serialize(manifest));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            File.Move(tmpZip, destination, true);
        }
        finally
        {
            SqliteDb.ReleaseAll();
            if (File.Exists(tmpZip)) File.Delete(tmpZip);
        }
        LogEvent("Info", "تصدير", $"تم تصدير القالب «{tName}»", null);
        return destination;
    }

    /// <summary>Imports a design-only package (.hh360) as a custom template and returns the new template id.
    /// Packages that include system data are refused here - they must be imported as systems.</summary>
    internal string ImportTemplateCore(string file)
    {
        var m = InspectPackageCore(file);
        if (m.IncludesData) throw new HudHudException(ErrorCategory.Validation, "هذه الحزمة تحتوي بيانات نظام كاملة وليست قالب تصميم؛ استوردها من زر استيراد النظام.");
        CustomTemplatePayload payload;
        using (var zip = ZipFile.OpenRead(file)) payload = Json.Deserialize<CustomTemplatePayload>(ArchiveTools.ReadText(zip, "design.json")!);
        var issues = Data.Schema.DesignValidator.Validate(payload.Design);
        if (issues.Count > 0) throw new HudHudException(ErrorCategory.Validation, "التصميم داخل الحزمة غير صالح:\n" + string.Join("\n", issues));
        var name = UniqueTemplateName(string.IsNullOrWhiteSpace(m.Info.Name) ? "قالب مستورد" : m.Info.Name.Trim());
        var id = SaveTemplateInternal(name, m.Info.Description, "مستوردة", payload, false);
        LogEvent("Info", "استيراد", $"تم استيراد القالب «{name}»", null);
        return id;
    }

    // ------------------------------------------------------------------ personal block library

    internal IEnumerable<BlockDefinition> LibraryBlocksCore()
    {
        using var db = Db();
        var personal = db.BlockLibrary.AsNoTracking().ToList().Select(e => Json.Deserialize<BlockDefinition>(e.Json));
        var fromPlugins = PluginsCore().Where(p => p.Enabled).SelectMany(p => Json.Deserialize<PluginManifest>(p.ManifestJson).Blocks);
        return personal.Concat(fromPlugins).ToList();
    }

    internal void SaveBlockCore(BlockDefinition def)
    {
        if (!def.BlockId.StartsWith("custom.")) throw new HudHudException(ErrorCategory.Validation, "يمكن حفظ الكتل المركبة فقط في المكتبة الشخصية.");
        using var db = Db();
        var e = db.BlockLibrary.Find(def.BlockId);
        if (e is null) db.BlockLibrary.Add(new BlockLibraryEntry { Id = def.BlockId, Name = def.Name, Category = def.Category.ToString(), Json = Json.Serialize(def, false), CreatedAt = DateTime.Now });
        else { e.Name = def.Name; e.Category = def.Category.ToString(); e.Json = Json.Serialize(def, false); }
        db.SaveChanges();
    }

    internal void DeleteBlockCore(string blockId)
    {
        using var db = Db();
        var dependents = db.BlockLibrary.AsNoTracking().ToList().Where(e => e.Id != blockId && Json.Deserialize<BlockDefinition>(e.Json).Dependencies.Contains(blockId)).Select(e => e.Name).ToList();
        if (dependents.Count > 0) throw new HudHudException(ErrorCategory.Conflict, $"لا يمكن حذف الكتلة؛ تعتمد عليها: {string.Join("، ", dependents)}");
        var x = db.BlockLibrary.Find(blockId);
        if (x is not null) { db.BlockLibrary.Remove(x); db.SaveChanges(); }
    }

    internal BlockDefinition ImportBlockFileCore(string path)
    {
        var def = BlockEngine.ImportBlock(File.ReadAllText(path), LibraryBlocksCore());
        SaveBlockCore(def);
        return def;
    }

    internal void ExportBlockFileCore(string blockId, string path)
    {
        var def = LibraryBlocksCore().FirstOrDefault(b => b.BlockId == blockId) ?? throw new HudHudException(ErrorCategory.NotFound, "الكتلة غير موجودة.");
        File.WriteAllText(path, BlockEngine.ExportBlock(def));
    }

    // ------------------------------------------------------------------ plugins (declarative + isolated code)

    internal List<PluginEntry> PluginsCore()
    {
        using var db = Db();
        return db.Plugins.AsNoTracking().OrderBy(p => p.Name).ToList();
    }

    internal PluginEntry InstallPluginCore(string manifestPath)
    {
        PluginManifest m;
        try { m = Json.Deserialize<PluginManifest>(File.ReadAllText(manifestPath)); }
        catch (global::System.Text.Json.JsonException ex) { throw new HudHudException(ErrorCategory.Validation, "ملف الإضافة غير صالح.", ex); }
        if (string.IsNullOrWhiteSpace(m.Id) || !Identifiers.IsValid(m.Id.Replace(".", "_").Replace("-", "_"))) throw new HudHudException(ErrorCategory.Validation, "معرّف الإضافة غير صالح.");
        if (string.IsNullOrWhiteSpace(m.Name)) throw new HudHudException(ErrorCategory.Validation, "اسم الإضافة مطلوب.");
        if (Version.TryParse(m.MinAppVersion, out var min) && min > Version.Parse(AppVersion)) throw new HudHudException(ErrorCategory.Validation, $"الإضافة تتطلب إصدار هدهد {m.MinAppVersion} أو أحدث.");
        foreach (var b in m.Blocks)
        {
            if (!b.BlockId.StartsWith("custom.")) b.BlockId = "custom." + m.Id + "." + b.BlockId;
            if (b.Inner is null) throw new HudHudException(ErrorCategory.Validation, $"الكتلة «{b.Name}» في الإضافة ليست كتلة مركبة؛ الإضافات لا يمكنها تعريف كتل برمجية.");
        }
        foreach (var t in m.Templates)
        {
            var issues = Data.Schema.DesignValidator.Validate(t.Payload.Design);
            if (issues.Count > 0) throw new HudHudException(ErrorCategory.Validation, $"القالب «{t.Name}» غير صالح: {string.Join("؛ ", issues)}");
        }
        string? sha = null;
        if (m.Code is { } code)
        {
            var srcDir = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
            var asmName = Path.GetFileName(code.Assembly ?? "");
            if (string.IsNullOrWhiteSpace(asmName) || !asmName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || asmName != code.Assembly)
                throw new HudHudException(ErrorCategory.Validation, "ملف كود الإضافة يجب أن يكون اسم ملف dll داخل مجلد البيان نفسه.");
            if (!File.Exists(Path.Combine(srcDir, asmName))) throw new HudHudException(ErrorCategory.Validation, $"ملف كود الإضافة «{asmName}» غير موجود بجوار البيان.");
            // copy the plugin folder (dlls + deps) into the data root; the original location is never executed from
            var dest = PluginFolder(m.Id);
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            Directory.CreateDirectory(dest);
            foreach (var f in Directory.EnumerateFiles(srcDir).Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)))
            {
                if (Path.GetFileName(f).StartsWith("HudHud360.", StringComparison.OrdinalIgnoreCase)) continue; // never shadow platform assemblies
                File.Copy(f, Path.Combine(dest, Path.GetFileName(f)));
            }
            sha = global::HudHud360.Engines.Plugins.PluginRuntime.Sha256(Path.Combine(dest, asmName));
        }
        using var db = Db();
        var e = db.Plugins.Find(m.Id);
        if (e is null) { e = new PluginEntry { Id = m.Id }; db.Plugins.Add(e); }
        var codeChanged = e.CodeSha256 != sha;
        e.Name = m.Name; e.Version = m.Version; e.Enabled = true; e.ManifestJson = Json.Serialize(m, false); e.InstalledAt = DateTime.Now;
        e.CodeSha256 = sha;
        // new or changed code is always blocked until the administrator explicitly allows it again
        if (sha is null || codeChanged) e.CodeTrust = Data.Platform.PluginTrust.Blocked;
        e.SignatureStatus = sha is null ? "غير موقّعة — إضافة وصفية (قوالب/كتل/سمات) دون تحميل أي كود"
            : $"غير موقّعة — تحتوي كوداً يعمل فقط في عملية معزولة بعد موافقة المسؤول • SHA-256 {sha[..16]}…";
        db.SaveChanges();
        LogEvent("Info", "إضافات", $"تم تثبيت الإضافة «{m.Name}» {m.Version}", null);
        return e;
    }

    private void StopHosts(string id)
    {
        _pluginRuntime?.Stop(id);
        foreach(var child in _children.Keys) (child.PluginInvoker as Plugins.PluginRuntime)?.Stop(id);
    }
    internal void SetPluginEnabledCore(string id, bool enabled)
    {
        using var db = Db();
        var e = db.Plugins.Find(id) ?? throw new HudHudException(ErrorCategory.NotFound, "الإضافة غير موجودة.");
        e.Enabled = enabled; db.SaveChanges();
        if(!enabled)StopHosts(id);
    }

    /// <summary>Allows or blocks running a plugin's code in the isolated host. Requires an explicit decision; audited in platform events.</summary>
    internal void SetPluginCodeTrustCore(string id, bool allowIsolated)
    {
        using var db = Db();
        var e = db.Plugins.Find(id) ?? throw new HudHudException(ErrorCategory.NotFound, "الإضافة غير موجودة.");
        if (allowIsolated && e.CodeSha256 is null) throw new HudHudException(ErrorCategory.Validation, "هذه الإضافة وصفية ولا تحتوي على كود.");
        e.CodeTrust = allowIsolated ? Data.Platform.PluginTrust.Isolated : Data.Platform.PluginTrust.Blocked;
        db.SaveChanges();
        if(!allowIsolated)StopHosts(id);
        LogEvent("Warning", "إضافات", allowIsolated ? $"تم السماح بتشغيل كود الإضافة «{e.Name}» في عملية معزولة" : $"تم حظر كود الإضافة «{e.Name}»", null);
    }

    public string PluginFolder(string id) => Path.Combine(Paths.Root, "Plugins", id);

    public string? PluginAssemblyPath(PluginEntry e)
    {
        var code = Json.Deserialize<PluginManifest>(e.ManifestJson).Code;
        return code is null ? null : Path.Combine(PluginFolder(e.Id), Path.GetFileName(code.Assembly));
    }

    internal void RemovePluginCore(string id)
    {
        using var db = Db();
        var e = db.Plugins.Find(id);
        if (e is null) return;
        db.Plugins.Remove(e); db.SaveChanges();
        StopHosts(id);
        var folder = PluginFolder(id);
        if (Directory.Exists(folder))
        {
            try { Directory.Delete(folder, true); }
            catch (IOException ex) { _log.LogWarning(ex, "تعذر حذف مجلد الإضافة {Folder}", folder); }
            catch (UnauthorizedAccessException ex) { _log.LogWarning(ex, "تعذر حذف مجلد الإضافة {Folder}", folder); }
        }
        LogEvent("Info", "إضافات", $"تمت إزالة الإضافة «{e.Name}»", null);
    }

    internal IEnumerable<(string Id, string Name, string? Description, string Category)> PluginTemplatesCore() =>
        PluginsCore().Where(p => p.Enabled).SelectMany(p => Json.Deserialize<PluginManifest>(p.ManifestJson).Templates.Select(t => ($"plugin:{p.Id}:{t.Id}", t.Name, t.Description, t.Category)));

    internal IEnumerable<Domain.Ui.ThemeDef> PluginThemesCore() =>
        PluginsCore().Where(p => p.Enabled).SelectMany(p => Json.Deserialize<PluginManifest>(p.ManifestJson).Themes);

    // ------------------------------------------------------------------ settings, events, notifications

    public string? GetSetting(string key)
    {
        using var db = Db();
        return db.Settings.AsNoTracking().FirstOrDefault(s => s.Key == key)?.Value;
    }

    internal void SetSettingCore(string key, string? value)
    {
        using var db = Db();
        var e = db.Settings.Find(key);
        if (e is null) db.Settings.Add(new PlatformSetting { Key = key, Value = value }); else e.Value = value;
        db.SaveChanges();
    }

    public void LogEvent(string level, string category, string message, string? systemId)
    {
        try
        {
            using var db = Db();
            db.Events.Add(new PlatformEvent { At = DateTime.Now, Level = level, Category = category, Message = message, SystemId = systemId });
            db.SaveChanges();
        }
        catch (Exception ex) when (ex is DbUpdateException or Microsoft.Data.Sqlite.SqliteException)
        {
            _log.LogError(ex, "تعذر تسجيل حدث المنصة: {Message}", message);
        }
        _log.Log(level == "Error" ? LogLevel.Error : level == "Warning" ? LogLevel.Warning : LogLevel.Information, "[{Category}] {Message}", category, message);
    }

    internal List<PlatformEvent> EventsCore(int limit = 500)
    {
        using var db = Db();
        return db.Events.AsNoTracking().OrderByDescending(e => e.Id).Take(limit).ToList();
    }

    public void Notify(string category, string title, string? body = null, bool important = false, string? systemId = null)
    {
        using var db = Db();
        db.Notifications.Add(new PlatformNotification { At = DateTime.Now, Category = category, Title = title, Body = body, Important = important, SystemId = systemId });
        db.SaveChanges();
    }

    internal List<PlatformNotification> PlatformNotificationsCore(bool includeArchived = false)
    {
        using var db = Db();
        return db.Notifications.AsNoTracking().Where(n => includeArchived || !n.Archived).OrderByDescending(n => n.Id).Take(500).ToList();
    }

    internal void MarkPlatformNotificationCore(long id, bool read, bool archive = false)
    {
        using var db = Db();
        var n = db.Notifications.Find(id);
        if (n is null) return;
        n.IsRead = read; if (archive) n.Archived = true;
        db.SaveChanges();
    }

    /// <summary>Runs automatic backups that are due according to each system's settings. Called by the Manager timer.</summary>
    internal List<string> RunDueAutoBackupsCore()
    {
        var done = new List<string>();
        foreach (var s in SystemsCore())
        {
            var p = new SystemPaths(s.StoragePath);
            if (!File.Exists(p.Manifest)) continue;
            SystemManifest m;
            try { m = Json.Deserialize<SystemManifest>(File.ReadAllText(p.Manifest)); }
            catch (HudHudException ex) { _log.LogWarning(ex, "تعذر قراءة بيان النظام {Id}", s.SystemId); continue; }
            var hours = m.Design.Settings.AutoBackupHours;
            if (hours <= 0) continue;
            var last = BackupsCore(s.SystemId).FirstOrDefault(b => b.Kind == "auto")?.CreatedAt;
            if (last is not null && (DateTime.Now - last.Value).TotalHours < hours) continue;
            try
            {
                BackupCore(s.SystemId, "auto", destinationFolder: m.Design.Settings.BackupFolder, retention: m.Design.Settings.BackupRetention);
                done.Add(s.Name);
            }
            catch (HudHudException ex)
            {
                LogEvent("Error", "نسخ تلقائي", $"فشل النسخ التلقائي للنظام «{s.Name}»: {ex.Message}", s.SystemId);
                Notify("نسخ احتياطي", "فشل النسخ الاحتياطي التلقائي", $"{s.Name}: {ex.Message}", true, s.SystemId);
            }
        }
        return done;
    }
}
