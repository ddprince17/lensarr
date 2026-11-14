using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Expands canonical changes into the history partitions whose selection or calculations can change.</summary>
internal static class ReportingHistoryInvalidation
{
    internal static async Task ExpandAsync(SqliteConnection connection, SqliteTransaction transaction, ReportingChanges changes, CancellationToken ct)
    {
        if (changes.AllEvents)
        {
            return;
        }
        foreach (var server in changes.HistoryServers)
        {
            await AddAsync(connection, transaction, changes, """
                SELECT server,item FROM reporting_events WHERE server=$server
                UNION SELECT json_extract(json,'$.mediaServerConnectionId'),json_extract(json,'$.externalItemId')
                FROM documents WHERE type='PlayEvent' AND json_extract(json,'$.mediaServerConnectionId')=$server
                """, true, ct, ("$server", server)).ConfigureAwait(false);
        }
        if (changes.IdentityIds.Count > 0)
        {
            await AddAsync(connection, transaction, changes, """
                SELECT server,item FROM reporting_events WHERE title IN (SELECT value FROM json_each($titles))
                UNION SELECT i.connection,i.external FROM reporting_items i JOIN documents e
                  ON e.type='PlayEvent' AND json_extract(e.json,'$.mediaServerConnectionId')=i.connection
                    AND json_extract(e.json,'$.externalItemId')=i.external
                  WHERE i.title IN (SELECT value FROM json_each($titles))
                UNION SELECT json_extract(e.json,'$.mediaServerConnectionId'),json_extract(e.json,'$.externalItemId')
                  FROM reporting_membership m CROSS JOIN documents e
                  WHERE m.title IN (SELECT value FROM json_each($titles))
                    AND NOT EXISTS(SELECT 1 FROM documents s WHERE s.type='SourceItem' AND s.id=m.source)
                    AND e.type='PlayEvent' AND m.source=reporting_key(json_extract(e.json,'$.mediaServerConnectionId'),json_extract(e.json,'$.externalItemId'))
                """, true, ct, ("$titles", JsonSerializer.Serialize(changes.IdentityIds))).ConfigureAwait(false);
        }
        foreach (var window in changes.CoverageWindows)
        {
            // Only finalized observations crossing this upper coverage edge can change
            // selection. Jellyfin always retains nonoverlapping observations regardless
            // of the detailed-history coverage window (SelectedPartition's $jellyfin branch).
            await AddAsync(connection, transaction, changes, """
                SELECT DISTINCT json_extract(json,'$.mediaServerConnectionId'),json_extract(json,'$.externalItemId')
                FROM documents WHERE type='PlayEvent' AND json_extract(json,'$.mediaServerConnectionId')=$server
                  AND json_extract(json,'$.evidence')='observedSession' AND coalesce(json_extract(json,'$.finalized'),1)<>0
                  AND coalesce(julianday(json_extract(json,'$.endedAt')),julianday(json_extract(json,'$.startedAt')))
                    > min(julianday($before),julianday($after))
                  AND coalesce(julianday(json_extract(json,'$.endedAt')),julianday(json_extract(json,'$.startedAt')))
                    <= max(julianday($before),julianday($after))
                  AND EXISTS(SELECT 1 FROM documents c WHERE c.type='Connection' AND c.id=$server AND json_extract(c.json,'$.kind')<>'jellyfin')
                """, false, ct, ("$server", window.Server), ("$before", window.Before), ("$after", window.After)).ConfigureAwait(false);
        }
    }

    private static async Task AddAsync(SqliteConnection connection, SqliteTransaction transaction, ReportingChanges changes,
        string sql, bool force, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = ReportingDb.Command(connection, transaction, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var partition = (reader.GetString(0), reader.GetString(1));
            changes.Partitions.Add(partition);
            if (force)
            {
                changes.ForcePartitions.Add(partition);
            }
        }
    }
}
