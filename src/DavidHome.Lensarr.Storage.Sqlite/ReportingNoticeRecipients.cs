using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Reads only captured canonical identities, their aliases and provider classification metadata in the caller's transaction.</summary>
internal static class ReportingNoticeRecipients
{
    internal static async Task<NoticeRecipientFacts> ReadForPersonAsync(string connectionString, string personId, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var facts = await ReadAsync(connection, transaction, [personId], ct).ConfigureAwait(false);
        return new(facts.People, facts.Accounts, facts.Connections);
    }

    internal static async Task<(Person[] People, ExternalUser[] Accounts, Connection[] Connections)> ReadAsync(SqliteConnection connection,
        SqliteTransaction transaction, string[] capturedIds, CancellationToken ct)
    {
        var people = await ReportingDb.ReadAsync<Person>(connection, transaction, """
            WITH RECURSIVE ids(id) AS (
                SELECT value FROM json_each($ids)
                UNION SELECT json_extract(p.json,'$.mergedIntoId') FROM documents p JOIN ids ON p.id=ids.id
                    WHERE p.type='Person' AND json_extract(p.json,'$.mergedIntoId') IS NOT NULL
                UNION SELECT p.id FROM documents p JOIN ids ON json_extract(p.json,'$.mergedIntoId')=ids.id WHERE p.type='Person')
            SELECT json FROM documents WHERE type='Person' AND id IN (SELECT id FROM ids)
            """, ct, ("$ids", JsonSerializer.Serialize(capturedIds))).ConfigureAwait(false);
        var ids = JsonSerializer.Serialize(people.Select(person => person.Id));
        var accounts = await ReportingDb.ReadAsync<ExternalUser>(connection, transaction, """
            SELECT json FROM documents WHERE type='ExternalUser' AND (
                json_extract(json,'$.personId') IN (SELECT value FROM json_each($ids)) OR
                json_extract(json,'$.systemProfileId') IN (SELECT value FROM json_each($ids)) OR
                json_extract(json,'$.externalId')='0')
            """, ct, ("$ids", ids)).ConfigureAwait(false);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction, """
            SELECT json_object('id',id,'kind',json_extract(json,'$.kind'),'enabled',json(CASE WHEN json_extract(json,'$.enabled')=1 THEN 'true' ELSE 'false' END)) FROM documents
            WHERE type='Connection' AND id IN (SELECT value FROM json_each($ids))
            """, ct, ("$ids", JsonSerializer.Serialize(accounts.Select(account => account.ConnectionId).Distinct(StringComparer.Ordinal)))).ConfigureAwait(false);
        return (people, accounts, connections);
    }
}
