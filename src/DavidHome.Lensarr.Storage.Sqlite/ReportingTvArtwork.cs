using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvArtwork
{
    internal static async Task<Dictionary<string, TvArtwork>> ReadAsync(SqliteConnection connection, SqliteTransaction transaction,
        TvScopeRow[] rows, CancellationToken ct)
    {
        var contexts = await ReportingTvScopeMetadata.ContextAsync(connection, transaction, rows, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, transaction,
            "SELECT * FROM reporting_tv_artwork WHERE scope IN (SELECT value FROM json_each($keys)) ORDER BY scope,key",
            ("$keys", JsonSerializer.Serialize(contexts.Keys)));
        var images = new Dictionary<string, List<(TvArtworkCandidate Candidate, bool Distinct)>>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var key = (string)reader["key"];
                var image = reader["image"] is string json ? JsonSerializer.Deserialize<CachedImage>(json, ModelJson.Options) : null;
                var candidate = new TvArtworkCandidate
                {
                    Key = key,
                    Url = "/api/v1/artwork/" + key + ("?v=" + (image?.Hash ?? Identity.For("artwork-revision", (string)reader["reference"]))),
                    OriginScopeKey = (string)reader["scope"],
                    Kind = (string)reader["kind"],
                    AssetIdentity = (string)reader["asset"]
                };
                if (!images.TryGetValue(candidate.OriginScopeKey, out var list))
                {
                    images[candidate.OriginScopeKey] = list = [];
                }
                list.Add((candidate, Convert.ToInt32(reader["distinct_own"]) != 0));
            }
        }
        return contexts.Values.ToDictionary(row => row.Key, row =>
        {
            var keys = new[] { row.Key, row.Parent, row.Root }.OfType<string>().Distinct().ToArray();
            var candidates = keys.SelectMany(key => images.GetValueOrDefault(key) ?? [])
                .DistinctBy(entry => entry.Candidate.AssetIdentity).Take(6).ToArray();
            return new TvArtwork
            {
                HasDistinctOwn = candidates.Any(entry => entry.Candidate.OriginScopeKey == row.Key && entry.Distinct),
                Candidates = candidates.Select(entry => entry.Candidate with { IsInherited = entry.Candidate.OriginScopeKey != row.Key }).ToArray()
            };
        });
    }
}
