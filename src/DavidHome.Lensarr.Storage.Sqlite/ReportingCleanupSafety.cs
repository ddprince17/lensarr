using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingCleanupSafety
{
    private const string Rules = "SELECT id,julianday(json_extract(json,'$.expiresAt')) FROM documents WHERE type='Protection'";
    private const string Keeps = """
        SELECT id,json_extract(json,'$.itemKey'),
          CASE WHEN instr(json_extract(json,'$.itemKey'),'~tv~')>0
          THEN substr(json_extract(json,'$.itemKey'),1,instr(json_extract(json,'$.itemKey'),'~tv~')-1)
          ELSE json_extract(json,'$.itemKey') END
        FROM documents WHERE type='KeepRequest' AND json_extract(json,'$.status')='pending'
        """;
    private const string Servers = "SELECT id,coalesce(json_extract(json,'$.deletionEnabled'),0) FROM documents WHERE type='Connection'";
    private const string Connections = """
        SELECT id,coalesce(json_extract(json,'$.enabled'),1),coalesce(json_extract(json,'$.deletionEnabled'),0),
          json_extract(json,'$.error') IS NOT NULL,julianday(json_extract(json,'$.lastSuccessfulSync')),
          json_extract(json,'$.serverIdentity'),json_remove(json,'$.secretCiphertext','$.plexAccountSecretCiphertext')
        FROM documents WHERE type='Connection'
        """;

    internal static Task RebuildAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct) =>
        ReportingDb.ExecuteAsync(connection, transaction,
            "DELETE FROM reporting_cleanup_rules; DELETE FROM reporting_cleanup_keeps; DELETE FROM reporting_cleanup_servers; DELETE FROM reporting_cleanup_connections;" +
            "INSERT INTO reporting_cleanup_rules " + Rules + ";INSERT INTO reporting_cleanup_keeps " + Keeps +
            ";INSERT INTO reporting_cleanup_servers " + Servers + ";INSERT INTO reporting_cleanup_connections " + Connections, ct);

    internal static async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, ReportingChanges changes, CancellationToken ct)
    {
        await RefreshAsync(connection, transaction, "reporting_cleanup_rules", Rules, changes.RuleIds, ct).ConfigureAwait(false);
        await RefreshAsync(connection, transaction, "reporting_cleanup_keeps", Keeps, changes.KeepIds, ct).ConfigureAwait(false);
        await RefreshAsync(connection, transaction, "reporting_cleanup_servers", Servers, changes.ConnectionIds, ct).ConfigureAwait(false);
        await RefreshAsync(connection, transaction, "reporting_cleanup_connections", Connections, changes.ConnectionIds, ct).ConfigureAwait(false);
    }

    private static Task RefreshAsync(SqliteConnection connection, SqliteTransaction transaction, string table, string select,
        HashSet<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return Task.CompletedTask;
        }
        return ReportingDb.ExecuteAsync(connection, transaction,
            "DELETE FROM " + table + " WHERE id IN (SELECT value FROM json_each($ids)); INSERT INTO " + table + " " + select +
            " AND id IN (SELECT value FROM json_each($ids))", ct, ("$ids", JsonSerializer.Serialize(ids)));
    }
}
