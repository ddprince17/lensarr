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

    public async ValueTask DisposeAsync()
    {
        // Dispose also runs after cancellation; the connection must never retain another request's decisions.
        await ReportingDb.ExecuteAsync(connection, transaction, "DROP TABLE IF EXISTS " + Table, CancellationToken.None).ConfigureAwait(false);
    }
}
