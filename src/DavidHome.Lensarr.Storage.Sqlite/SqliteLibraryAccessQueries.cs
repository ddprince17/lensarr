using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Reads account-indexed local permissions and bounded known library choices.</summary>
public sealed class SqliteLibraryAccessQueries(string path) : ILibraryAccessQueries
{
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadOnly,
        DefaultTimeout = 5
    }.ToString();

    /// <inheritdoc />
    public async Task<LibraryAccessContext?> ContextAsync(string personId, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var person = (await ReportingDb.ReadAsync<Person>(connection, transaction,
            "SELECT json FROM documents WHERE type='Person' AND id=$person", ct, ("$person", personId)).ConfigureAwait(false)).SingleOrDefault();
        if (person is null || person.IsSystemIdentity || person.MergedIntoId is not null)
        {
            return null;
        }
        var accounts = await ReportingDb.ReadAsync<ExternalUser>(connection, transaction,
            "SELECT json_set(u.json,'$.personId',$person) FROM (SELECT DISTINCT account FROM reporting_accounts WHERE person=$person) a JOIN documents u ON u.type='ExternalUser' AND u.id=a.account",
            ct, ("$person", personId)).ConfigureAwait(false);
        var evidence = await ReportingDb.ReadAsync<AccountLibraryAccess>(connection, transaction,
            "SELECT e.json FROM (SELECT DISTINCT account FROM reporting_accounts WHERE person=$person) a JOIN documents e ON e.type='AccountLibraryAccess' AND e.id=a.account",
            ct, ("$person", personId)).ConfigureAwait(false);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction,
            "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        var catalogs = await ReportingDb.ReadAsync<LibraryCatalog>(connection, transaction,
            "SELECT json FROM documents WHERE type='LibraryCatalog'", ct).ConfigureAwait(false);
        return new(person, accounts, evidence, connections, catalogs);
    }

    /// <inheritdoc />
    public async Task<CursorPage<LibraryAccessChoice>> CatalogAsync(string search, string after, int pageSize, CancellationToken ct)
    {
        if (search.Length > 200 || after.Length > 400 || pageSize is < 1 or > 100)
        {
            throw new ReportingException("Use a bounded library search and page size from 1 to 100.");
        }
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.id || ':' || json_extract(l.value,'$.id'),c.id,json_extract(c.json,'$.name'),
              json_extract(c.json,'$.kind'),json_extract(l.value,'$.name')
            FROM documents d JOIN documents c ON c.type='Connection' AND c.id=d.id,
              json_each(d.json,'$.libraries') l
            WHERE d.type='LibraryCatalog' AND json_extract(c.json,'$.enabled')=1
              AND json_extract(c.json,'$.serverIdentity')=json_extract(d.json,'$.serverIdentity')
              AND c.id || ':' || json_extract(l.value,'$.id')>$after
              AND ($search='' OR instr(upper(json_extract(l.value,'$.name') || ' ' || json_extract(c.json,'$.name')),$search)>0)
            ORDER BY c.id || ':' || json_extract(l.value,'$.id') LIMIT $limit
            """;
        command.Parameters.AddWithValue("$after", after);
        command.Parameters.AddWithValue("$search", search.Trim().ToUpperInvariant());
        command.Parameters.AddWithValue("$limit", pageSize + 1);
        var rows = new List<LibraryAccessChoice>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                JsonSerializer.Deserialize<ProviderKind>(JsonSerializer.Serialize(reader.GetString(3)), ModelJson.Options), reader.GetString(4)));
        }
        var more = rows.Count > pageSize;
        var items = rows.Take(pageSize).ToArray();
        return new(items, more, more ? items[^1].Id : null, pageSize);
    }
}
