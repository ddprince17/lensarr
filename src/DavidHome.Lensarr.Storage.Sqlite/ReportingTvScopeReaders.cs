using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvScopeReaders
{
    internal const string Chosen = """
        chosen AS MATERIALIZED (
          SELECT i.connection,i.external FROM reporting_items i WHERE i.title=$root
            AND ($scope=$root OR EXISTS(SELECT 1 FROM reporting_tv_members m WHERE m.node=$scope AND m.source=i.id))
            AND ($source IS NULL OR i.id=$source) AND ($server IS NULL OR i.connection=$server)
        )
        """;

    internal static async Task<CursorPage<TitleViewerMetrics>> ViewersAsync(SqliteConnection connection, SqliteTransaction transaction,
        TvScopeRow row, ListingRequest request, CancellationToken ct)
    {
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        var cursor = ReportingTvCursor.Create(request, "scope-viewers:" + row.Root + ":" + row.Key,
            [new("recorded", true), new("coalesce(provider,-1)", true), new("id")], revision);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = "WITH " + Chosen + "," + ReportingTvMetrics.SourcePeriod + $"""
            , stats AS (
              SELECT person,sum(title_plays) plays,sum(native) native,sum(known) known,sum(known_n) known_n,
                sum(runtime) runtime,sum(runtime_n) runtime_n,sum(activity) activity,sum(activity_n) activity_n,sum(missing) missing
              FROM period GROUP BY person
            ), counters AS (
              SELECT t.person,sum(t.plays) provider FROM chosen c CROSS JOIN reporting_counters t
              WHERE t.connection=c.connection AND EXISTS(SELECT 1 FROM reporting_tv_counter_sources mapping WHERE mapping.id=t.id AND mapping.connection=c.connection AND mapping.item=c.external) GROUP BY t.person
            ), history AS (
              SELECT h.person,max(h.last) last FROM chosen c CROSS JOIN reporting_history_people h
              WHERE h.server=c.connection AND h.item=c.external GROUP BY h.person
            ), viewers AS (
              SELECT p.id,p.json,p.visible,coalesce(s.plays,0) plays,coalesce(s.native,0) native,coalesce(s.plays,0)+coalesce(s.native,0) recorded,
                CASE WHEN $all THEN c.provider END provider,s.known,s.known_n,s.runtime,s.runtime_n,s.activity,s.activity_n,s.missing,h.last
              FROM reporting_people p JOIN stats s ON s.person=p.id LEFT JOIN counters c ON c.person=p.id LEFT JOIN history h ON h.person=p.id
            ) SELECT *,{cursor.Columns} FROM viewers WHERE visible=1 AND recorded>0 AND {cursor.Predicate(command)} ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$root", row.Root);
        command.Parameters.AddWithValue("$scope", row.Key);
        command.Parameters.AddWithValue("$source", (object?)request.SourceItemId ?? DBNull.Value);
        var page = await SqliteReportingQueries.PageAsync(command, request, cursor, reader => new TitleViewerMetrics
        {
            Id = (string)reader["id"],
            Name = JsonSerializer.Deserialize<Person>((string)reader["json"], ModelJson.Options)!.Name,
            Plays = ReportingMetrics.Number(reader, "plays"),
            NativeHistoryPlays = ReportingMetrics.Number(reader, "native"),
            ProviderPlayCount = reader["provider"] is DBNull ? null : ReportingMetrics.Number(reader, "provider"),
            WatchTime = ReportingMetrics.Watch(reader),
            LastPlayedAt = ReportingMetrics.Last(reader, "last")
        }, ct).ConfigureAwait(false);
        return page with { NextCursor = ReportingTvCursor.Encode(page.NextCursor, revision) };
    }

    internal static async Task<CursorPage<TvScopeFile>> FilesAsync(SqliteConnection connection, SqliteTransaction transaction,
        TvScopeRow row, string? connectionId, ListingRequest request, CancellationToken ct)
    {
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        var cursor = ReportingTvCursor.Create(request, "scope-files:" + row.Root + ":" + row.Key + ":" + connectionId,
            [new("source"), new("file_index")], revision);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $"""
            WITH candidates AS (
              SELECT f.source,f.file_index,f.asset FROM reporting_tv_files f JOIN reporting_tv_sources s ON s.id=f.source
              WHERE f.root=$root AND ($scope=$root OR EXISTS(SELECT 1 FROM reporting_tv_members m WHERE m.node=$scope AND m.source=f.source))
                AND ($source IS NULL OR f.source=$source) AND ($connection IS NULL OR s.connection=$connection)
                AND ($server IS NULL OR s.connection=$server)
            ), selected AS (
              SELECT *,{cursor.Columns} FROM candidates WHERE {cursor.Predicate(command)} ORDER BY {cursor.OrderBy} LIMIT $limit
            )
            SELECT p.*,s.connection,json_extract(s.json,'$.libraryId') library,s.season,s.episode,
              json_extract(d.json,'$.files['||p.file_index||']') file_json
            FROM selected p JOIN reporting_tv_sources s ON s.id=p.source JOIN documents d ON d.type='SourceItem' AND d.id=p.source
            ORDER BY p.source,p.file_index
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$root", row.Root);
        command.Parameters.AddWithValue("$scope", row.Key);
        command.Parameters.AddWithValue("$source", (object?)request.SourceItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("$connection", (object?)connectionId ?? DBNull.Value);
        var page = await SqliteReportingQueries.PageAsync(command, request, cursor, reader => new TvScopeFile((string)reader["source"],
            (string)reader["connection"], (string)reader["library"], Convert.ToInt32(reader["season"]) < 0 ? null : Convert.ToInt32(reader["season"]),
            Convert.ToInt32(reader["episode"]) < 0 ? null : Convert.ToInt32(reader["episode"]),
            Identity.For("tv-file-asset", (string)reader["asset"]),
            JsonSerializer.Deserialize<MediaFile>((string)reader["file_json"], ModelJson.Options)!), ct).ConfigureAwait(false);
        return page with { NextCursor = ReportingTvCursor.Encode(page.NextCursor, revision) };
    }
}
