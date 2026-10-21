using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingViewers
{
    internal static async Task<CursorPage<TitleViewerMetrics>> ReadAsync(string connectionString, string key, ListingRequest request, CancellationToken ct)
    {
        var cursor = new ListingCursor(request, "title-viewers:" + key, [new("recorded", true), new("coalesce(provider,-1)", true), new("id")]);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, "");
        command.CommandText = "WITH " + ReportingSql.ScopedPeriod(" AND title=$title") + $"""
            , stats AS (
              SELECT person,sum(title_plays) plays,sum(native) native,sum(known) known,sum(known_n) known_n,
                sum(runtime) runtime,sum(runtime_n) runtime_n,sum(activity) activity,sum(activity_n) activity_n,sum(missing) missing
              FROM period WHERE title=$title GROUP BY person
            ), counters AS (SELECT person,sum(plays) provider,max(last) last FROM reporting_counters WHERE title=$title GROUP BY person),
            history AS (SELECT person,max(last) last FROM reporting_history_people WHERE title=$title GROUP BY person),
            metrics AS (
              SELECT p.id,p.json,coalesce(s.plays,0) plays,coalesce(s.native,0) native,coalesce(s.plays,0)+coalesce(s.native,0) recorded,
                CASE WHEN $all THEN c.provider END provider,s.known,s.known_n,s.runtime,s.runtime_n,s.activity,s.activity_n,s.missing,
                max(coalesce(h.last,-1e100),coalesce(c.last,-1e100)) last
              FROM reporting_people p LEFT JOIN stats s ON s.person=p.id LEFT JOIN counters c ON c.person=p.id LEFT JOIN history h ON h.person=p.id
            ) SELECT *,{cursor.Columns} FROM metrics WHERE (recorded>0 OR provider>0 OR last>0) AND {cursor.Predicate(command)} ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$title", key);
        return await SqliteReportingQueries.PageAsync(command, request, cursor, reader => new TitleViewerMetrics
        {
            Id = (string)reader["id"],
            Name = JsonSerializer.Deserialize<Person>((string)reader["json"], ModelJson.Options)!.Name,
            Plays = ReportingMetrics.Number(reader, "plays"),
            NativeHistoryPlays = ReportingMetrics.Number(reader, "native"),
            ProviderPlayCount = reader["provider"] is DBNull ? null : ReportingMetrics.Number(reader, "provider"),
            WatchTime = ReportingMetrics.Watch(reader),
            LastPlayedAt = ReportingMetrics.Last(reader, "last")
        }, ct).ConfigureAwait(false);
    }
}
