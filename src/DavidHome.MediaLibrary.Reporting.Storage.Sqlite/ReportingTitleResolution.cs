using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingTitleResolution
{
    internal static async Task<PreservationTitle[]> ReadAsync(string connectionString, string[] keys, CancellationToken ct)
    {
        PreservationTitles.Validate(keys);
        if (keys.Length == 0)
        {
            return [];
        }

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var parameters = ("$keys", (object?)JsonSerializer.Serialize(keys));
        var titles = await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction, """
            SELECT json FROM reporting_titles WHERE id IN (SELECT value FROM json_each($keys))
              OR EXISTS(SELECT 1 FROM json_each(reporting_titles.json,'$.aliases') a WHERE a.value IN (SELECT value FROM json_each($keys)))
            """, ct, parameters).ConfigureAwait(false);
        var identities = await ReportingDb.ReadAsync<ContentIdentity>(connection, transaction, """
            SELECT json FROM documents WHERE type='ContentIdentity' AND (id IN (SELECT value FROM json_each($keys))
              OR EXISTS(SELECT 1 FROM json_each(documents.json,'$.aliases') a WHERE a.value IN (SELECT value FROM json_each($keys))))
            """, ct, parameters).ConfigureAwait(false);
        var sourceKeys = JsonSerializer.Serialize(identities.SelectMany(identity => identity.SourceItemIds).Distinct());
        var sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction, """
            SELECT json_remove(json,'$.files','$.poster','$.posterImage') FROM documents
            WHERE type='SourceItem' AND id IN (SELECT value FROM json_each($sources)) ORDER BY id
            """, ct, ("$sources", sourceKeys)).ConfigureAwait(false);
        return PreservationTitles.Resolve(new CatalogSnapshot([], sources, titles, identities), keys);
    }
}
