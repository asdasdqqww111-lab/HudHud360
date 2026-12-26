using Dapper;
using HudHud360.Data.Sqlite;

namespace HudHud360.Tests;

/// <summary>HH-018 verification: system database upgrades < 3 create _hh_operation_requests eagerly,
/// preserve pre-existing data, and are idempotent.</summary>
public sealed class SystemDbMigrationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hh360-mig-").FullName;
    public void Dispose()
    {
        // Pooled SQLite connections keep the .db files open on Windows; release them first (product delete/archive paths do the same).
        SqliteDb.ReleaseAll();
        for (int i = 0; i < 10; i++)
        {
            try { Directory.Delete(_dir, recursive: true); return; }
            catch (IOException) { SqliteDb.ReleaseAll(); System.Threading.Thread.Sleep(100); }
        }
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void V2_database_upgrades_to_v3_and_keeps_existing_data()
    {
        var db = new SqliteDb(Path.Combine(_dir, "legacy.db"));
        using (var c = db.Open())
        {
            c.Execute("CREATE TABLE _hh_meta (key TEXT PRIMARY KEY, value TEXT)");
            c.Execute("INSERT INTO _hh_meta VALUES ('db_version', '2')");
            c.Execute("CREATE TABLE keep_me (id INTEGER PRIMARY KEY, v TEXT)");
            c.Execute("INSERT INTO keep_me VALUES (1, 'alive')");
        }

        SystemDbInitializer.Initialize(db);

        using var assert = db.Open();
        Assert.Equal("3", assert.QuerySingle<string>("SELECT value FROM _hh_meta WHERE key = 'db_version'"));
        Assert.Equal(1, assert.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '_hh_operation_requests'"));
        Assert.Equal(1, assert.Execute("INSERT INTO _hh_operation_requests (digest) VALUES ('deadbeef')"));
        Assert.Equal("alive", assert.QuerySingle<string>("SELECT v FROM keep_me WHERE id = 1"));

        SystemDbInitializer.Initialize(db); // idempotent: a second pass must not regress or duplicate anything
        Assert.Equal("3", assert.QuerySingle<string>("SELECT value FROM _hh_meta WHERE key = 'db_version'"));
    }

    [Fact]
    public void Fresh_database_is_created_at_current_version_with_operation_requests()
    {
        var db = new SqliteDb(Path.Combine(_dir, "fresh.db"));
        SystemDbInitializer.Initialize(db);
        using var c = db.Open();
        Assert.Equal(SystemDbInitializer.CurrentVersion.ToString(),
            c.QuerySingle<string>("SELECT value FROM _hh_meta WHERE key = 'db_version'"));
        Assert.Equal(1, c.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '_hh_operation_requests'"));
    }
}
