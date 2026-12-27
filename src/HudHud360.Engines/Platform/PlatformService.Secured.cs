using HudHud360.Data.Platform;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Security;
using HudHud360.Security;
using HudHud360.Engines.Actions;

namespace HudHud360.Engines.Platform;

/// <summary>
/// The public, authorized surface of the platform. Every method takes the caller's <see cref="PlatformSession"/> and is checked here,
/// in the service layer (hiding a button is never the protection):
/// <list type="bullet">
/// <item>building and platform resources (create/copy/import/export/delete systems, templates, blocks, plugins, settings, events, backups) → platform administrators only;</item>
/// <item>opening/listing systems → administrators, or accounts with an explicit, currently valid assignment;</item>
/// <item>backing up one system → administrators, or a user whose roles in that system grant Backup (system-scoped delegation).</item>
/// </list>
/// Refusals are written to the security log by <see cref="PlatformSecurityService"/>. The unauthenticated *Core methods are internal
/// (used only by these wrappers and by the local agent's automation).
/// </summary>
public sealed partial class PlatformService
{
    private PlatformSecurityService Sec => Security;

    // ------------------------------------------------------------------ systems (access-filtered)

    /// <summary>Administrators: every system. Other accounts: only systems explicitly assigned to them and currently valid.</summary>
    public List<SystemInfo> Systems(PlatformSession s, string? search = null, bool favoritesOnly = false)
    {
        var ids = Sec.AccessibleSystemIds(s);
        return SystemsCore(search, favoritesOnly).Where(x => ids is null || ids.Contains(x.SystemId)).ToList();
    }

    public List<SystemInfo> Recent(PlatformSession s, int count = 8)
    {
        var ids = Sec.AccessibleSystemIds(s);
        if (ids is null) return RecentCore(count);
        var mine = Sec.AssignmentsOf(s, s.AccountId).Where(a => a.LastOpenedAt is not null && ids.Contains(a.SystemId))
            .OrderByDescending(a => a.LastOpenedAt).Take(count).Select(a => a.SystemId).ToList();
        var all = SystemsCore().ToDictionary(x => x.SystemId);
        return mine.Where(all.ContainsKey).Select(id => all[id]).ToList();
    }

    public SystemInfo Get(PlatformSession s, string systemId)
    {
        Sec.DemandSystemAccess(s, systemId, "عرض بيانات نظام");
        return GetCore(systemId);
    }

    public long Size(PlatformSession s, string systemId)
    {
        Sec.DemandSystemAccess(s, systemId, "عرض حجم نظام");
        return SizeCore(systemId);
    }

    /// <summary>Opens a system for the session (assignment checked). Call <see cref="PlatformSecurityService.IssueSystemSession"/> next.</summary>
    public SystemServices Open(PlatformSession s, string systemId, IExportService? exporter = null)
    {
        Sec.DemandSystemAccess(s, systemId, "فتح نظام");
        return Engine.Invoke("systems", null, () => OpenCore(systemId, exporter));
    }

    // ------------------------------------------------------------------ building systems (administrators)

    public (SystemDesign Design, List<RoleTemplate> Roles) DesignForTemplate(PlatformSession s, string? templateId)
    {
        Sec.DemandAdmin(s, "معاينة قالب");
        return DesignForTemplateCore(templateId);
    }

    public SystemInfo CreateSystem(PlatformSession s, NewSystemRequest req)
    {
        using var lease=Engine.Enter("systems");
        Sec.DemandAdmin(s, "إنشاء نظام", target: req.Name);
        var info = CreateSystemCore(req);
        Sec.Audit(s, "إنشاء نظام", info.SystemId, info.Name, details: req.TemplateId ?? "فارغ");
        return info;
    }

    public void UpdateInfo(PlatformSession s, string systemId, string name, string? description, string color, string? icon)
    {
        Sec.DemandAdmin(s, "تعديل بيانات نظام", systemId: systemId);
        UpdateInfoCore(systemId, name, description, color, icon);
        Sec.Audit(s, "تعديل بيانات نظام", systemId, name);
    }

    public void SetFavorite(PlatformSession s, string systemId, bool favorite)
    {
        Sec.DemandAdmin(s, "تمييز نظام", systemId: systemId);
        SetFavoriteCore(systemId, favorite);
    }

    public void SetLogo(PlatformSession s, string systemId, string? imagePath)
    {
        Sec.DemandAdmin(s, "تغيير شعار نظام", systemId: systemId);
        SetLogoCore(systemId, imagePath);
        Sec.Audit(s, "تغيير شعار نظام", systemId);
    }

