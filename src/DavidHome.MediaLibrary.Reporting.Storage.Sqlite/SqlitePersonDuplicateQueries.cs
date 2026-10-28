using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

/// <summary>Keyset duplicate suggestions from indexed canonical email metadata, without playback scans.</summary>
/// <param name="path">The initialized reporting database path.</param>
public sealed class SqlitePersonDuplicateQueries(string path) : IPersonDuplicateQueries
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = !string.IsNullOrWhiteSpace(path) ? path : throw new ArgumentException("Provide a database path.", nameof(path)),
        Mode = SqliteOpenMode.ReadOnly,
        DefaultTimeout = 30
    }.ToString();

    /// <inheritdoc />
    public async Task<CursorPage<PersonDuplicateSuggestion>> ReadAsync(ListingRequest request, CancellationToken ct = default)
    {
        var cursor = new ListingCursor(request, "person-duplicates", [new("email"), new("source_id")]);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $$"""
            WITH candidates AS (
              SELECT e.email,e.person source_id,s.json first_json,t.json second_json,
                (SELECT json_group_array(DISTINCT json_extract(c.json,'$.kind')) FROM reporting_accounts a
                  JOIN documents c ON c.type='Connection' AND c.id=a.connection WHERE a.person=s.id) first_providers,
                (SELECT json_group_array(DISTINCT json_extract(c.json,'$.kind')) FROM reporting_accounts a
                  JOIN documents c ON c.type='Connection' AND c.id=a.connection WHERE a.person=t.id) second_providers
              FROM reporting_person_emails e
              JOIN documents s ON s.type='Person' AND s.id=e.person AND json_extract(s.json,'$.mergedIntoId') IS NULL
              JOIN documents t ON t.type='Person' AND t.id=(
                SELECT min(peer.person) FROM reporting_person_emails peer WHERE peer.email=e.email AND peer.person<e.person
                  AND NOT EXISTS(SELECT 1 FROM documents decision WHERE decision.type='PersonDuplicateDecision'
                    AND json_extract(decision.json,'$.email')=e.email AND json_extract(decision.json,'$.firstPersonId')=peer.person
                    AND json_extract(decision.json,'$.secondPersonId')=e.person)
              ) AND json_extract(t.json,'$.mergedIntoId') IS NULL
            )
            SELECT *,{{cursor.Columns}} FROM candidates WHERE {{cursor.Predicate(command)}}
              AND ($search='' OR instr(upper(email||' '||coalesce(json_extract(first_json,'$.name'),'')||' '||
                coalesce(json_extract(second_json,'$.name'),'')),$search)>0)
            ORDER BY {{cursor.OrderBy}} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        return await SqliteReportingQueries.PageAsync(command, request, cursor, reader => new PersonDuplicateSuggestion(
            reader.GetString(reader.GetOrdinal("email")), Profile(reader, "first"), Profile(reader, "second")), ct).ConfigureAwait(false);
    }

    private static DuplicatePersonProfile Profile(SqliteDataReader reader, string prefix)
    {
        var person = JsonSerializer.Deserialize<Person>(reader.GetString(reader.GetOrdinal(prefix + "_json")), ModelJson.Options)!;
        var providers = JsonSerializer.Deserialize<ProviderKind[]>(reader.GetString(reader.GetOrdinal(prefix + "_providers")), ModelJson.Options)!;
        return new(person.Id, string.IsNullOrWhiteSpace(person.Name) ? "Unnamed profile" : person.Name, person.Email,
            providers, person.ReportEnabled, person.LibraryAccessConfirmed);
    }
}
