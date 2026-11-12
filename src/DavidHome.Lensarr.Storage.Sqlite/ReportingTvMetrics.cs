using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvMetrics
{
    // Drive each retained-period branch from exact indexed media-server items, rather than
    // testing a correlated membership predicate against every unrelated history row.
    internal const string SourcePeriod = """
        period AS MATERIALIZED (
          SELECT t.* FROM chosen c CROSS JOIN reporting_totals t
            WHERE t.server=c.connection AND t.item=c.external AND $all AND ($server IS NULL OR t.server=$server)
          UNION ALL
          SELECT t.* FROM chosen c CROSS JOIN reporting_daily t
            WHERE t.server=c.connection AND t.item=c.external AND NOT $all AND t.day>$day AND ($server IS NULL OR t.server=$server)
          UNION ALL
          SELECT t.server,t.item,coalesce(t.person,''),coalesce(t.title,''),t.day,count(*),sum(t.qualified),sum(t.title_qualified),
            sum(t.evidence='nativehistory'),sum(t.completions),sum(t.known),count(t.known),sum(t.runtime),count(t.runtime),
            sum(t.activity),count(t.activity),sum(t.missing),max(t.started)
          FROM chosen c CROSS JOIN reporting_events t
            WHERE t.server=c.connection AND t.item=c.external AND NOT $all AND t.day=$day AND t.started>=$since AND ($server IS NULL OR t.server=$server)
            GROUP BY t.server,t.item,t.person,t.title,t.day
        )
        """;

    internal static async Task<Dictionary<string, TitleMetrics>> ReadAsync(SqliteConnection connection, SqliteTransaction transaction,
        string[] nodes, ListingRequest request, CleanupPolicy? policy, ListingCursor cursor, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, """
            WITH chosen AS MATERIALIZED (
              SELECT m.node,s.* FROM json_each($nodes) n JOIN reporting_tv_members m ON m.node=n.value
              JOIN reporting_tv_sources s ON s.id=m.source
              WHERE ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries)))
                AND ($server IS NULL OR s.connection=$server)
                AND ($source IS NULL OR s.id=$source)
            ), period AS MATERIALIZED (
              SELECT c.node,t.* FROM chosen c CROSS JOIN reporting_totals t WHERE t.server=c.connection AND t.item=c.external AND $all
              UNION ALL
              SELECT c.node,t.* FROM chosen c CROSS JOIN reporting_daily t WHERE t.server=c.connection AND t.item=c.external AND NOT $all AND t.day>$day
              UNION ALL
              SELECT c.node,t.server,t.item,coalesce(t.person,''),coalesce(t.title,''),t.day,count(*),sum(t.qualified),sum(t.title_qualified),
                sum(t.evidence='nativehistory'),sum(t.completions),sum(t.known),count(t.known),sum(t.runtime),count(t.runtime),
                sum(t.activity),count(t.activity),sum(t.missing),max(t.started)
              FROM chosen c CROSS JOIN reporting_events t
              WHERE t.server=c.connection AND t.item=c.external AND NOT $all AND t.day=$day AND t.started>=$since GROUP BY c.node,t.server,t.item,t.person,t.title,t.day
            ), stats AS (
              SELECT node,sum(title_plays) plays,sum(native) native,sum(completions) completions,
                sum(known) known,sum(known_n) known_n,sum(runtime) runtime,sum(runtime_n) runtime_n,
                sum(activity) activity,sum(activity_n) activity_n,sum(missing) missing,
                count(DISTINCT CASE WHEN person<>'' AND (title_plays>0 OR native>0) THEN person END) viewers FROM period GROUP BY node
            ), facts AS (
              SELECT node,sum(provider) provider,max(last) last,max(resume) resume FROM chosen GROUP BY node
            ), assets AS (
              SELECT c.node,f.asset,max(f.size) size FROM chosen c JOIN reporting_tv_files f ON f.source=c.id GROUP BY c.node,f.asset
            ), sizes AS (SELECT node,CASE WHEN count(*)=count(size) THEN sum(size) END size FROM assets GROUP BY node)
            SELECT n.value node,s.*,f.provider,f.last,f.resume,z.size FROM json_each($nodes) n
            LEFT JOIN stats s ON s.node=n.value LEFT JOIN facts f ON f.node=n.value LEFT JOIN sizes z ON z.node=n.value
            """, ("$nodes", JsonSerializer.Serialize(nodes)), ("$libraries", JsonSerializer.Serialize(policy?.LibraryIds ?? [])));
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$source", (object?)request.SourceItemId ?? DBNull.Value);
        var metrics = new Dictionary<string, TitleMetrics>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            metrics.Add(reader.GetString(0), new()
            {
                Plays = ReportingMetrics.Number(reader, "plays"),
                NativeHistoryPlays = ReportingMetrics.Number(reader, "native"),
                ProviderPlayCount = request.Days is null && reader["provider"] is not DBNull ? ReportingMetrics.Number(reader, "provider") : null,
                WatchTime = ReportingMetrics.Watch(reader),
                UniqueViewers = ReportingMetrics.Number(reader, "viewers"),
                Completions = ReportingMetrics.Number(reader, "completions"),
                LastPlayedAt = ReportingMetrics.Last(reader, "last"),
                HasResumePosition = ReportingMetrics.Number(reader, "resume") > 0,
                Item = new() { EstimatedBytes = reader["size"] is DBNull ? null : Convert.ToInt64(reader["size"]) }
            });
        }
        return metrics;
    }
}