    public SystemInfo CopySystem(PlatformSession s, string systemId, string newName)
    {
        Sec.DemandAdmin(s, "استنساخ نظام", systemId: systemId, target: newName);
        var info = CopySystemCore(systemId, newName);
        Sec.Audit(s, "استنساخ نظام", info.SystemId, newName, details: "من " + systemId);
        return info;
    }

    public string? DeleteSystem(PlatformSession s, string systemId, string typedName, bool keepSafetyBackup = true)
    {
        Sec.DemandAdmin(s, "حذف نظام", sensitive: true, systemId: systemId, target: typedName);
        var r = DeleteSystemCore(systemId, typedName, keepSafetyBackup);
        Sec.Audit(s, "حذف نظام", systemId, typedName, details: r is null ? null : "نسخة أمان: " + r);
        return r;
    }

    public IntegrityReport CheckIntegrity(PlatformSession s, string systemId)
    {
        Sec.DemandAdmin(s, "فحص سلامة نظام", systemId: systemId);
        return CheckIntegrityCore(systemId);
    }

    /// <summary>Lists retired tables/columns still holding data (read-only maintenance view).</summary>
    public List<string> RetiredItems(PlatformSession s, string systemId)
    {
        Sec.DemandAdmin(s, "عرض الجداول المتقاعدة", systemId: systemId);
        return RetiredItemsCore(systemId);
    }

    /// <summary>Drops retired tables after an automatic safety backup (destructive; re-authentication required).</summary>
    public (int Count, string SafetyBackup) PurgeRetired(PlatformSession s, string systemId)
    {
        Sec.DemandAdmin(s, "حذف الجداول المتقاعدة", sensitive: true, systemId: systemId);
        var r = PurgeRetiredCore(systemId, s.UserName);
        Sec.Audit(s, "حذف الجداول المتقاعدة", systemId, details: $"count={r.Count}; safety={r.SafetyBackup}");
        return r;
    }

    // ------------------------------------------------------------------ backup / restore / packages

    /// <summary>Administrators, or a user whose roles in this system grant Backup.</summary>
    public BackupRecord Backup(PlatformSession s, string systemId, string kind = "manual", string? password = null, string? destinationFolder = null, string? note = null, int? retention = null)
    {
        Sec.DemandSystemPermission(s, systemId, SystemPermission.Backup, "نسخ احتياطي");
        var r = BackupCore(systemId, kind, password, destinationFolder, note, retention);
        Sec.Audit(s, "نسخ احتياطي", systemId, Path.GetFileName(r.Path), details: kind);
        return r;
    }

    public List<BackupRecord> Backups(PlatformSession s, string? systemId = null)
    {
        Sec.DemandAdmin(s, "عرض النسخ الاحتياطية", systemId: systemId);
        return BackupsCore(systemId);
    }

    public BackupVerification VerifyBackup(PlatformSession s, string file, string? password = null)
    {
        Sec.DemandAdmin(s, "التحقق من نسخة احتياطية", target: Path.GetFileName(file));
        return VerifyBackupCore(file, password);
    }

    public string Restore(PlatformSession s, string systemId, string backupFile, string? password = null)
    {
        Sec.DemandAdmin(s, "استعادة نظام", sensitive: true, systemId: systemId, target: Path.GetFileName(backupFile));
        var r = RestoreCore(systemId, backupFile, password);
        Sec.Audit(s, "استعادة نظام", systemId, Path.GetFileName(backupFile), details: "نسخة أمان: " + r);
        return r;
    }

    public SystemInfo RestoreAsNew(PlatformSession s, string backupFile, string newName, string? password = null)
    {
        Sec.DemandAdmin(s, "استعادة كنظام جديد", sensitive: true, target: newName);
        var info = RestoreAsNewCore(backupFile, newName, password);
        Sec.Audit(s, "استعادة كنظام جديد", info.SystemId, newName, details: Path.GetFileName(backupFile));
        return info;
    }

    public string ExportPackage(PlatformSession s, string systemId, string destination, bool includeData, string? password = null)
    {
        Sec.DemandAdmin(s, "تصدير نظام", systemId: systemId, target: Path.GetFileName(destination));
        var r = ExportPackageCore(systemId, destination, includeData, password);
        Sec.Audit(s, "تصدير نظام", systemId, Path.GetFileName(destination), details: includeData ? "مع البيانات" : "التصميم فقط");
        return r;
    }

    public PackageManifest InspectPackage(PlatformSession s, string file)
    {
        Sec.DemandAdmin(s, "فحص حزمة نظام", target: Path.GetFileName(file));
        return InspectPackageCore(file);
    }

