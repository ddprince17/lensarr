using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingVocabulary
{
    internal static async Task<RuleVocabulary> ReadAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var genres = await ValuesAsync("genres").ConfigureAwait(false);
        var tags = await ValuesAsync("tags").ConfigureAwait(false);
        var collections = await ValuesAsync("collections").ConfigureAwait(false);
        var ratings = await ValuesAsync("ratings").ConfigureAwait(false);
        var ids = await ValuesAsync("libraryIds").ConfigureAwait(false);
        var libraries = await ReportingDb.ReadAsync<SourceItem>(connection, transaction, """
            SELECT DISTINCT json_object('connectionId',json_extract(s.value,'$.connectionId'),
              'libraryId',json_extract(s.value,'$.libraryId'),'libraryName',json_extract(s.value,'$.libraryName'))
            FROM reporting_titles t,json_each(t.json,'$.sources') s
            """, ct).ConfigureAwait(false);
        var names = (await ReportingDb.ReadAsync<Connection>(connection, transaction,
            "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.Name);
        var duplicateNames = libraries.GroupBy(library => library.LibraryName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(genres, tags, collections, ratings, ids)
        {
            LibraryNames = libraries.DistinctBy(library => library.ConnectionId + ":" + library.LibraryId).ToDictionary(library => library.ConnectionId + ":" + library.LibraryId,
                library => duplicateNames.Contains(library.LibraryName) ? library.LibraryName + " · " + names.GetValueOrDefault(library.ConnectionId, library.ConnectionId) : library.LibraryName)
        };

        async Task<string[]> ValuesAsync(string field)
        {
            // Field names are supplied exclusively by the allowlist of calls above.
            var values = await ReportingDb.KeysAsync(connection, transaction,
                $"SELECT DISTINCT a.value FROM reporting_titles t,json_each(t.json,'$.{field}') a ORDER BY a.value", ct).ConfigureAwait(false);
            return [.. values.Distinct(StringComparer.OrdinalIgnoreCase).Order()];
        }
    }
}
