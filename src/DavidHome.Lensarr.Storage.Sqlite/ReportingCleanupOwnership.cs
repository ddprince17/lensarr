using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Candidate-only ownership vetoes use the same unfiltered effective scope as draft creation.</summary>
internal static class ReportingCleanupOwnership
{
    private const string ScopeMatch = """
        o.root IN (SELECT n.root UNION SELECT value FROM json_each(n.json,'$.aliases'))
        AND (n.level=0 OR o.season IS NULL OR o.season=n.season AND
          (n.kind='season' OR o.episode IS NULL OR o.episode=n.episode))
        """;
    private const string MemberMatch = """
        i.root=n.root AND (n.level=0 OR i.kind='episode' AND i.season=n.season AND (n.kind='season' OR i.episode=n.episode))
        """;

    internal static string Veto => $$"""
        EXISTS(SELECT 1 FROM cleanup_plan_scopes o WHERE {{ScopeMatch}})
        OR EXISTS(SELECT 1 FROM reporting_cleanup_inventory_sources i
          JOIN cleanup_plan_resources r ON r.kind='source' AND r.key=i.id WHERE {{MemberMatch}})
        OR EXISTS(SELECT 1 FROM reporting_cleanup_inventory_sources i
          JOIN reporting_cleanup_inventory_files f ON f.root=i.root AND f.source=i.id
          JOIN cleanup_plan_resources r ON r.kind='file' AND r.key IN (f.asset,f.reference) WHERE {{MemberMatch}})
        """;

    internal static Task PrepareAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct) =>
        ReportingDb.ExecuteAsync(connection, transaction, $$"""
            UPDATE temp.prepared_cleanup_rows AS n SET safety_flags=safety_flags
              | CASE WHEN coalesce((SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1),0)=0 THEN 32 ELSE 0 END
              | CASE WHEN {{Veto}} THEN 16 ELSE 0 END;
            """, ct);

    internal static string Matches => $$"""
        WITH selected AS MATERIALIZED(SELECT * FROM reporting_tv_discovery WHERE id IN (SELECT value FROM json_each($keys))),
            matches AS (
              SELECT n.id item,o.batch,o.name FROM selected n JOIN cleanup_plan_scopes o ON {{ScopeMatch}}
              UNION SELECT n.id,r.batch,o.name FROM selected n
                JOIN reporting_cleanup_inventory_sources i ON {{MemberMatch}}
                JOIN cleanup_plan_resources r ON r.kind='source' AND r.key=i.id
                JOIN cleanup_plan_scopes o ON o.batch=r.batch AND o.item=r.item
              UNION SELECT n.id,r.batch,o.name FROM selected n
                JOIN reporting_cleanup_inventory_sources i ON {{MemberMatch}}
                JOIN reporting_cleanup_inventory_files f ON f.root=i.root AND f.source=i.id
                JOIN cleanup_plan_resources r ON r.kind='file' AND r.key IN (f.asset,f.reference)
                JOIN cleanup_plan_scopes o ON o.batch=r.batch AND o.item=r.item
            )
        """;

    internal static async Task<Dictionary<string, CleanupPlanConflict>> ReadAsync(SqliteConnection connection,
        SqliteTransaction transaction, string[] keys, CancellationToken ct)
    {
        var result = new Dictionary<string, CleanupPlanConflict>(StringComparer.Ordinal);
        if (keys.Length == 0)
        {
            return result;
        }
        await using var ready = ReportingDb.Command(connection, transaction, "SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1");
        if (Convert.ToInt32(await ready.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0) != 1)
        {
            return keys.ToDictionary(key => key, key => new CleanupPlanConflict(key, null, null, 0, false));
        }
        await using var command = ReportingDb.Command(connection, transaction, Matches + """
            , counts AS(SELECT item,min(batch) batch,count(DISTINCT batch) count FROM matches GROUP BY item)
            SELECT c.item,c.batch,min(m.name),c.count FROM counts c JOIN matches m ON m.item=c.item AND m.batch=c.batch
            GROUP BY c.item,c.batch,c.count ORDER BY c.item
            """, ("$keys", JsonSerializer.Serialize(keys)));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(reader.GetString(0), new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), true));
        }
        return result;
    }
}