    public SystemInfo ImportPackage(PlatformSession s, string file, string? newName = null, string? password = null, string? adminUser = null, string? adminPassword = null)
    {
        Sec.DemandAdmin(s, "استيراد نظام", target: Path.GetFileName(file));
        var info = ImportPackageCore(file, newName, password, adminUser, adminPassword);
        Sec.Audit(s, "استيراد نظام", info.SystemId, info.Name, details: Path.GetFileName(file));
        return info;
    }

    // ------------------------------------------------------------------ templates, blocks, plugins, settings, events (administrators)

    public string SaveSystemAsTemplate(PlatformSession s, SystemServices sys, UserSession user, string name, string? description, string category = "قوالبي")
    {
        Sec.DemandAdmin(s, "حفظ نظام كقالب", systemId: sys.Context.Info.SystemId, target: name);
        var id = SaveSystemAsTemplateCore(sys, user, name, description, category);
        Sec.Audit(s, "حفظ نظام كقالب", sys.Context.Info.SystemId, name);
        return id;
    }

    public List<TemplateEntry> CustomTemplates(PlatformSession s) { Sec.DemandAdmin(s, "عرض مكتبة القوالب"); return CustomTemplatesCore(); }

    public void DeleteTemplate(PlatformSession s, string id)
    {
        Sec.DemandAdmin(s, "حذف قالب", target: id);
        DeleteTemplateCore(id);
        Sec.Audit(s, "حذف قالب", target: id);
    }

    /// <summary>Built-in/plugin template ids the administrator deleted permanently (tombstones). They stay
    /// deleted across restarts and updates until restored with <see cref="RestoreBuiltInTemplate"/>.</summary>
    public List<string> HiddenTemplates(PlatformSession s) { Sec.DemandAdmin(s, "عرض القوالب المحذوفة"); return HiddenTemplatesCore(); }

    public void RestoreBuiltInTemplate(PlatformSession s, string id)
    {
        Sec.DemandAdmin(s, "استعادة قالب أساسي", target: id);
        RestoreBuiltInTemplateCore(id);
        Sec.Audit(s, "استعادة قالب أساسي", target: id);
    }

    /// <summary>Renames a template and returns the effective template id (a renamed built-in/plugin template
    /// becomes a new editable custom template, whose id is returned).</summary>
    public string RenameTemplate(PlatformSession s, string id, string newName)
    {
        Sec.DemandAdmin(s, "إعادة تسمية قالب", target: id);
        var result = RenameTemplateCore(id, newName);
        Sec.Audit(s, "إعادة تسمية قالب", target: id, details: newName);
        return result;
    }

    /// <summary>Copies any template into a new editable custom template and returns its id.</summary>
    public string DuplicateTemplate(PlatformSession s, string id, string? newName = null)
    {
        Sec.DemandAdmin(s, "نسخ قالب", target: id);
        var result = DuplicateTemplateCore(id, newName);
        Sec.Audit(s, "نسخ قالب", target: id, details: newName ?? "(افتراضي)");
        return result;
    }

    /// <summary>Exports any template as a design-only package (.hh360) that can be imported as a template elsewhere.</summary>
    public string ExportTemplate(PlatformSession s, string id, string destination)
    {
        Sec.DemandAdmin(s, "تصدير قالب", target: id);
        var result = ExportTemplateCore(id, destination);
        Sec.Audit(s, "تصدير قالب", target: id, details: Path.GetFileName(destination));
        return result;
    }

    /// <summary>Imports a design-only package (.hh360) as a custom template and returns its id. Packages that
    /// include system data are refused — they must be imported as systems.</summary>
    public string ImportTemplate(PlatformSession s, string file)
    {
        Sec.DemandAdmin(s, "استيراد قالب", target: Path.GetFileName(file));
        var result = ImportTemplateCore(file);
        Sec.Audit(s, "استيراد قالب", target: Path.GetFileName(file));
        return result;
    }

    public IEnumerable<BlockDefinition> LibraryBlocks(PlatformSession s) { Sec.DemandAdmin(s, "عرض مكتبة الكتل"); return LibraryBlocksCore(); }

    public void SaveBlock(PlatformSession s, BlockDefinition def)
    {
        Sec.DemandAdmin(s, "حفظ كتلة في المكتبة", target: def.Name);
        SaveBlockCore(def);
        Sec.Audit(s, "حفظ كتلة في المكتبة", target: def.Name);
    }

    public void DeleteBlock(PlatformSession s, string blockId)
    {
        Sec.DemandAdmin(s, "حذف كتلة من المكتبة", target: blockId);
        DeleteBlockCore(blockId);
        Sec.Audit(s, "حذف كتلة من المكتبة", target: blockId);
    }

