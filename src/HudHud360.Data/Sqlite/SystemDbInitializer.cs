using Dapper;
using HudHud360.Data.Sqlite;
using HudHud360.Core.Common;

namespace HudHud360.Data.Sqlite;

/// <summary>Creates and migrates the internal (metadata) tables of a system database. User tables are managed by SchemaEngine.</summary>
public static class SystemDbInitializer
{
    public const int CurrentVersion = 3;

    private static readonly string[] V1 =
    [
        "CREATE TABLE IF NOT EXISTS _hh_meta (key TEXT PRIMARY KEY, value TEXT)",
        "CREATE TABLE IF NOT EXISTS _hh_design (id INTEGER PRIMARY KEY CHECK (id = 1), json TEXT NOT NULL, version INTEGER NOT NULL, updated_at TEXT NOT NULL, updated_by TEXT)",
        "CREATE TABLE IF NOT EXISTS _hh_schema_tables (table_id TEXT PRIMARY KEY, table_name TEXT NOT NULL UNIQUE, applied_at TEXT NOT NULL)",
        "CREATE TABLE IF NOT EXISTS _hh_schema_columns (table_id TEXT NOT NULL, field_id TEXT NOT NULL, column_name TEXT NOT NULL, sql_type TEXT NOT NULL, fk_table_id TEXT, on_delete TEXT, PRIMARY KEY (table_id, field_id))",
        "CREATE TABLE IF NOT EXISTS _hh_schema_indexes (index_name TEXT PRIMARY KEY, table_id TEXT NOT NULL, definition TEXT NOT NULL)",
        "CREATE TABLE IF NOT EXISTS _hh_schema_log (id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, user_name TEXT, sql TEXT NOT NULL, success INTEGER NOT NULL, message TEXT)",
        "CREATE TABLE IF NOT EXISTS _hh_users (id TEXT PRIMARY KEY, user_name TEXT NOT NULL UNIQUE COLLATE NOCASE, json TEXT NOT NULL)",
        "CREATE TABLE IF NOT EXISTS _hh_roles (id TEXT PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE, json TEXT NOT NULL)",
        "CREATE TABLE IF NOT EXISTS _hh_login_log (id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, user_name TEXT, success INTEGER NOT NULL, reason TEXT)",
        """
        CREATE TABLE IF NOT EXISTS _hh_audit (
            id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, user_id TEXT, user_name TEXT, table_id TEXT, table_name TEXT,
            record_id INTEGER, operation TEXT NOT NULL, old_values TEXT, new_values TEXT, result TEXT NOT NULL, source TEXT, reason TEXT,
            prev_hash TEXT NOT NULL, hash TEXT NOT NULL)
        """,
        "CREATE INDEX IF NOT EXISTS ix_hh_audit_at ON _hh_audit(at)",
        "CREATE INDEX IF NOT EXISTS ix_hh_audit_record ON _hh_audit(table_id, record_id)",
        "CREATE TRIGGER IF NOT EXISTS trg_hh_audit_no_update BEFORE UPDATE ON _hh_audit BEGIN SELECT RAISE(ABORT, 'audit log is append-only'); END",
        "CREATE TRIGGER IF NOT EXISTS trg_hh_audit_no_delete BEFORE DELETE ON _hh_audit BEGIN SELECT RAISE(ABORT, 'audit log is append-only'); END",
        """
        CREATE TABLE IF NOT EXISTS _hh_attachments (
            id TEXT PRIMARY KEY, table_id TEXT, record_id INTEGER, field_id TEXT, file_name TEXT NOT NULL, stored_path TEXT NOT NULL,
            size INTEGER NOT NULL, content_type TEXT, sha256 TEXT NOT NULL, added_by TEXT, added_at TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0)
        """,
        "CREATE INDEX IF NOT EXISTS ix_hh_attachments_record ON _hh_attachments(table_id, record_id)",
        """
        CREATE TABLE IF NOT EXISTS _hh_tasks (
            id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL, description TEXT, status TEXT NOT NULL, priority TEXT,
            assignee_user_id TEXT, assignee_role_id TEXT, due_at TEXT, table_id TEXT, record_id INTEGER, kind TEXT NOT NULL DEFAULT 'task',
            approval_levels TEXT, current_level INTEGER NOT NULL DEFAULT 0, workflow_run_id INTEGER, created_by TEXT, created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL, completed_at TEXT, outcome TEXT)
        """,
        "CREATE INDEX IF NOT EXISTS ix_hh_tasks_assignee ON _hh_tasks(assignee_user_id, status)",
        "CREATE TABLE IF NOT EXISTS _hh_task_events (id INTEGER PRIMARY KEY AUTOINCREMENT, task_id INTEGER NOT NULL REFERENCES _hh_tasks(id) ON DELETE CASCADE, at TEXT NOT NULL, user_name TEXT, kind TEXT NOT NULL, text TEXT)",
        """
        CREATE TABLE IF NOT EXISTS _hh_notifications (
            id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, user_id TEXT, category TEXT NOT NULL, title TEXT NOT NULL, body TEXT,
            important INTEGER NOT NULL DEFAULT 0, is_read INTEGER NOT NULL DEFAULT 0, archived INTEGER NOT NULL DEFAULT 0, table_id TEXT, record_id INTEGER)
        """,
        """
        CREATE TABLE IF NOT EXISTS _hh_workflow_runs (
            id INTEGER PRIMARY KEY AUTOINCREMENT, workflow_id TEXT NOT NULL, workflow_name TEXT, trigger TEXT, table_id TEXT, record_id INTEGER,
            status TEXT NOT NULL, current_step_id TEXT, resume_at TEXT, attempts INTEGER NOT NULL DEFAULT 0, dedup_key TEXT,
            started_at TEXT NOT NULL, updated_at TEXT NOT NULL, finished_at TEXT, error TEXT, log TEXT NOT NULL DEFAULT '[]', context TEXT)
        """,
        "CREATE INDEX IF NOT EXISTS ix_hh_wf_status ON _hh_workflow_runs(status, resume_at)",
        "CREATE INDEX IF NOT EXISTS ix_hh_wf_dedup ON _hh_workflow_runs(dedup_key, started_at)",
        "CREATE TABLE IF NOT EXISTS _hh_versions (id INTEGER PRIMARY KEY AUTOINCREMENT, version_no INTEGER NOT NULL, name TEXT NOT NULL, notes TEXT, created_at TEXT NOT NULL, created_by TEXT, design_json TEXT NOT NULL, sha256 TEXT NOT NULL, kind TEXT NOT NULL DEFAULT 'manual')",
        "CREATE TABLE IF NOT EXISTS _hh_saved_searches (id TEXT PRIMARY KEY, user_id TEXT, table_id TEXT, name TEXT NOT NULL, json TEXT NOT NULL, created_at TEXT NOT NULL)",
        "CREATE TABLE IF NOT EXISTS _hh_sequences (name TEXT PRIMARY KEY, value INTEGER NOT NULL)",
        "CREATE TABLE IF NOT EXISTS _hh_user_prefs (user_id TEXT NOT NULL, key TEXT NOT NULL, value TEXT, PRIMARY KEY (user_id, key))",
        "CREATE TABLE IF NOT EXISTS _hh_drafts (id INTEGER PRIMARY KEY AUTOINCREMENT, user_id TEXT, form_id TEXT, table_id TEXT, record_id INTEGER, json TEXT NOT NULL, saved_at TEXT NOT NULL)",
        "CREATE TABLE IF NOT EXISTS _hh_import_batches (id TEXT PRIMARY KEY, table_id TEXT NOT NULL, at TEXT NOT NULL, user_name TEXT, file_name TEXT, inserted_ids TEXT NOT NULL, undone INTEGER NOT NULL DEFAULT 0)",
    ];

