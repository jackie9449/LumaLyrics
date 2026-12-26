using Microsoft.Data.Sqlite;
namespace LumaLyrics.Infrastructure;

// A completed migration is certified by the database itself, not a path-only
// cache. DDL changes its schema cookie; a replaced/restored database carries
// its own certificate (or none). Only initialization is serialized, never
// normal reads/writes, and each repository still owns its own connection.
internal static class RepositorySchemaStamp
{
    internal static readonly object InitializationGate = new();

    internal static bool IsCurrent(SqliteConnection db, int userVersion, string revision)
    {
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='RepositorySchemaStamp'";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1) return false;
        command.CommandText = """
            SELECT COUNT(*) FROM RepositorySchemaStamp, pragma_schema_version, pragma_user_version, pragma_journal_mode
            WHERE Id=1 AND Revision=$revision AND SchemaCookie=schema_version
              AND user_version=$version AND journal_mode='wal'
            """;
        command.Parameters.AddWithValue("$revision", revision);
        command.Parameters.AddWithValue("$version", userVersion);
        return Convert.ToInt32(command.ExecuteScalar()) == 1;
    }

    internal static void MarkCurrent(SqliteConnection db, string revision)
    {
        // Publish only after every existing migration/policy operation succeeded.
        using var command = db.CreateCommand();
        using var tx = db.BeginTransaction(deferred:false);
        command.Transaction = tx;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS RepositorySchemaStamp(Id INTEGER PRIMARY KEY CHECK(Id=1), Revision TEXT NOT NULL, SchemaCookie INTEGER NOT NULL);
            INSERT INTO RepositorySchemaStamp(Id,Revision,SchemaCookie)
              SELECT 1,$revision,schema_version FROM pragma_schema_version WHERE true
              ON CONFLICT(Id) DO UPDATE SET Revision=excluded.Revision,SchemaCookie=excluded.SchemaCookie;
            """;
        command.Parameters.AddWithValue("$revision", revision);
        command.ExecuteNonQuery();
        tx.Commit();
    }
}
