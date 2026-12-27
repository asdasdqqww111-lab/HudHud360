using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;

namespace HudHud360.Data.Platform;

/// <summary>Versioned, forward-only schema migrations for HudHud360.Platform.db. Never drops user data.</summary>
public static class PlatformMigrator
{
    private static readonly (int Version, string[] Sql)[] Migrations =
    [
        (1, [
            """
            CREATE TABLE systems (SystemId TEXT PRIMARY KEY, Name TEXT NOT NULL, Description TEXT, Color TEXT NOT NULL, Icon TEXT, HasLogo INTEGER NOT NULL DEFAULT 0,
              StoragePath TEXT NOT NULL, TemplateId TEXT, CreatedAt TEXT NOT NULL, ModifiedAt TEXT NOT NULL, LastOpenedAt TEXT, LastBackupAt TEXT,
              DesignVersion INTEGER NOT NULL DEFAULT 0, AppVersion TEXT NOT NULL, IsFavorite INTEGER NOT NULL DEFAULT 0, IntegrityStatus TEXT NOT NULL DEFAULT '', IntegrityCheckedAt TEXT)
            """,
            "CREATE TABLE settings (Key TEXT PRIMARY KEY, Value TEXT)",
            "CREATE TABLE templates (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Description TEXT, Category TEXT NOT NULL, Json TEXT NOT NULL, BuiltIn INTEGER NOT NULL, CreatedAt TEXT NOT NULL)",
            "CREATE TABLE block_library (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Category TEXT NOT NULL, Json TEXT NOT NULL, CreatedAt TEXT NOT NULL)",
            "CREATE TABLE events (Id INTEGER PRIMARY KEY AUTOINCREMENT, At TEXT NOT NULL, Level TEXT NOT NULL, Category TEXT NOT NULL, Message TEXT NOT NULL, SystemId TEXT)",
            "CREATE INDEX ix_events_at ON events(At)",
            """
            CREATE TABLE backups (Id INTEGER PRIMARY KEY AUTOINCREMENT, SystemId TEXT NOT NULL, SystemName TEXT NOT NULL, Path TEXT NOT NULL, CreatedAt TEXT NOT NULL,
              Size INTEGER NOT NULL, Sha256 TEXT NOT NULL, Kind TEXT NOT NULL, Encrypted INTEGER NOT NULL DEFAULT 0, VerifiedStatus TEXT, Note TEXT)
            """,
            "CREATE TABLE plugins (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Version TEXT NOT NULL, Enabled INTEGER NOT NULL, ManifestJson TEXT NOT NULL, SignatureStatus TEXT, InstalledAt TEXT NOT NULL)",
            "CREATE TABLE notifications (Id INTEGER PRIMARY KEY AUTOINCREMENT, At TEXT NOT NULL, Category TEXT NOT NULL, Title TEXT NOT NULL, Body TEXT, Important INTEGER NOT NULL DEFAULT 0, IsRead INTEGER NOT NULL DEFAULT 0, Archived INTEGER NOT NULL DEFAULT 0, SystemId TEXT)",
        ]),
        (2, [
            // code plugins: blocked unless the administrator explicitly allows isolated execution
            "ALTER TABLE plugins ADD COLUMN CodeTrust TEXT NOT NULL DEFAULT 'Blocked'",
            "ALTER TABLE plugins ADD COLUMN CodeSha256 TEXT",
        ]),
        (3, [
            // cross-process job leases (app + optional local agent never run the same job twice) and job run log
            "CREATE TABLE job_leases (Job TEXT PRIMARY KEY, Owner TEXT NOT NULL, ExpiresAt TEXT NOT NULL)",
            "CREATE TABLE job_runs (Id INTEGER PRIMARY KEY AUTOINCREMENT, StartedAt TEXT NOT NULL, Job TEXT NOT NULL, SystemId TEXT, Owner TEXT NOT NULL, Status TEXT NOT NULL, Message TEXT, DurationMs INTEGER NOT NULL)",
            "CREATE INDEX ix_job_runs_started ON job_runs(StartedAt)",
        ]),
        (4, [
            // 1.3: platform identity (the only sign-in), explicit system assignments, platform sessions and the security log
            "CREATE TABLE accounts (id TEXT PRIMARY KEY, user_name TEXT NOT NULL UNIQUE COLLATE NOCASE, is_admin INTEGER NOT NULL DEFAULT 0, is_active INTEGER NOT NULL DEFAULT 1, json TEXT NOT NULL)",
            "CREATE TABLE assignments (id TEXT PRIMARY KEY, account_id TEXT NOT NULL REFERENCES accounts(id), system_id TEXT NOT NULL, json TEXT NOT NULL, UNIQUE(account_id, system_id))",
            "CREATE INDEX ix_assignments_system ON assignments(system_id)",
            "CREATE TABLE platform_sessions (id TEXT PRIMARY KEY, account_id TEXT NOT NULL, user_name TEXT NOT NULL, stamp TEXT NOT NULL, started_at TEXT NOT NULL, last_seen_at TEXT NOT NULL, ended_at TEXT, end_reason TEXT, elevated_until TEXT, machine TEXT)",
            "CREATE INDEX ix_platform_sessions_account ON platform_sessions(account_id)",
            """
            CREATE TABLE security_audit (id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, account_id TEXT, user_name TEXT, action TEXT NOT NULL,
              system_id TEXT, target TEXT, result TEXT NOT NULL, details TEXT, prev_hash TEXT NOT NULL, hash TEXT NOT NULL)
            """,
            "CREATE INDEX ix_security_audit_at ON security_audit(at)",
            "CREATE TRIGGER trg_security_audit_no_update BEFORE UPDATE ON security_audit BEGIN SELECT RAISE(ABORT, 'security log is append-only'); END",
            "CREATE TRIGGER trg_security_audit_no_delete BEFORE DELETE ON security_audit BEGIN SELECT RAISE(ABORT, 'security log is append-only'); END",
        ]),
        (5, [
            // 1.4: global report templates (managed by platform administrators, shared with chosen accounts) and their versions
            """
            CREATE TABLE report_templates (id TEXT PRIMARY KEY, name TEXT NOT NULL, folder TEXT NOT NULL DEFAULT '', json TEXT NOT NULL, version INTEGER NOT NULL DEFAULT 1,
              visible INTEGER NOT NULL DEFAULT 1, shared_with TEXT NOT NULL DEFAULT '[]', created_by TEXT, created_at TEXT NOT NULL, updated_by TEXT, updated_at TEXT NOT NULL,
              deleted INTEGER NOT NULL DEFAULT 0)
            """,
            "CREATE TABLE report_template_versions (id INTEGER PRIMARY KEY AUTOINCREMENT, template_id TEXT NOT NULL, version INTEGER NOT NULL, json TEXT NOT NULL, sha256 TEXT NOT NULL, created_at TEXT NOT NULL, created_by TEXT)",
        ]),
        (6, [
            // 1.2: permanent deletion of shipped templates (built-in catalog / plugin) via tombstone rows.
            // The installed template definitions are never modified; systems created from a template are unaffected.
            "CREATE TABLE hidden_templates (TemplateId TEXT PRIMARY KEY, HiddenAt TEXT NOT NULL)",
        ]),
    ];

    public static int LatestVersion => Migrations[^1].Version;

    public static void Migrate(string dbPath)
    {
        var db = new SqliteDb(dbPath);
        using var c = db.Open();
        c.Execute("CREATE TABLE IF NOT EXISTS __platform_version (version INTEGER NOT NULL, applied_at TEXT NOT NULL)");
        var current = c.ExecuteScalar<int?>("SELECT MAX(version) FROM __platform_version") ?? 0;
        if (current > LatestVersion)
            throw new HudHudException(ErrorCategory.Schema, $"قاعدة بيانات المنصة أُنشئت بإصدار أحدث من {Brand.Name}. يرجى تحديث البرنامج.");
        foreach (var (version, sqls) in Migrations.Where(m => m.Version > current))
        {
            using var tx = c.BeginTransaction();
            foreach (var sql in sqls) c.Execute(sql, transaction: tx);
            c.Execute("INSERT INTO __platform_version(version, applied_at) VALUES (@v, @a)", new { v = version, a = DateTime.UtcNow.ToString("o") }, tx);
            tx.Commit();
        }
    }
}
