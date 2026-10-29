using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Keyset duplicate suggestions from canonical email and username metadata, without playback scans.</summary>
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
        var cursor = new ListingCursor(request, "person-duplicates", [new("priority"), new("source_id")]);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $$"""
            WITH evidence AS (
              SELECT e.email,e.person source_id,peer.person target_id,NULL first_name,NULL second_name,0 priority
              FROM reporting_person_emails e JOIN reporting_person_emails peer ON peer.email=e.email AND peer.person<e.person
              UNION ALL
              SELECT NULL,n.person,peer.person,n.name,peer.name,CASE WHEN n.normalized=peer.normalized THEN 1 ELSE 2 END
              FROM reporting_person_names n JOIN reporting_person_names peer ON peer.person<n.person
                AND length(peer.normalized) BETWEEN length(n.normalized)-2 AND length(n.normalized)+2
                AND reporting_username_match(n.normalized,peer.normalized)
            ), ranked AS (
              SELECT e.*,row_number() OVER(PARTITION BY source_id ORDER BY priority,target_id,email,first_name,second_name) rank
              FROM evidence e
              JOIN reporting_people sp ON sp.id=e.source_id AND sp.visible=1
              JOIN reporting_people tp ON tp.id=e.target_id AND tp.visible=1
              WHERE NOT EXISTS(SELECT 1 FROM documents decision WHERE decision.type='PersonDuplicateDecision'
                AND json_extract(decision.json,'$.firstPersonId')=e.target_id AND json_extract(decision.json,'$.secondPersonId')=e.source_id)
            ), candidates AS (
              SELECT e.email,e.source_id,e.first_name,e.second_name,e.priority,s.json first_json,t.json second_json,
                (SELECT json_group_array(DISTINCT json_extract(c.json,'$.kind')) FROM reporting_accounts a
                  JOIN documents c ON c.type='Connection' AND c.id=a.connection WHERE a.person=s.id) first_providers,
                (SELECT json_group_array(DISTINCT json_extract(c.json,'$.kind')) FROM reporting_accounts a
                  JOIN documents c ON c.type='Connection' AND c.id=a.connection WHERE a.person=t.id) second_providers
              FROM ranked e
              JOIN documents s ON s.type='Person' AND s.id=e.source_id AND json_extract(s.json,'$.mergedIntoId') IS NULL
              JOIN documents t ON t.type='Person' AND t.id=e.target_id AND json_extract(t.json,'$.mergedIntoId') IS NULL
              WHERE e.rank=1
            )
            SELECT *,{{cursor.Columns}} FROM candidates WHERE {{cursor.Predicate(command)}}
              AND ($search='' OR instr(upper(coalesce(email,'')||' '||coalesce(json_extract(first_json,'$.name'),'')||' '||
                coalesce(json_extract(second_json,'$.name'),'')||' '||coalesce(first_name,'')||' '||coalesce(second_name,'')),$search)>0)
            ORDER BY {{cursor.OrderBy}} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        return await SqliteReportingQueries.PageAsync(command, request, cursor, reader => new PersonDuplicateSuggestion(
            reader.IsDBNull(reader.GetOrdinal("email")) ? null : reader.GetString(reader.GetOrdinal("email")), Profile(reader, "first"), Profile(reader, "second"),
            reader.IsDBNull(reader.GetOrdinal("first_name")) ? null : new(reader.GetString(reader.GetOrdinal("first_name")),
                reader.GetString(reader.GetOrdinal("second_name")), reader.GetInt32(reader.GetOrdinal("priority")) == 1)), ct).ConfigureAwait(false);
    }

    private static DuplicatePersonProfile Profile(SqliteDataReader reader, string prefix)
    {
        var person = JsonSerializer.Deserialize<Person>(reader.GetString(reader.GetOrdinal(prefix + "_json")), ModelJson.Options)!;
        var providers = JsonSerializer.Deserialize<ProviderKind[]>(reader.GetString(reader.GetOrdinal(prefix + "_providers")), ModelJson.Options)!;
        return new(person.Id, string.IsNullOrWhiteSpace(person.Name) ? "Unnamed profile" : person.Name, person.Email,
            providers, person.ReportEnabled, person.LibraryAccessConfirmed);
    }
}