    /// <summary>1.4: report designs (system + personal levels), their versions, image resources and report settings. Additive only.</summary>
    private static readonly string[] V2 =
    [
        """
        CREATE TABLE IF NOT EXISTS _hh_report_designs (id TEXT PRIMARY KEY, scope TEXT NOT NULL, owner_id TEXT, name TEXT NOT NULL, folder TEXT NOT NULL DEFAULT '',
            report_id TEXT, table_id TEXT, is_default INTEGER NOT NULL DEFAULT 0, json TEXT NOT NULL, version INTEGER NOT NULL DEFAULT 1,
            created_by TEXT, created_at TEXT NOT NULL, updated_by TEXT, updated_at TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0)
        """,
        "CREATE INDEX IF NOT EXISTS ix_hh_report_designs_owner ON _hh_report_designs(scope, owner_id)",
        "CREATE TABLE IF NOT EXISTS _hh_report_design_versions (id INTEGER PRIMARY KEY AUTOINCREMENT, design_id TEXT NOT NULL, version INTEGER NOT NULL, json TEXT NOT NULL, sha256 TEXT NOT NULL, created_at TEXT NOT NULL, created_by TEXT, note TEXT)",
        "CREATE INDEX IF NOT EXISTS ix_hh_report_design_versions ON _hh_report_design_versions(design_id, version)",
        "CREATE TABLE IF NOT EXISTS _hh_report_resources (id TEXT PRIMARY KEY, name TEXT NOT NULL, mime TEXT NOT NULL, sha256 TEXT NOT NULL, size INTEGER NOT NULL, data BLOB NOT NULL, created_by TEXT, created_at TEXT NOT NULL)",
        "CREATE TABLE IF NOT EXISTS _hh_report_settings (key TEXT PRIMARY KEY, value TEXT)",
    ];

    /// <summary>3: complex-operation idempotency digests, created eagerly at initialization instead of lazily inside a transaction (HH-018).</summary>
    private static readonly string[] V3 =
    [
        "CREATE TABLE IF NOT EXISTS _hh_operation_requests (digest TEXT PRIMARY KEY)",
    ];

    public static void Initialize(SqliteDb db)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        c.Execute("CREATE TABLE IF NOT EXISTS _hh_meta (key TEXT PRIMARY KEY, value TEXT)", transaction: tx);
        var version = c.ExecuteScalar<string?>("SELECT value FROM _hh_meta WHERE key='db_version'", transaction: tx) is { } v ? int.Parse(v) : 0;
        if (version > CurrentVersion)
            throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Schema, $"قاعدة بيانات النظام أنشئت بإصدار أحدث من {Brand.Name}. يرجى تحديث البرنامج.");
        if (version < 1)
        {
            foreach (var sql in V1) c.Execute(sql, transaction: tx);
        }
        if (version < 2)
        {
            foreach (var sql in V2) c.Execute(sql, transaction: tx);
        }
        if (version < 3)
        {
            foreach (var sql in V3) c.Execute(sql, transaction: tx);
        }
        c.Execute("INSERT OR REPLACE INTO _hh_meta(key, value) VALUES ('db_version', @v)", new { v = CurrentVersion.ToString() }, tx);
        c.Execute("INSERT OR IGNORE INTO _hh_meta(key, value) VALUES ('created_at', @v)", new { v = DateTime.UtcNow.ToString("o") }, tx);
        tx.Commit();
    }
}
