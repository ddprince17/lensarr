using System.Text.Json;
using System.Text.RegularExpressions;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static partial class ReportingTvArtworkProjection
{
    internal static async Task RefreshAsync(SqliteConnection connection, SqliteTransaction transaction, CatalogTitle root, CancellationToken ct)
    {
        var rootAssets = root.Sources.Select(source => Asset(source.ConnectionId, source.Poster, source.PosterImage)).OfType<string>().ToHashSet();
        foreach (var source in root.Sources)
        {
            await AddAsync(connection, transaction, root.Key, root.Key, root.Kind == MediaKind.Movie ? "movie" : "series", source,
                source.PosterImage?.Key ?? Identity.For("poster", source.Id), source.Poster, source.PosterImage, false, ct).ConfigureAwait(false);
        }
        var after = "";
        while (true)
        {
            var sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction,
                "SELECT json FROM reporting_tv_sources WHERE root=$root AND id>$after ORDER BY id LIMIT 128", ct,
                ("$root", root.Key), ("$after", after)).ConfigureAwait(false);
            if (sources.Length == 0)
            {
                break;
            }
            foreach (var source in sources.Where(source => source.Kind == MediaKind.Episode))
            {
                await using var command = ReportingDb.Command(connection, transaction,
                    "SELECT n.id,n.kind FROM reporting_tv_members m JOIN reporting_tv_nodes n ON n.id=m.node WHERE m.source=$source",
                    ("$source", source.Id));
                var scopes = new List<(string Key, string Kind)>();
                await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        scopes.Add((reader.GetString(0), reader.GetString(1)));
                    }
                }
                foreach (var scope in scopes)
                {
                    var season = scope.Kind == "season";
                    if (season && string.IsNullOrWhiteSpace(source.SeasonExternalId))
                    {
                        continue;
                    }
                    var reference = season ? source.SeasonPoster : source.Poster;
                    var image = season ? null : source.PosterImage;
                    var asset = Asset(source.ConnectionId, reference, image);
                    if (asset is not null && (rootAssets.Contains(asset) || !season && source.SeasonExternalId is not null &&
                        asset == Asset(source.ConnectionId, source.SeasonPoster, null)))
                    {
                        continue;
                    }
                    var key = season ? Identity.For("season-poster", source.ConnectionId + ":" + source.SeasonExternalId) :
                        image?.Key ?? Identity.For("poster", source.Id);
                    await AddAsync(connection, transaction, root.Key, scope.Key, scope.Kind, source, key, reference, image,
                        season && asset is not null && !rootAssets.Contains(asset), ct).ConfigureAwait(false);
                }
            }
            after = sources[^1].Id;
        }
    }

    private static Task AddAsync(SqliteConnection connection, SqliteTransaction transaction, string root, string scope, string kind,
        SourceItem source, string key, ArtworkReference? reference, CachedImage? image, bool distinct, CancellationToken ct)
    {
        if (reference is null && image is null)
        {
            return Task.CompletedTask;
        }
        return ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT OR REPLACE INTO reporting_tv_artwork(key,root,scope,kind,source,asset,reference,image,distinct_own)
            VALUES($key,$root,$scope,$kind,$source,$asset,$reference,$image,$distinct)
            """, ct, ("$key", key), ("$root", root), ("$scope", scope), ("$kind", kind), ("$source", source.ConnectionId),
            ("$asset", Asset(source.ConnectionId, reference, image)), ("$reference", JsonSerializer.Serialize(reference, ModelJson.Options)),
            ("$image", image is null ? null : JsonSerializer.Serialize(image, ModelJson.Options)), ("$distinct", distinct));
    }

    private static string? Asset(string connection, ArtworkReference? reference, CachedImage? image)
    {
        if (reference is null)
        {
            return image is null ? null : Identity.For("tv-art-content", image.Hash);
        }
        var path = reference.Url.Split('?', 2)[0].TrimStart('/');
        // Plex's trailing thumb revision identifies a version of the same provider image asset.
        path = PlexRevision().Replace(path, "$1");
        return Identity.For("tv-art-asset", connection + ":" + path);
    }

    [GeneratedRegex("(library/metadata/[^/]+/thumb)/[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PlexRevision();
}
