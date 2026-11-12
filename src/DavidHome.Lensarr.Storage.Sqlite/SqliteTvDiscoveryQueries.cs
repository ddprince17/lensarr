using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Indexed global TV/movie discovery with query-bound cursors and bounded direct-hit context.</summary>
/// <param name="path">The initialized reporting database path.</param>
public sealed class SqliteTvDiscoveryQueries(string path) : ITvDiscoveryQueries
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = !string.IsNullOrWhiteSpace(path) ? path : throw new ArgumentException("Provide a database path.", nameof(path)),
        Mode = SqliteOpenMode.ReadOnly
    }.ToString();

    /// <inheritdoc />
    public async Task<TvDiscoveryPage> ReadAsync(string view, ListingRequest request, CleanupPolicy? policy, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingTvDiscovery.ReadAsync(connection, transaction, view, request, policy, ct).ConfigureAwait(false);
    }
}
