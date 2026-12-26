using Dapper;
using Microsoft.Data.Sqlite;

namespace HudHud360.Data.Sqlite;

/// <summary>Creates configured SQLite connections (WAL, foreign keys, busy timeout).</summary>
public sealed class SqliteDb(string path)
{
    public string Path { get; } = path;

    public string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = Path, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Private, Pooling = true, DefaultTimeout = 30
    }.ToString();

    public SqliteConnection Open(bool foreignKeys = true)
    {
        var c = new SqliteConnection(ConnectionString);
        c.Open();
        c.Execute($"PRAGMA foreign_keys = {(foreignKeys ? "ON" : "OFF")}; PRAGMA busy_timeout = 8000; PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
        return c;
    }

    public async Task<SqliteConnection> OpenAsync(CancellationToken ct = default)
    {
        var c = new SqliteConnection(ConnectionString);
        await c.OpenAsync(ct);
        await c.ExecuteAsync("PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 8000; PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
        return c;
    }

    /// <summary>Runs PRAGMA integrity_check and foreign_key_check. Returns problems (empty = healthy).</summary>
    public List<string> CheckIntegrity()
    {
        using var c = Open();
        var problems = c.Query<string>("PRAGMA integrity_check").Where(x => x != "ok").ToList();
        foreach (var fk in c.Query("PRAGMA foreign_key_check"))
        {
            var row = (IDictionary<string, object>)fk;
            problems.Add($"سجل يتيم في الجدول {row["table"]} (rowid {row["rowid"]}) يشير إلى {row["parent"]}");
        }
        return problems;
    }

    /// <summary>Consistent online copy using the SQLite backup API (safe while the DB is open).</summary>
    public void BackupTo(string destinationPath)
    {
        if (File.Exists(destinationPath)) File.Delete(destinationPath);
        using var src = Open();
        using var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destinationPath, Pooling = false }.ToString());
        dst.Open();
        src.BackupDatabase(dst);
        dst.Execute("PRAGMA journal_mode = DELETE;");
    }

    public static void ReleaseAll() => SqliteConnection.ClearAllPools();
}
