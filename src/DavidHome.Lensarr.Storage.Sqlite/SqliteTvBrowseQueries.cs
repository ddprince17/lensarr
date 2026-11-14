using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Indexed bounded TV browse and explicit finite-scope review over one consistent read transaction.</summary>
/// <param name="path">The initialized application database path.</param>
public sealed class SqliteTvBrowseQueries(string path) : ITvBrowseQueries
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = !string.IsNullOrWhiteSpace(path) ? path : throw new ArgumentException("Provide a database path.", nameof(path)),
        Mode = SqliteOpenMode.ReadOnly
    }.ToString();

    /// <inheritdoc />
    public async Task<TvBrowsePage> ReadAsync(string view, string? season, ListingRequest request, CleanupPolicy? policy, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingTvBrowse.ReadAsync(connection, transaction, view, season, request, policy, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<TvScopeReview> ReviewAsync(string rootKey, string scopeKey, string revision, CleanupPolicy policy, CancellationToken ct)
    {
        CleanupService.Validate(policy);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var current = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        if (revision != current)
        {
            throw new ReportingException("The library changed. Reload this list before selecting this scope.", 409);
        }
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT n.kind,n.season,n.episode,count(s.id) copies,min(s.season>=0 AND s.episode>0) known
            FROM reporting_tv_nodes n JOIN reporting_tv_members m ON m.node=n.id JOIN reporting_tv_sources s ON s.id=m.source
            WHERE n.id=$scope AND n.root=$root AND ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries)))
            GROUP BY n.id
            """, ("$scope", scopeKey), ("$root", rootKey), ("$libraries", JsonSerializer.Serialize(policy.LibraryIds)));
        string kind;
        int season;
        int episode;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new ReportingException("Scope not found.", 404);
            }
            if (reader.GetInt32(3) > CleanupScopes.EpisodeLimit || reader.GetInt32(4) == 0)
            {
                throw new ReportingException("This scope has unknown numbering or exceeds 200 source items. Choose a smaller verified episode selection.", 409);
            }
            kind = reader.GetString(0);
            season = reader.GetInt32(1);
            episode = reader.GetInt32(2);
        }
        var exact = kind == "episode" ? season + ":" + episode : season.ToString(CultureInfo.InvariantCulture);
        var page = await SqliteTvHierarchyQueries.ReadPageAsync(connection, transaction, rootKey, season, kind == "episode",
            new() { PageSize = 1, ShowBlocked = true }, policy, ct, exact).ConfigureAwait(false);
        var node = page.Items.SingleOrDefault() ?? throw new ReportingException("Scope not found.", 404);
        return new(node, current);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<CursorPage<TvSourceChoice>> SourcesAsync(string rootKey, string scopeKey, ListingRequest request, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingTvHistory.SourcesAsync(connection, transaction, rootKey, scopeKey, request, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CursorPage<PersonWatchActivity>> ActivityAsync(string rootKey, string scopeKey, string personId, ListingRequest request, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        if (rootKey == scopeKey)
        {
            await ReportingTvScopeMetadata.RequireAsync(connection, transaction, rootKey, scopeKey, request, ct).ConfigureAwait(false);
            return await new SqliteReportingQueries(path).ActivityAsync(personId, request with { TitleKey = rootKey }, ct).ConfigureAwait(false);
        }
        return await ReportingTvHistory.ActivityAsync(connection, transaction, rootKey, scopeKey, personId, request, ct).ConfigureAwait(false);
    }
    /// <inheritdoc />
    public async Task<CursorPage<MediaHistoryRecord>> HistoryAsync(string rootKey, string scopeKey, ListingRequest request, string? authorizedPersonId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingMediaHistory.ReadAsync(connection, transaction, rootKey, scopeKey, request, authorizedPersonId, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CursorPage<TvScopeContext>> SeasonsAsync(string rootKey, ListingRequest request, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var row = await ReportingTvScopeMetadata.RequireAsync(connection, transaction, rootKey, rootKey, request, ct).ConfigureAwait(false);
        if (row.Kind != "series")
        {
            throw new ReportingException("Season filters require a master series.");
        }
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        var cursor = ReportingTvCursor.Create(request, "history-seasons:" + rootKey, [new("season"), new("id")], revision);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $"SELECT *,{cursor.Columns} FROM reporting_tv_discovery WHERE root=$root AND kind='season' AND {cursor.Predicate(command)} ORDER BY {cursor.OrderBy} LIMIT $limit";
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$root", rootKey);
        var page = await SqliteReportingQueries.PageAsync(command, request, cursor, reader => ReportingTvScopeMetadata.Read(reader).Context, ct).ConfigureAwait(false);
        return page with { NextCursor = ReportingTvCursor.Encode(page.NextCursor, revision) };
    }
}
