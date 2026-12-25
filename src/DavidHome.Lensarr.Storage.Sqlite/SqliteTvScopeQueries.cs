using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Indexed scoped details with complete read membership and independent bounded lazy sections.</summary>
/// <param name="path">The initialized reporting database path.</param>
public sealed class SqliteTvScopeQueries(string path) : ITvScopeQueries
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = !string.IsNullOrWhiteSpace(path) ? path : throw new ArgumentException("Provide a database path.", nameof(path)),
        Mode = SqliteOpenMode.ReadOnly
    }.ToString();

    /// <inheritdoc />
    public async Task<TvScopeOverview> OverviewAsync(string rootKey, string scopeKey, ListingRequest request, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var row = await ReportingTvScopeMetadata.RequireAsync(connection, transaction, rootKey, scopeKey, request, ct).ConfigureAwait(false);
        var cursor = new ListingCursor(request, "scope-overview:" + rootKey + ":" + scopeKey, [new("id")]);
        var metrics = await ReportingTvScopeMetadata.MetricsAsync(connection, transaction, [row], request, null, cursor, ct).ConfigureAwait(false);
        var contexts = await ReportingTvScopeMetadata.ContextAsync(connection, transaction, [row], ct).ConfigureAwait(false);
        var artwork = await ReportingTvArtwork.ReadAsync(connection, transaction, contexts, ct).ConfigureAwait(false);
        return new()
        {
            Scope = row.Context,
            Item = metrics[row.Key],
            Parents = ReportingTvScopeMetadata.Parents(row, contexts),
            Artwork = artwork.GetValueOrDefault(row.Key) ?? new(),
            Capabilities = new() { Viewers = true, Files = true, History = true, RelatedRequests = row.Key == row.Root || row.Item.SeasonNumber is >= 0 }
        };
    }

    /// <inheritdoc />
    public async Task<CursorPage<TitleViewerMetrics>> ViewersAsync(string rootKey, string scopeKey, ListingRequest request, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var row = await ReportingTvScopeMetadata.RequireAsync(connection, transaction, rootKey, scopeKey, request, ct).ConfigureAwait(false);
        return await ReportingTvScopeReaders.ViewersAsync(connection, transaction, row, request, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CursorPage<TvScopeFile>> FilesAsync(string rootKey, string scopeKey, string? connectionId, ListingRequest request, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var row = await ReportingTvScopeMetadata.RequireAsync(connection, transaction, rootKey, scopeKey, request, ct).ConfigureAwait(false);
        return await ReportingTvScopeReaders.FilesAsync(connection, transaction, row, connectionId, request, ct).ConfigureAwait(false);
    }
}
