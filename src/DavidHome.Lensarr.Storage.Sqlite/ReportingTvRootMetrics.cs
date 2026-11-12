using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvRootMetrics
{
    internal static async Task<Dictionary<string, TitleMetrics>> ReadAsync(SqliteConnection connection, SqliteTransaction transaction,
        CatalogTitle[] roots, ListingRequest request, ListingCursor cursor, CancellationToken ct, CleanupPolicy? policy = null)
    {
        var scoped = request.SourceItemId is not null || policy?.LibraryIds is { Length: > 0 };
        var filter = scoped ? SourceFilter("t") : "";
        await using var command = ReportingDb.Command(connection, transaction, $"""
            WITH wanted AS MATERIALIZED (SELECT value id FROM json_each($roots)), period AS MATERIALIZED (
              SELECT t.* FROM wanted w CROSS JOIN reporting_totals t WHERE t.title=w.id AND $all AND ($server IS NULL OR t.server=$server) {filter}
              UNION ALL
              SELECT t.* FROM wanted w CROSS JOIN reporting_daily t WHERE t.title=w.id AND NOT $all AND t.day>$day AND ($server IS NULL OR t.server=$server) {filter}
              UNION ALL
              SELECT t.server,t.item,coalesce(t.person,''),coalesce(t.title,''),t.day,count(*),sum(t.qualified),sum(t.title_qualified),
                sum(t.evidence='nativehistory'),sum(t.completions),sum(t.known),count(t.known),sum(t.runtime),count(t.runtime),
                sum(t.activity),count(t.activity),sum(t.missing),max(t.started)
              FROM wanted w CROSS JOIN reporting_events t WHERE t.title=w.id AND NOT $all AND t.day=$day AND t.started>=$since
                AND ($server IS NULL OR t.server=$server) {filter} GROUP BY t.server,t.item,t.person,t.title,t.day
            ), stats AS (
              SELECT title,sum(title_plays) plays,sum(native) native,sum(completions) completions,
                sum(known) known,sum(known_n) known_n,sum(runtime) runtime,sum(runtime_n) runtime_n,
                sum(activity) activity,sum(activity_n) activity_n,sum(missing) missing,
                count(DISTINCT CASE WHEN person<>'' AND (title_plays>0 OR native>0) THEN person END) viewers FROM period GROUP BY title
            ), counters AS (
              SELECT c.title,sum(c.plays) provider,max(c.last) last,max(c.resume) resume FROM wanted w CROSS JOIN reporting_counters c
              WHERE c.title=w.id AND ($server IS NULL OR c.connection=$server) {(scoped ? SourceFilter("c") : "")} GROUP BY c.title
            ), history AS (SELECT h.title,max(h.last) last FROM wanted w CROSS JOIN reporting_history h
              WHERE h.title=w.id AND ($server IS NULL OR h.server=$server) {(scoped ? SourceFilter("h") : "")} GROUP BY h.title), assets AS (
              SELECT f.root,f.asset,max(f.size) size FROM wanted w CROSS JOIN reporting_tv_files f
              JOIN reporting_tv_sources source ON source.id=f.source WHERE f.root=w.id AND ($server IS NULL OR source.connection=$server)
                AND ($source IS NULL OR source.id=$source) AND ($libraries='[]' OR source.library IN (SELECT value FROM json_each($libraries)))
              GROUP BY f.root,f.asset
            ), sizes AS (SELECT root,CASE WHEN count(*)=count(size) THEN sum(size) END size FROM assets GROUP BY root)
            SELECT w.id,s.*,CASE WHEN $all THEN c.provider END provider,c.resume,
              max(coalesce(h.last,-1e100),coalesce(c.last,-1e100)) last,z.size scoped_size
            FROM wanted w LEFT JOIN stats s ON s.title=w.id LEFT JOIN counters c ON c.title=w.id LEFT JOIN history h ON h.title=w.id
            LEFT JOIN sizes z ON z.root=w.id
            """, ("$roots", JsonSerializer.Serialize(roots.Select(root => root.Key))));
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$source", (object?)request.SourceItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("$libraries", JsonSerializer.Serialize(policy?.LibraryIds ?? []));
        var map = roots.ToDictionary(root => root.Key);
        var result = new Dictionary<string, TitleMetrics>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var id = reader.GetString(0);
            result[id] = new()
            {
                Item = request.SourceItemId is null && request.MediaServerId is null && policy?.LibraryIds is not { Length: > 0 } ? map[id] :
                    map[id] with { EstimatedBytes = reader["scoped_size"] is DBNull ? null : Convert.ToInt64(reader["scoped_size"]) },
                Plays = ReportingMetrics.Number(reader, "plays"),
                NativeHistoryPlays = ReportingMetrics.Number(reader, "native"),
                ProviderPlayCount = reader["provider"] is DBNull ? null : ReportingMetrics.Number(reader, "provider"),
                WatchTime = ReportingMetrics.Watch(reader),
                UniqueViewers = ReportingMetrics.Number(reader, "viewers"),
                Completions = ReportingMetrics.Number(reader, "completions"),
                LastPlayedAt = ReportingMetrics.Last(reader, "last"),
                HasResumePosition = ReportingMetrics.Number(reader, "resume") > 0
            };
        }
        return result;
    }

    private static string SourceFilter(string alias) => $"""
        AND (($source IS NULL AND $libraries='[]') OR EXISTS(
          SELECT 1 FROM (SELECT id,root,connection,external,library FROM reporting_tv_sources UNION SELECT * FROM reporting_tv_root_sources UNION SELECT * FROM reporting_tv_history_sources) source
          WHERE source.root=w.id AND {(alias == "c" ? "EXISTS(SELECT 1 FROM reporting_tv_counter_sources mapping WHERE mapping.id=c.id AND mapping.connection=source.connection AND mapping.item=source.external)" : $"source.connection={alias}.server AND source.external={alias}.item")}
            AND ($source IS NULL OR source.id=$source)
            AND ($libraries='[]' OR source.library IN (SELECT value FROM json_each($libraries)))))
        """;
}
