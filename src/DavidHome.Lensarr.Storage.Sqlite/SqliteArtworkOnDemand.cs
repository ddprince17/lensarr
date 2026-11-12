using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Resolves retained private artwork references behind the existing authorized image proxy.</summary>
/// <param name="path">Initialized reporting database.</param>
/// <param name="cache">Existing bounded, credential-safe conditional image transport.</param>
public sealed class SqliteArtworkOnDemand(string path, IArtworkCache cache) : IArtworkOnDemand, IDisposable
{
    private readonly SemaphoreSlim downloads = new(4);

    /// <inheritdoc />
    public async Task LoadAsync(string key, CancellationToken ct)
    {
        await downloads.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = ReportingDb.Command(connection, null, """
                SELECT a.reference,c.json FROM reporting_tv_artwork a JOIN documents c ON c.type='Connection' AND c.id=a.source
                WHERE a.key=$key AND json_extract(c.json,'$.enabled')=1 ORDER BY a.scope LIMIT 1
                """, ("$key", key));
            ArtworkReference? reference = null;
            Connection? source = null;
            await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                if (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    reference = JsonSerializer.Deserialize<ArtworkReference>(reader.GetString(0), ModelJson.Options);
                    source = JsonSerializer.Deserialize<Connection>(reader.GetString(1), ModelJson.Options);
                }
            }
            if (reference is not null && source is not null)
            {
                await cache.UpdateAsync(key, source, reference, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            downloads.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => downloads.Dispose();
}