    public BlockDefinition ImportBlockFile(PlatformSession s, string path)
    {
        Sec.DemandAdmin(s, "استيراد كتلة", target: Path.GetFileName(path));
        var b = ImportBlockFileCore(path);
        Sec.Audit(s, "استيراد كتلة", target: b.Name);
        return b;
    }

    public void ExportBlockFile(PlatformSession s, string blockId, string path)
    {
        Sec.DemandAdmin(s, "تصدير كتلة", target: blockId);
        ExportBlockFileCore(blockId, path);
        Sec.Audit(s, "تصدير كتلة", target: blockId, details: Path.GetFileName(path));
    }

    public List<PluginEntry> Plugins(PlatformSession s) { Sec.DemandAdmin(s, "عرض الإضافات"); return PluginsCore(); }

    public PluginEntry InstallPlugin(PlatformSession s, string manifestPath)
    {
        Sec.DemandAdmin(s, "تثبيت إضافة", sensitive: true, target: Path.GetFileName(manifestPath));
        var p = InstallPluginCore(manifestPath);
        Sec.Audit(s, "تثبيت إضافة", target: p.Name, details: p.Version);
        return p;
    }

    public void SetPluginEnabled(PlatformSession s, string id, bool enabled)
    {
        Sec.DemandAdmin(s, enabled ? "تفعيل إضافة" : "تعطيل إضافة", target: id);
        SetPluginEnabledCore(id, enabled);
        Sec.Audit(s, enabled ? "تفعيل إضافة" : "تعطيل إضافة", target: id);
    }

    public void SetPluginCodeTrust(PlatformSession s, string id, bool allowIsolated)
    {
        Sec.DemandAdmin(s, "تغيير ثقة كود إضافة", sensitive: allowIsolated, target: id);
        SetPluginCodeTrustCore(id, allowIsolated);
        Sec.Audit(s, allowIsolated ? "السماح بتشغيل كود إضافة (معزول)" : "حظر كود إضافة", target: id);
    }

    public void RemovePlugin(PlatformSession s, string id)
    {
        Sec.DemandAdmin(s, "حذف إضافة", target: id);
        RemovePluginCore(id);
        Sec.Audit(s, "حذف إضافة", target: id);
    }

    public IEnumerable<(string Id, string Name, string? Description, string Category)> PluginTemplates(PlatformSession s) { Sec.DemandAdmin(s, "عرض قوالب الإضافات"); return PluginTemplatesCore(); }
    public IEnumerable<Domain.Ui.ThemeDef> PluginThemes(PlatformSession s) { Sec.DemandAdmin(s, "عرض سمات الإضافات"); return PluginThemesCore(); }

    public void SetSetting(PlatformSession s, string key, string? value)
    {
        if (key == "security_policy") throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Validation, "استخدم إعدادات مركز الأمان لتعديل سياسة الأمان.");
        Sec.DemandAdmin(s, "تعديل إعدادات المنصة", target: key);
        SetSettingCore(key, value);
        Sec.Audit(s, "تعديل إعدادات المنصة", target: key);
    }

    public List<PlatformEvent> Events(PlatformSession s, int limit = 500) { Sec.DemandAdmin(s, "عرض سجل الأحداث"); return EventsCore(limit); }

    public List<string> RunDueAutoBackups(PlatformSession s) { Sec.DemandAdmin(s, "النسخ الاحتياطي التلقائي"); return RunDueAutoBackupsCore(); }

    // ------------------------------------------------------------------ notifications (filtered by access)

    /// <summary>Administrators: all. Others: only notifications that belong to a system assigned to them (never platform-wide ones).</summary>
    public List<PlatformNotification> PlatformNotifications(PlatformSession s, bool includeArchived = false)
    {
        var ids = Sec.AccessibleSystemIds(s);
        return PlatformNotificationsCore(includeArchived).Where(n => ids is null || (n.SystemId is not null && ids.Contains(n.SystemId))).ToList();
    }

    public void MarkPlatformNotification(PlatformSession s, long id, bool read, bool archive = false)
    {
        var n = PlatformNotificationsCore(true).FirstOrDefault(x => x.Id == id);
        if (n is null) return;
        if (!Sec.IsAdmin(s))
        {
            if (n.SystemId is null) { Sec.DemandAdmin(s, "تعديل إشعار منصة"); return; }
            Sec.DemandSystemAccess(s, n.SystemId, "تعديل إشعار");
        }
        MarkPlatformNotificationCore(id, read, archive);
    }
}
