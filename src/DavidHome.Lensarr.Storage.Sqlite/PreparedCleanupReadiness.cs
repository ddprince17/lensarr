using Microsoft.Data.Sqlite;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>One request's policy and inventory decisions, confined to its connection and read transaction.</summary>
internal sealed class PreparedCleanupReadiness(SqliteConnection connection, SqliteTransaction transaction) : IAsyncDisposable
{
    private string librariesJson = "[]";
    private string? ownershipBatch;
    internal const string Table = "temp.prepared_cleanup_rows";

    internal async Task PrepareAsync(string candidates, Action<SqliteCommand> configure, CancellationToken ct,
        bool useUnfilteredCatalogFacts = false, CleanupBatch? currentPlan = null)
    {
        // Scope/search candidates precede eligibility and paging. Ancestors supply policy
        // context only; they do not become operation candidates or acquire inventory proofs.
        var contexts = "id IN (SELECT id FROM visible UNION SELECT root FROM visible UNION SELECT parent FROM visible WHERE parent IS NOT NULL)";
        await using var command = ReportingDb.Command(connection, transaction, "");
        configure(command);
        ownershipBatch = null;
        librariesJson = command.Parameters["$libraries"].Value as string ?? "[]";
        ownershipBatch = await ReportingCleanupOwnership.CurrentPlanAsync(connection, transaction, currentPlan, ct).ConfigureAwait(false);
        // The opt-in cannot replace scoped facts when the actual bound query is filtered.
        var unfiltered = useUnfilteredCatalogFacts && command.Parameters["$libraries"].Value is string libraries && libraries == "[]";
        command.CommandText = "CREATE TEMP TABLE prepared_cleanup_rows AS " +
            candidates.Replace(", visible AS (", ", visible AS MATERIALIZED (", StringComparison.Ordinal) + "," +
            ReportingTvPolicy.ForRoots(contexts, useUnfilteredCatalogFacts: unfiltered) + "," +
            ReportingCleanupReadiness.ForNodes("n.id IN (SELECT id FROM visible)") +
            " SELECT p.*,r.flags inventory_flags,r.copies inventory_copies," +
            " CASE WHEN p.id IN (SELECT id FROM visible) THEN 1 ELSE 0 END candidate" +
            " FROM policy_rows p LEFT JOIN inventory_flags r ON r.id=p.id";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await ReportingCleanupOwnership.PrepareAsync(connection, transaction, librariesJson, ownershipBatch, ct).ConfigureAwait(false);
    }

    internal async Task PrepareDescendantsAsync(string keysJson, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        // Independent child flags are needed only for returned, potentially selectable
        // parents. All source ownership/editions still use the complete physical inventory.
        var prefix = """
            WITH selected AS MATERIALIZED (
              SELECT root,kind,level,season FROM temp.prepared_cleanup_rows
              WHERE id IN (SELECT value FROM json_each($keys)) AND kind IN ('series','season')
                AND inventory_flags=0 AND inventory_copies<=200 AND safety_flags=0 AND own_flags=0
                AND (root_flags & ~$unknown)=0 AND (parent_flags & ~$unknown)=0
            ), child_ids AS MATERIALIZED (
              SELECT d.id,d.parent FROM reporting_tv_discovery d
              WHERE d.kind='episode' AND d.root IN (SELECT root FROM selected)
                AND EXISTS(SELECT 1 FROM selected p WHERE p.root=d.root AND (p.level=0 OR p.season=d.season))
                AND d.id NOT IN (SELECT id FROM temp.prepared_cleanup_rows)
            ),
            """;
        var children = "id IN (SELECT id FROM child_ids UNION SELECT parent FROM child_ids WHERE parent IS NOT NULL)" +
            " AND id NOT IN (SELECT id FROM " + Table + ")";
        await ReportingDb.ExecuteAsync(connection, transaction,
            "INSERT INTO " + Table + " " + prefix + ReportingTvPolicy.ForRoots(children, preparedAncestors: true) + "," +
            ReportingCleanupReadiness.ForNodes("n.kind='episode'") +
            " SELECT p.*,r.flags inventory_flags,r.copies inventory_copies,0 candidate" +
            " FROM policy_rows p LEFT JOIN inventory_flags r ON r.id=p.id",
            ct, [.. parameters, ("$keys", keysJson), ("$unknown", ReportingTvPolicy.UnknownMask)]).ConfigureAwait(false);
        await ReportingCleanupOwnership.PrepareAsync(connection, transaction, librariesJson, ownershipBatch, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        // Dispose also runs after cancellation; the connection must never retain another request's decisions.
        await ReportingDb.ExecuteAsync(connection, transaction, "DROP TABLE IF EXISTS " + Table, CancellationToken.None).ConfigureAwait(false);
    }
}
