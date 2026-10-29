using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingActivityScope
{
    internal static async Task<string> PredicateAsync(SqliteConnection connection, SqliteCommand activity,
        ListingRequest request, string[]? sourceIds, CancellationToken ct)
    {
        var ids = sourceIds ?? (request.SourceItemId is null ? [] : new[] { request.SourceItemId });
        if (ids.Length == 0)
        {
            return "";
        }
        await using var command = ReportingDb.Command(connection, null, "");
        var parameters = ids.Select((id, index) =>
        {
            var name = "$source" + index;
            command.Parameters.AddWithValue(name, id);
            return name;
        });
        command.CommandText = $"SELECT id,connection,external,title FROM reporting_items WHERE id IN ({string.Join(',', parameters)})";
        var sources = new List<(string Id, string Server, string Item, string Title)>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                sources.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
            }
        }
        if (sourceIds is not null && (sources.Count != ids.Length || sources.Any(source => source.Title != request.TitleKey ||
                request.MediaServerId is not null && source.Server != request.MediaServerId)))
        {
            throw new ReportingException("The selected playback scope no longer matches this title and server. Refresh the episode selection.");
        }
        var branches = new List<string>();
        foreach (var source in sources.Where(source => request.SourceItemId is null || source.Id == request.SourceItemId))
        {
            var server = "$sourceServer" + branches.Count;
            var item = "$sourceItem" + branches.Count;
            activity.Parameters.AddWithValue(server, source.Server);
            activity.Parameters.AddWithValue(item, source.Item);
            branches.Add($"(e.server={server} AND e.item={item})");
        }
        return branches.Count == 0 ? "AND 0=1" : "AND (" + string.Join(" OR ", branches) + ")";
    }
}
