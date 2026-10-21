using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingPeopleDetails
{
    internal static async Task<CursorPersonActivityReport> ReadAsync(SqliteReportingQueries queries, string connectionString,
        string personId, ListingRequest request, CancellationToken ct)
    {
        var person = (await queries.PeopleAsync(new()
        {
            Days = request.Days,
            PageSize = 1
        }, personId, ct).ConfigureAwait(false)).Items.SingleOrDefault()
            ?? throw new ReportingException("Person not found.", 404);
        var history = await queries.ActivityAsync(personId, request, ct).ConfigureAwait(false);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, null, "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        var map = connections.ToDictionary(c => c.Id);
        var ids = person.Accounts.Where(account => map.TryGetValue(account.ConnectionId, out var c) && c.Enabled)
            .Select(account => map[account.ConnectionId]).Select(c => c.Kind is ProviderKind.Plex or ProviderKind.Jellyfin ? c.Id : c.MediaServerConnectionId)
            .OfType<string>().ToHashSet();
        foreach (var id in await ReportingDb.KeysAsync(connection, null,
            "SELECT DISTINCT server FROM reporting_daily WHERE person=$person", ct, ("$person", personId)).ConfigureAwait(false))
        {
            ids.Add(id);
        }

        var sources = new List<PersonActivitySource>();
        foreach (var server in connections.Where(c => c.Enabled && ids.Contains(c.Id) && c.Kind is ProviderKind.Plex or ProviderKind.Jellyfin).OrderBy(c => c.Name))
        {
            var scoped = (await queries.PeopleAsync(new()
            {
                Days = request.Days,
                PageSize = 1,
                MediaServerId = server.Id
            }, personId, ct).ConfigureAwait(false)).Items.Single();
            var providers = await ReportingDb.KeysAsync(connection, null, """
                SELECT DISTINCT json_extract(c.json,'$.kind') FROM reporting_events e JOIN documents c ON c.type='Connection' AND c.id=e.connection
                WHERE e.person=$person AND e.server=$server AND ($since IS NULL OR e.started>=$since)
                """, ct, ("$person", personId), ("$server", server.Id), ("$since", request.Days is { } days ? ReportingDb.Date(DateTimeOffset.UtcNow.AddDays(-days)) : null)).ConfigureAwait(false);
            sources.Add(new()
            {
                ConnectionId = server.Id,
                Name = server.Name,
                Provider = server.Kind,
                RecordedPlays = scoped.RecordedPlays,
                WatchTime = scoped.WatchTime,
                LastSuccessfulSync = server.LastSuccessfulSync,
                NeedsAttention = server.Error is not null,
                EvidenceProviders = [.. providers.Select(kind => Enum.Parse<ProviderKind>(kind, true)).Order()]
            });
        }

        await using var command = ReportingDb.Command(connection, null, """
                                                                        SELECT a.connection,count(*) FROM documents r JOIN reporting_accounts a ON a.connection=json_extract(r.json,'$.connectionId')
                                                                          AND a.external=json_extract(r.json,'$.externalUserId') JOIN documents c ON c.type='Connection' AND c.id=a.connection
                                                                        WHERE r.type='MediaRequest' AND a.person=$person AND json_extract(c.json,'$.enabled')=1 GROUP BY a.connection
                                                                        """, ("$person", personId));
        var requests = new Dictionary<string, int>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                requests.Add(reader.GetString(0), reader.GetInt32(1));
            }
        }
        return new(person, history, [.. sources], requests);
    }
}
