using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingMediaHistory
{
    internal static async Task<CursorPage<MediaHistoryRecord>> ReadAsync(SqliteConnection connection, SqliteTransaction transaction,
        string root, string scope, ListingRequest request, string? authorizedPerson, CancellationToken ct)
    {
        var row = await ReportingTvScopeMetadata.RequireAsync(connection, transaction, root, scope, request, ct).ConfigureAwait(false);
        var effectiveScope = scope;
        if (request.SeasonScopeKey is { Length: > 0 } season)
        {
            if (scope != root || row.Kind != "series")
            {
                throw new ReportingException("Season filters require a master series.");
            }
            var selected = await ReportingTvScopeMetadata.RequireAsync(connection, transaction, root, season, request, ct).ConfigureAwait(false);
            if (selected.Kind != "season")
            {
                throw new ReportingException("Choose a season from this series.");
            }
            effectiveScope = season;
        }
        request = request with { PageSize = Math.Min(request.PageSize, 4) };
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        var cursor = ReportingTvCursor.Create(request,
            "media-history:" + JsonSerializer.Serialize(new[] { root, scope, effectiveScope, authorizedPerson }, ModelJson.Options),
            [new("e.started", true), new("e.id")], revision);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $"""
            SELECT e.*,{cursor.Columns},s.json source,t.json title_json,coalesce(nullif(json_extract(p.json,'$.name'),''),nullif(json_extract(u.json,'$.name'),''),'Unknown viewer') person_name,
              json_extract(c.json,'$.kind') provider,json_extract(server.json,'$.kind') media_server,
              json_extract(server.json,'$.name') connection_name
            FROM reporting_events e
            LEFT JOIN reporting_tv_sources s ON s.connection=e.server AND s.external=e.item AND s.root=$root
            LEFT JOIN reporting_titles t ON t.id=e.title
            LEFT JOIN reporting_people p ON p.id=e.person
            LEFT JOIN reporting_accounts a ON a.connection=e.connection AND a.external=json_extract(e.json,'$.externalUserId')
            LEFT JOIN documents u ON u.type='ExternalUser' AND u.id=a.account
            JOIN documents c ON c.type='Connection' AND c.id=e.connection
            JOIN documents server ON server.type='Connection' AND server.id=e.server
            WHERE e.title=$root
              AND ($scope=$root OR EXISTS(SELECT 1 FROM reporting_tv_members m WHERE m.node=$scope AND m.source=s.id))
              AND ($authorized IS NULL OR e.person=$authorized)
              AND ($person IS NULL OR e.person=$person)
              AND ($viewer='' OR instr(upper(coalesce(nullif(json_extract(p.json,'$.name'),''),nullif(json_extract(u.json,'$.name'),''),'Unknown viewer')),$viewer)>0)
              AND ($source IS NULL OR s.id=$source) AND ($server IS NULL OR e.server=$server)
              AND ($all OR e.started>=$since) AND {cursor.Predicate(command)}
            ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$root", root);
        command.Parameters.AddWithValue("$scope", effectiveScope);
        command.Parameters.AddWithValue("$authorized", (object?)authorizedPerson ?? DBNull.Value);
        command.Parameters.AddWithValue("$person", (object?)request.PersonId ?? DBNull.Value);
        command.Parameters.AddWithValue("$viewer", request.Viewer?.Trim().ToUpperInvariant() ?? "");
        command.Parameters.AddWithValue("$source", (object?)request.SourceItemId ?? DBNull.Value);
        var page = await SqliteReportingQueries.PageAsync(command, request, cursor, reader =>
        {
            var play = JsonSerializer.Deserialize<PlayEvent>((string)reader["json"], ModelJson.Options)!;
            var source = reader["source"] is string json ? JsonSerializer.Deserialize<SourceItem>(json, ModelJson.Options) : null;
            var title = reader["title_json"] is string titleJson ? JsonSerializer.Deserialize<CatalogTitle>(titleJson, ModelJson.Options) : null;
            var historical = play.ContentIdentity;
            var episode = (source?.Kind ?? historical?.Kind) == MediaKind.Episode;
            return new MediaHistoryRecord
            {
                Id = play.Id,
                SeriesKey = episode ? root : null,
                SeriesTitle = episode ? source?.SeriesTitle ?? historical?.SeriesTitle ?? title?.Title : null,
                SourceItemId = source is { Available: true } ? source.Id : null,
                MediaServerConnectionId = play.MediaServerConnectionId,
                Title = source?.Title ?? (historical?.Title is { Length: > 0 } label ? label : play.Title) ?? title?.Title ?? "Unavailable title",
                PersonId = reader["person"] as string,
                PersonName = reader["person_name"] as string ?? "Unknown viewer",
                ConnectionName = reader["connection_name"] as string ?? "Unavailable connection",
                MediaServer = Enum.Parse<ProviderKind>((string)reader["media_server"], true),
                Provider = Enum.Parse<ProviderKind>((string)reader["provider"], true),
                Evidence = play.Evidence,
                StartedAt = play.StartedAt,
                ProgressPercent = play.ProgressPercent is >= 0 and <= 100 ? play.ProgressPercent : null,
                SeasonNumber = episode ? source?.SeasonNumber ?? historical?.SeasonNumber : null,
                EpisodeNumber = episode ? source?.EpisodeNumber ?? historical?.EpisodeNumber : null,
                Qualified = ReportingMetrics.Number(reader, "qualified") > 0,
                WatchTime = SqliteReportingQueries.EventWatch(reader)
            };
        }, ct).ConfigureAwait(false);
        return page with { NextCursor = ReportingTvCursor.Encode(page.NextCursor, revision) };
    }
}
