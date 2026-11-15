using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>One request's policy and inventory decisions, confined to its connection and read transaction.</summary>
internal sealed class PreparedCleanupReadiness(SqliteConnection connection, SqliteTransaction transaction) : IAsyncDisposable
{
    internal const string Table = "temp.prepared_cleanup_rows";

    internal async Task PrepareAsync(string rootsPredicate, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await ReportingDb.ExecuteAsync(connection, transaction,
            "CREATE TEMP TABLE prepared_cleanup_rows AS WITH " + ReportingTvPolicy.ForRoots(rootsPredicate) + "," +
            ReportingCleanupReadiness.Cte +
            " SELECT p.*,r.flags inventory_flags,r.copies inventory_copies FROM policy_rows p JOIN inventory_flags r ON r.id=p.id",
            ct, parameters).ConfigureAwait(false);
    }

    internal async Task PrepareDescendantsAsync(string keysJson, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        // Page parents retain global inventory closure. Only their independent child decisions
        // are deferred until after paging, within the same revision and read transaction.
        var roots = "root IN (SELECT root FROM " + Table + " WHERE id IN (SELECT value FROM json_each($keys))" +
            " AND kind='series' AND inventory_flags=0 AND inventory_copies<=200)";
        await ReportingDb.ExecuteAsync(connection, transaction,
            "INSERT INTO " + Table + " WITH " + ReportingTvPolicy.ForRoots(roots) + "," + ReportingCleanupReadiness.Cte +
            " SELECT p.*,r.flags inventory_flags,r.copies inventory_copies FROM policy_rows p JOIN inventory_flags r ON r.id=p.id WHERE p.level>0",
            ct, [.. parameters, ("$keys", keysJson)]).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        // Dispose also runs after cancellation; the connection must never retain another request's decisions.
        await ReportingDb.ExecuteAsync(connection, transaction, "DROP TABLE IF EXISTS " + Table, CancellationToken.None).ConfigureAwait(false);
    }
}
