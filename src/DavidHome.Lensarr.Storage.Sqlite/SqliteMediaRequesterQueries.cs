using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Indexed Seerr request reads with connection-qualified accounts and bounded result pages.</summary>
public sealed class SqliteMediaRequesterQueries : IMediaRequesterQueries
{
    private readonly string connectionString;
    private readonly TimeProvider clock;

    /// <summary>Creates a read-only request query service.</summary>
    /// <param name="path">The initialized application database path.</param>
    /// <param name="clock">The source freshness clock, or the system clock.</param>
    public SqliteMediaRequesterQueries(string path, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 30 }.ToString();
        this.clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public Task<MediaRequesterReport> ReadAsync(string titleKey, ListingRequest request, CancellationToken cancellationToken = default) =>
        ReadCoreAsync(titleKey, null, request, cancellationToken);

    /// <inheritdoc />
    public Task<MediaRequesterReport> ReadScopeAsync(string rootKey, string scopeKey, ListingRequest request, CancellationToken cancellationToken = default) =>
        ReadCoreAsync(rootKey, scopeKey, request, cancellationToken);

    private async Task<MediaRequesterReport> ReadCoreAsync(string titleKey, string? scopeKey, ListingRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(titleKey) || titleKey.Length > 300)
        {
            throw new ReportingException("Title not found.", 404);
        }
        if (request.Days is not null || request.Sort is not null || !string.IsNullOrWhiteSpace(request.Search) || request.MediaServerId is not null)
        {
            throw new ReportingException("Request history uses all retained dates and a fixed newest-first order.");
        }

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var scope = scopeKey is null ? null : await ReportingTvScopeMetadata.RequireAsync(connection, transaction, titleKey, scopeKey, request, cancellationToken).ConfigureAwait(false);
        int? season = scope is null || scope.Key == scope.Root ? null : scope.Item.SeasonNumber ?? -1;
        var cursor = new ListingCursor(request, "requesters:" + titleKey + ":" + scopeKey + ":" + season,
            [new("r.requested", true), new("r.id")], clock.GetUtcNow());
        var title = (await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction,
            "SELECT json FROM reporting_titles WHERE id=$key", cancellationToken, ("$key", titleKey)).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new ReportingException("Title not found.", 404);
        if (title.Kind is not (MediaKind.Movie or MediaKind.Series))
        {
            throw new ReportingException("Request history requires a movie or series root.");
        }
        var sources = await ReportingDb.ReadAsync<Connection>(connection, transaction,
            "SELECT json FROM documents WHERE type='Connection' AND json_extract(json,'$.kind')='seerr' ORDER BY id", cancellationToken).ConfigureAwait(false);
        var settings = (await ReportingDb.ReadAsync<AppSettings>(connection, transaction,
            "SELECT json FROM documents WHERE type='AppSettings' AND id='settings'", cancellationToken).ConfigureAwait(false)).SingleOrDefault() ?? new();
        var tmdb = ProviderIds(title, "tmdb");
        var tvdb = title.Kind == MediaKind.Series ? ProviderIds(title, "tvdb") : [];
        var requests = await ReadPageAsync(connection, transaction, title, request, cursor, tmdb, tvdb, season, cancellationToken).ConfigureAwait(false);
        return new(title.Key, title.Kind, requests,
            [.. sources.Select(source => new MediaRequestSource(source.Id, string.IsNullOrWhiteSpace(source.Name) ? "Seerr" : source.Name,
                source.LastSuccessfulSync, SourceState(source, settings.SyncMinutes, cursor.AsOf)))], tmdb.Length > 0 || tvdb.Length > 0);
    }

    private static string[] ProviderIds(CatalogTitle title, string provider) =>
        [.. title.Sources.Where(source => source.Kind == title.Kind).SelectMany(source => source.ProviderIds)
            .Where(id => id.Key.Equals(provider, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(id.Value))
            .Select(id => id.Value).Distinct(StringComparer.Ordinal)];

    private static RequestImportState SourceState(Connection source, int syncMinutes, DateTimeOffset now)
    {
        if (!source.Enabled)
        {
            return RequestImportState.Disabled;
        }
        if (source.Error is not null || string.IsNullOrWhiteSpace(source.BaseUrl) || string.IsNullOrWhiteSpace(source.SecretCiphertext))
        {
            return RequestImportState.Unavailable;
        }
        if (source.LastSuccessfulSync is null)
        {
            return RequestImportState.NotImported;
        }
        if (source.Warnings.Length > 0)
        {
            return RequestImportState.Incomplete;
        }
        return source.LastSuccessfulSync < now.AddMinutes(-Math.Max(15L, (long)syncMinutes * 2)) ? RequestImportState.Stale : RequestImportState.Current;
    }

    private static async Task<CursorPage<MediaRequester>> ReadPageAsync(SqliteConnection connection, SqliteTransaction transaction,
        CatalogTitle title, ListingRequest request, ListingCursor cursor, string[] tmdb, string[] tvdb, int? season, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $$"""
            WITH matched AS (
              SELECT id,json FROM documents WHERE type='MediaRequest' AND json_extract(json,'$.kind')=$kind
                AND json_extract(json,'$.tmdbId') IN (SELECT value FROM json_each($tmdb))
              UNION
              SELECT id,json FROM documents WHERE type='MediaRequest' AND json_extract(json,'$.kind')=$kind
                AND json_extract(json,'$.tvdbId') IN (SELECT value FROM json_each($tvdb))
            ), requests AS (
              SELECT m.id,m.json,coalesce(julianday(json_extract(m.json,'$.requestedAt')),-1e100) requested
              FROM matched m JOIN documents c ON c.type='Connection' AND c.id=json_extract(m.json,'$.connectionId')
              WHERE json_extract(c.json,'$.kind')='seerr'
                AND ($season IS NULL OR EXISTS(SELECT 1 FROM json_each(m.json,'$.seasons') s WHERE s.value=$season AND s.value>=0))
                AND ($tmdb='[]' OR coalesce(json_extract(m.json,'$.tmdbId'),'')=''
                  OR json_extract(m.json,'$.tmdbId') IN (SELECT value FROM json_each($tmdb)))
                AND ($tvdb='[]' OR coalesce(json_extract(m.json,'$.tvdbId'),'')=''
                  OR json_extract(m.json,'$.tvdbId') IN (SELECT value FROM json_each($tvdb)))
            )
            SELECT r.json,u.json account,p.json person,{{cursor.Columns}} FROM requests r
            LEFT JOIN reporting_accounts a ON a.connection=json_extract(r.json,'$.connectionId')
              AND a.external=json_extract(r.json,'$.externalUserId') AND a.external<>''
            LEFT JOIN documents u ON u.type='ExternalUser' AND u.id=a.account
              AND json_extract(u.json,'$.connectionId')=a.connection AND json_extract(u.json,'$.externalId')=a.external
            LEFT JOIN reporting_people p ON p.id=a.person AND p.visible=1
            WHERE {{cursor.Predicate(command)}}
            ORDER BY {{cursor.OrderBy}} LIMIT $limit
            """;
        command.Parameters.AddWithValue("$season", (object?)season ?? DBNull.Value);
        command.Parameters.AddWithValue("$kind", title.Kind.ToString().ToLowerInvariant());
        command.Parameters.AddWithValue("$tmdb", JsonSerializer.Serialize(tmdb));
        command.Parameters.AddWithValue("$tvdb", JsonSerializer.Serialize(tvdb));
        cursor.AddPeriod(command, request);
        return await SqliteReportingQueries.PageAsync(command, request, cursor, reader =>
        {
            var retained = JsonSerializer.Deserialize<MediaRequest>(reader.GetString(0), ModelJson.Options)!;
            var account = reader["account"] is string accountJson ? JsonSerializer.Deserialize<ExternalUser>(accountJson, ModelJson.Options) : null;
            var person = reader["person"] is string personJson ? JsonSerializer.Deserialize<Person>(personJson, ModelJson.Options) : null;
            var linked = account is not null && person is { MergedIntoId: null } &&
                (account.IdentityResolved || person.NameOverridden) && !ImportedPerson.IsPlaceholderName(person.Name, retained.ExternalUserId);
            var name = linked ? person!.Name : account is { IdentityResolved: true } && !ImportedPerson.IsPlaceholderName(account.Name, retained.ExternalUserId)
                ? account.Name : !ImportedPerson.IsPlaceholderName(retained.RequesterName, retained.ExternalUserId) ? retained.RequesterName : null;
            return new MediaRequester
            {
                Id = retained.Id,
                ConnectionId = retained.ConnectionId,
                PersonId = linked ? person!.Id : null,
                Name = name,
                Identity = linked ? RequesterIdentity.Linked : name is null ? RequesterIdentity.Unavailable : RequesterIdentity.Unmapped,
                RequestedAt = retained.RequestedAt,
                LastObservedAt = retained.LastObservedAt,
                Status = retained.Status switch
                {
                    "1" => "Pending",
                    "2" => "Approved",
                    "3" => "Declined",
                    "4" => "Failed",
                    "5" => "Completed",
                    _ => "Status unavailable"
                },
                Seasons = [.. retained.Seasons.Where(season => season >= 0).Distinct().Order()],
                Is4K = retained.Is4K
            };
        }, ct).ConfigureAwait(false);
    }
}
