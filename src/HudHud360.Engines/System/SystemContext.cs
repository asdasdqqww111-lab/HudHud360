using System.Security.Cryptography;
using System.Text;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Data.Schema;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Platform;
using HudHud360.Security;
using HudHud360.Domain.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace HudHud360.Engines.System;

/// <summary>Standard folder layout of a system: Data/Systems/{SystemID}/...</summary>
public sealed class SystemPaths(string root)
{
    public string Root { get; } = root;
    public string Database => Path.Combine(Root, "System.db");
    public string Manifest => Path.Combine(Root, "System.json");
    public string Attachments => Path.Combine(Root, "Attachments");
    /// <summary>Spreadsheets (.hhsheet.json) and documents (.hhdoc.json) of this system; included in backups/exports/copies.</summary>
    public string Office => Path.Combine(Root, "Office");
    public string Reports => Path.Combine(Root, "Reports");
    public string Backups => Path.Combine(Root, "Backups");
    public string Exports => Path.Combine(Root, "Exports");
    public string Logs => Path.Combine(Root, "Logs");
    public string Versions => Path.Combine(Root, "Versions");
    public string Logo => Path.Combine(Root, "logo.png");
    public string KeyFile => Path.Combine(Root, "keys", "system.key");
    public void EnsureCreated()
    {
        foreach (var d in new[] { Root, Attachments, Reports, Backups, Exports, Logs, Versions }) Directory.CreateDirectory(d);
    }
}

/// <summary>Live state of one open system. Each system has its own database, folders, design and key ring – nothing is shared.</summary>
public sealed class SystemContext : IDisposable
{
    private SystemDesign _design;
    private readonly object _designLock = new();

    internal Runtime.HudHudCoreEngine? Engine { get; set; }
    public SystemInfo Info { get; }
    public SystemPaths Paths { get; }
    public SqliteDb Db { get; }
    public SchemaEngine Schema { get; }
    public RecordRepository Repository { get; }
    public SystemKeyRing KeyRing { get; }
    public ILogger Logger { get; }
    public int DesignVersion { get; private set; }
    public event EventHandler? DesignChanged;

    private SystemContext(SystemInfo info, SystemPaths paths, ISecretProtector protector, ILogger logger)
    {
        Info = info; Paths = paths; Logger = logger;
        Db = new SqliteDb(paths.Database);
        SystemDbInitializer.Initialize(Db);
        Schema = new SchemaEngine(Db, logger);
        _design = new SystemDesign();
        Repository = new RecordRepository(Db, () => Design);
        KeyRing = new SystemKeyRing(protector, paths.KeyFile);
        LoadDesign();
    }

    private FileStream? _lease;

