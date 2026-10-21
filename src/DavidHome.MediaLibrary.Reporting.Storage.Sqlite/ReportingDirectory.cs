using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingDirectory
{
    internal static async Task<CursorPage<Person>> PeopleAsync(string connectionString, ListingRequest request, CancellationToken ct)
    {
        var cursor = new ListingCursor(request, "profile-choices", [new("name"), new("id")]);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, "");
        command.CommandText = $"SELECT *,{cursor.Columns} FROM reporting_people WHERE visible=1 AND {cursor.Predicate(command)} AND ($search='' OR instr(search,$search)>0) ORDER BY {cursor.OrderBy} LIMIT $limit";
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        return await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<Person>((string)reader["json"], ModelJson.Options)!, ct).ConfigureAwait(false);
    }

    internal static async Task<CursorPage<LinkedAccountChoice>> AccountsAsync(string connectionString, ListingRequest request, CancellationToken ct)
    {
        var cursor = new ListingCursor(request, "account-choices", [new("name"), new("id")]);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, "");
        command.CommandText = $"""
            WITH choices AS (
              SELECT u.id,u.json,upper(json_extract(u.json,'$.name')) name,a.person,
                json_extract(c.json,'$.kind') provider,json_extract(c.json,'$.name') connection_name,json_extract(p.json,'$.name') person_name,
                upper(coalesce(json_extract(u.json,'$.name'),'')||' '||coalesce(json_extract(u.json,'$.email'),'')||' '||json_extract(u.json,'$.externalId')||' '||
                  coalesce(json_extract(c.json,'$.kind'),'')||' '||coalesce(json_extract(c.json,'$.name'),'')||' '||coalesce(json_extract(p.json,'$.name'),'')) search
              FROM documents u JOIN reporting_accounts a ON a.connection=json_extract(u.json,'$.connectionId') AND a.external=json_extract(u.json,'$.externalId')
              LEFT JOIN documents c ON c.type='Connection' AND c.id=a.connection LEFT JOIN reporting_people p ON p.id=a.person
              WHERE u.type='ExternalUser'
            ) SELECT *,{cursor.Columns} FROM choices WHERE {cursor.Predicate(command)} AND ($search='' OR instr(search,$search)>0)
              ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        return await SqliteReportingQueries.PageAsync(command, request, cursor, reader =>
        {
            var user = JsonSerializer.Deserialize<ExternalUser>((string)reader["json"], ModelJson.Options)!;
            return new LinkedAccountChoice(user.Id, user.ConnectionId, user.ExternalId, string.IsNullOrWhiteSpace(user.Name) ? "Account " + user.ExternalId : user.Name,
                user.Email, user.IdentityResolved, user.IsManaged, user.JoinedAt, user.ExpiresAt, user.MembershipStatus,
                reader["provider"] as string ?? "unknown", reader["connection_name"] as string ?? "Removed connection", (string)reader["person"], reader["person_name"] as string);
        }, ct).ConfigureAwait(false);
    }
}
