using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingReports
{
    internal static async Task<CursorPage<RecipientReport>> ReadAsync(string connectionString, string batchId, ListingRequest request, string? personId, CancellationToken ct)
    {
        var cursor = new ListingCursor(request, $"reports:{batchId}:{personId}", [new("name"), new("id")]);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var batch = (await ReportingDb.ReadAsync<CleanupBatch>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id", ct, ("$id", batchId)).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new ReportingException("Cleanup batch not found.", 404);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $"""
            SELECT *,{cursor.Columns} FROM reporting_people WHERE {cursor.Predicate(command)}
            AND ($person IS NULL AND json_extract(json,'$.reportEnabled')=1 OR id=$person)
            AND ($search='' OR instr(search,$search)>0) ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$person", (object?)personId ?? DBNull.Value);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        var people = await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<Person>((string)reader["json"], ModelJson.Options)!, ct).ConfigureAwait(false);
        var titleKeys = JsonSerializer.Serialize(batch.Targets.Select(target => target.ItemKey));
        var titles = await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction,
            "SELECT json FROM reporting_titles WHERE id IN (SELECT value FROM json_each($keys))", ct, ("$keys", titleKeys)).ConfigureAwait(false);
        var personKeys = JsonSerializer.Serialize(people.Items.Select(person => person.Id));
        var accounts = await ReportingDb.ReadAsync<ExternalUser>(connection, transaction, """
            SELECT DISTINCT json_set(u.json,'$.personId',a.person) FROM reporting_accounts a JOIN documents u ON u.type='ExternalUser' AND u.id=a.account
            WHERE a.person IN (SELECT value FROM json_each($keys))
            """, ct, ("$keys", personKeys)).ConfigureAwait(false);
        var requests = await ReportingDb.ReadAsync<MediaRequest>(connection, transaction, """
            SELECT r.json FROM documents r JOIN reporting_accounts a ON a.connection=json_extract(r.json,'$.connectionId') AND a.external=json_extract(r.json,'$.externalUserId')
            WHERE r.type='MediaRequest' AND a.person IN (SELECT value FROM json_each($people))
            AND EXISTS(SELECT 1 FROM reporting_titles t,json_each(t.json,'$.sources') s WHERE t.id IN (SELECT value FROM json_each($titles))
              AND t.kind=json_extract(r.json,'$.kind') AND (
                json_extract(r.json,'$.tmdbId')=json_extract(s.value,'$.providerIds.tmdb') OR json_extract(r.json,'$.tvdbId')=json_extract(s.value,'$.providerIds.tvdb')))
            GROUP BY a.connection,json_extract(r.json,'$.externalUserId'),json_extract(r.json,'$.kind'),json_extract(r.json,'$.tmdbId'),json_extract(r.json,'$.tvdbId'),
              json_extract(r.json,'$.is4K'),json_extract(r.json,'$.seasons')
            """, ct, ("$people", personKeys), ("$titles", titleKeys)).ConfigureAwait(false);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction, "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        var snapshot = new LibrarySnapshot(connections, [], titles, accounts, people.Items, [], [], requests, [], []);
        return new([.. people.Items.Select(person => ReportService.Build(batch, person, snapshot))], people.HasMore, people.NextCursor, request.PageSize);
    }
}