    /// <summary>
    /// Maintenance lease on the system's ".maintenance" marker file. Normal opens share
    /// (<see cref="FileShare.ReadWrite"/>) because the desktop app and the optional local agent may
    /// legitimately work on the same system — real data safety there comes from SQLite WAL plus
    /// busy-timeout and per-statement transactions, not from the lease. Restore and retired-table
    /// purges take the exclusive lease instead, which fails clearly while any session holds the system.
    /// </summary>
    internal static FileStream Lease(string root, bool exclusive)
    {
        try
        {
            return new FileStream(Path.Combine(root, ".maintenance"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, exclusive ? FileShare.None : FileShare.ReadWrite);
        }
        catch (IOException e) { throw new HudHudException(ErrorCategory.Conflict, "تعذر قفل النظام. أغلق الجلسات النشطة وانتظر انتهاء الصيانة.", e); }
    }

    public static SystemContext Open(SystemInfo info, ISecretProtector protector, ILogger? logger = null)
    {
        var lease = Lease(info.StoragePath, false);
        try
        {
            var context = OpenForRestore(info, protector, logger);
            context._lease = lease;
            return context;
        }
        catch { lease.Dispose(); throw; }
    }

    internal static SystemContext OpenForRestore(SystemInfo info, ISecretProtector protector, ILogger? logger = null)
    {
        var paths = new SystemPaths(info.StoragePath);
        if (!File.Exists(paths.Database)) throw new HudHudException(ErrorCategory.NotFound, $"قاعدة بيانات النظام «{info.Name}» غير موجودة في المسار المحدد.");
        return new SystemContext(info, paths, protector, logger ?? NullLogger.Instance);
    }

    public static SystemContext Create(SystemInfo info, SystemDesign design, ISecretProtector protector, ILogger? logger = null)
    {
        var paths = new SystemPaths(info.StoragePath);
        if (File.Exists(paths.Database)) throw new HudHudException(ErrorCategory.Conflict, "يوجد نظام في هذا المسار مسبقاً.");
        paths.EnsureCreated();
        var ctx = new SystemContext(info, paths, protector, logger ?? NullLogger.Instance);
        ctx.SaveDesign(design, "system", applySchema: true);
        return ctx;
    }

    public SystemDesign Design { get { lock (_designLock) return _design; } }

    /// <summary>Returns a deep copy for editing in designers (the live design is never mutated in place).</summary>
    public SystemDesign CloneDesign() => Json.DeepClone(Design);

    private void LoadDesign()
    {
        using var c = Db.Open();
        var row = c.QueryFirstOrDefault<(string Json, int Version)?>("SELECT json, version FROM _hh_design WHERE id = 1");
        if (row is { } r)
        {
            lock (_designLock) { _design = Json.Deserialize<SystemDesign>(r.Json); DesignVersion = r.Version; UpgradeSettings(_design); }
        }
    }

    /// <summary>
    /// Settings upgrades applied on load/save:
    /// v1 — designs saved before v1.0.1 carry an "ar-SA" number culture that was never applied; keep their display unchanged.
    /// v2 — every design gains a password-strength policy (strict defaults for designs saved before the field existed).
    /// </summary>
    internal static void UpgradeSettings(SystemDesign d)
    {
        var s = d.Settings;
        if (s.SettingsVersion < 1 && s.NumberCulture == "ar-SA") s.NumberCulture = "";
        (s.PasswordStrength ??= new Domain.Security.PasswordStrength()).Normalize();
        s.SettingsVersion = 2;
    }

    /// <summary>Display formatting from the current design settings.</summary>
    public Core.Validation.DisplayOptions Display
    {
        get
        {
            var st = Design.Settings;
            return Core.Validation.DisplayOptions.From(st.DateFormat, st.NumberCulture, st.Language, st.RightToLeft);
        }
    }

    /// <summary>
    /// Persists a new design. When <paramref name="applySchema"/> is true the database structure is migrated first
    /// (atomically); if migration fails the design is not saved.
    /// </summary>
    /// <summary>
    /// Saves a new design (tables, fields, relations, screens, forms, rules, workflows…). Only platform administrators may change a
    /// system's structure: the session must hold <see cref="SystemPermission.Design"/>, which no system role can grant to anyone else.
    /// </summary>
    public MigrationPlan SaveDesign(SystemDesign design, UserSession session, bool applySchema = true, MigrationPlan? approvedPlan = null)
    {
        session.DemandSystem(Info.SystemId);
        session.Demand(SystemPermission.Design);
        return Invoke("design",session,()=>SaveDesign(design, session.UserName, applySchema, approvedPlan));
    }

    internal T Invoke<T>(string name,UserSession? actor,Func<T> body)
    {
        if(Engine!=null)return Engine.Invoke(name,actor,body);
        actor?.DemandSystem(Info.SystemId);
        return body();
    }

    internal MigrationPlan SaveDesign(SystemDesign design, string? user, bool applySchema = true, MigrationPlan? approvedPlan = null)
    {
        var expectedVersion=DesignVersion;
        UpgradeSettings(design);
        var plan = approvedPlan ?? Schema.Plan(design);
        if (applySchema)
        {
            if (!plan.CanApply) throw new HudHudException(ErrorCategory.Schema, "لا يمكن حفظ التصميم:\n" + string.Join("\n", plan.Errors));

        }
        var json = Json.Serialize(design, false);
        int version = 0;
        void Persist(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx)
        {
            var stored=c.ExecuteScalar<int?>("SELECT version FROM _hh_design WHERE id = 1", transaction: tx) ?? 0;
            if(stored!=expectedVersion)throw new HudHudException(ErrorCategory.Conflict,"تغير التصميم في جلسة أخرى. أعد فتح النظام قبل الحفظ.");
            version=checked(stored+1);
            c.Execute("INSERT INTO _hh_design(id, json, version, updated_at, updated_by) VALUES (1, @j, @v, @a, @u) ON CONFLICT(id) DO UPDATE SET json = @j, version = @v, updated_at = @a, updated_by = @u",
                new { j = json, v = version, a = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), u = user }, tx);
        }
        lock (_designLock)
        {
            if (applySchema && plan.HasChanges) Schema.Apply(design, plan, user, Persist);
            else
            {
                using var c = Db.Open();
                using var tx = c.BeginTransaction(deferred: false);
                Persist(c, tx);
                tx.Commit();
            }
            _design = Json.Deserialize<SystemDesign>(json); DesignVersion = version;
        }
        Info.DesignVersion = DesignVersion;
        Info.ModifiedAt = DateTime.UtcNow;
        WriteManifest();
        DesignChanged?.Invoke(this, EventArgs.Empty);
        return plan;
    }

    public void WriteManifest()
    {
        var manifest = new SystemManifest { Info = Info, DesignVersion = DesignVersion, DatabaseVersion = SystemDbInitializer.CurrentVersion, Design = Design };
        var tmp = Paths.Manifest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, Json.Serialize(manifest), Encoding.UTF8);
            File.Move(tmp, Paths.Manifest, overwrite: true);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }

    public string? GetMeta(string key)
    {
        using var c = Db.Open();
        return c.ExecuteScalar<string?>("SELECT value FROM _hh_meta WHERE key = @key", new { key });
    }

    public void SetMeta(string key, string? value)
    {
        using var c = Db.Open();
        c.Execute("INSERT INTO _hh_meta(key, value) VALUES (@key, @value) ON CONFLICT(key) DO UPDATE SET value = @value", new { key, value });
    }

    public static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public void Dispose()
    {
        _lease?.Dispose();
        SqliteDb.ReleaseAll();
    }
}

/// <summary>Content of System.json – a human-readable mirror of the system's identity and design.</summary>
public sealed class SystemManifest
{
    public string Format { get; set; } = "HudHud360.System";
    public SystemInfo Info { get; set; } = new();
    public int DesignVersion { get; set; }
    public int DatabaseVersion { get; set; }
    public SystemDesign Design { get; set; } = new();
}
