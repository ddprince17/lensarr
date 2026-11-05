using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvHistory
{
    internal static async Task<CursorPage<TvSourceChoice>> SourcesAsync(SqliteConnection connection, SqliteTransaction transaction,
        string root, string scope, ListingRequest request, CancellationToken ct)
    {
        await ValidateAsync(connection, transaction, root, scope, request, ct).ConfigureAwait(false);
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        var cursor = ReportingTvCursor.Create(request, "copies:" + root + ":" + scope, [new("connection"), new("season"), new("episode"), new("id")], revision);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $"""
            WITH choices AS (
              SELECT s.*,c.json connection_json FROM reporting_tv_members m JOIN reporting_tv_sources s ON s.id=m.source
              JOIN documents c ON c.type='Connection' AND c.id=s.connection WHERE m.node=$scope
            ) SELECT *,{cursor.Columns} FROM choices WHERE {cursor.Predicate(command)}
              AND ($search='' OR instr(upper(json_extract(json,'$.title')),$search)>0)
            ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$scope", scope);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        var page = await SqliteReportingQueries.PageAsync(command, request, cursor, reader =>
        {
            var source = JsonSerializer.Deserialize<SourceItem>((string)reader["json"], ModelJson.Options)!;
            var server = JsonSerializer.Deserialize<Connection>((string)reader["connection_json"], ModelJson.Options)!;
            return new TvSourceChoice(source.Id, source.ConnectionId, server.Name, server.Kind, source.LibraryId, source.LibraryName,
                source.Title, source.SeasonNumber, source.EpisodeNumber);
        }, ct).ConfigureAwait(false);
        return page with { NextCursor = ReportingTvCursor.Encode(page.NextCursor, revision) };
    }

    internal static async Task<CursorPage<PersonWatchActivity>> ActivityAsync(SqliteConnection connection, SqliteTransaction transaction,
        string root, string scope, string person, ListingRequest request, CancellationToken ct)
    {
        await ValidateAsync(connection, transaction, root, scope, request, ct).ConfigureAwait(false);
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        var cursor = ReportingTvCursor.Create(request, "history:" + root + ":" + scope + ":" + person,
            [new("started", true), new("id")], revision);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $"""
            SELECT e.*,e.started seek0,e.id seek1,s.json source,t.json title_json,
              json_extract(c.json,'$.kind') provider,json_extract(server.json,'$.kind') media_server
            FROM reporting_events e JOIN reporting_tv_sources s ON s.connection=e.server AND s.external=e.item
            JOIN reporting_tv_members m ON m.source=s.id AND m.node=$scope
            JOIN reporting_titles t ON t.id=s.root JOIN documents c ON c.type='Connection' AND c.id=e.connection
            JOIN documents server ON server.type='Connection' AND server.id=e.server
            WHERE e.person=$person AND e.title=$root AND ($all OR e.started>=$since) AND ($source IS NULL OR s.id=$source)
              AND ($server IS NULL OR e.server=$server) AND {cursor.Predicate(command).Replace("started", "e.started", StringComparison.Ordinal).Replace("id", "e.id", StringComparison.Ordinal)}
            ORDER BY e.started DESC,e.id LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$scope", scope);
        command.Parameters.AddWithValue("$person", person);
        command.Parameters.AddWithValue("$root", root);
        command.Parameters.AddWithValue("$source", (object?)request.SourceItemId ?? DBNull.Value);
        var page = await SqliteReportingQueries.PageAsync(command, request, cursor, reader =>
        {
            var play = JsonSerializer.Deserialize<PlayEvent>((string)reader["json"], ModelJson.Options)!;
            var source = JsonSerializer.Deserialize<SourceItem>((string)reader["source"], ModelJson.Options)!;
            var title = JsonSerializer.Deserialize<CatalogTitle>((string)reader["title_json"], ModelJson.Options)!;
            return new PersonWatchActivity
            {
                Id = play.Id,
                TitleKey = source.Available ? title.Key : null,
                SourceItemId = source.Available ? source.Id : null,
                MediaServerConnectionId = play.MediaServerConnectionId,
                Title = source.Title,
                SeriesTitle = source.SeriesTitle ?? title.Title,
                Kind = source.Kind,
                SeasonNumber = source.SeasonNumber ?? play.ContentIdentity?.SeasonNumber,
                EpisodeNumber = source.EpisodeNumber ?? play.ContentIdentity?.EpisodeNumber,
                ProgressPercent = play.ProgressPercent is >= 0 and <= 100 ? play.ProgressPercent : null,
                StartedAt = play.StartedAt,
                Provider = Enum.Parse<ProviderKind>((string)reader["provider"], true),
                MediaServer = Enum.Parse<ProviderKind>((string)reader["media_server"], true),
                Evidence = play.Evidence,
                Qualified = ReportingMetrics.Number(reader, "qualified") > 0,
                WatchTime = SqliteReportingQueries.EventWatch(reader)
            };
        }, ct).ConfigureAwait(false);
        return page with { NextCursor = ReportingTvCursor.Encode(page.NextCursor, revision) };
    }

    private static async Task ValidateAsync(SqliteConnection connection, SqliteTransaction transaction,
        string root, string scope, ListingRequest request, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM reporting_tv_nodes WHERE id=$scope AND root=$root)
              AND ($source IS NULL OR EXISTS(SELECT 1 FROM reporting_tv_members WHERE node=$scope AND source=$source))
            """, ("$scope", scope), ("$root", root), ("$source", request.SourceItemId));
        if (Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false)) == 0 || request.TitleKey is not null && request.TitleKey != root)
        {
            throw new ReportingException("Scope or source copy not found.", 404);
        }
    }
}
