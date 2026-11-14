using System.Globalization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Resolves one title's file inventory using reviewed shared connections or precise root mappings.</summary>
public sealed class TitleAssetIdentity
{
    private readonly Dictionary<(string Source, string Path), (string Key, bool Verified)> keys = [];

    /// <summary>Whether filename matching found multiple distinct paths on one server for the same movie/episode.</summary>
    public bool AmbiguousFileNames { get; }

    /// <summary>Exact path identities used to detect a file referenced by other logical titles.</summary>
    public string[] FileReferenceKeys { get; }

    /// <summary>Restores transactionally projected file identities for a bounded scope proof.</summary>
    /// <param name="files">Resolved title-wide identities for every file used by the scope and its closure check.</param>
    public TitleAssetIdentity(IEnumerable<(string Source, string Path, string Key, bool Verified)> files)
    {
        foreach (var file in files)
        {
            keys.Add((file.Source, file.Path), (file.Key, file.Verified));
        }
        FileReferenceKeys = [];
    }

    /// <summary>Indexes only this title's files, without loading playback or unrelated catalog data.</summary>
    /// <param name="titleKey">The canonical logical movie or series identifier.</param>
    /// <param name="leaves">The movie or episode documents owning the file inventory.</param>
    /// <param name="connections">Configured media servers and reviewed sharing assertions.</param>
    public TitleAssetIdentity(string titleKey, SourceItem[] leaves, IReadOnlyDictionary<string, Connection> connections)
    {
        var files = new List<(SourceItem Item, MediaFile File, string Key, bool Verified)>();
        var references = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in leaves)
        {
            var connection = connections[item.ConnectionId];
            foreach (var file in item.Files)
            {
                var exact = AssetIdentity.Key(connection, file, out var mapped);
                references.Add(exact);
                references.Add(SourceKey(item, file));
                var key = connection.SharedMediaGroupId is null ? exact : SharedKey(connection, titleKey, item, file);
                files.Add((item, file, key, connection.SharedMediaGroupId is null ? mapped : key.StartsWith("shared:", StringComparison.Ordinal)));
            }
        }
        var parents = files.Where(file => file.Key.StartsWith("shared:", StringComparison.Ordinal)).Select(file => file.Key).Distinct(StringComparer.Ordinal)
            .ToDictionary(key => key, key => key, StringComparer.Ordinal);
        // A multi-episode file may have several episode records pointing at exactly one physical path.
        foreach (var aliases in files.Where(file => parents.ContainsKey(file.Key)).GroupBy(file => SourceKey(file.Item, file.File)))
        {
            var first = aliases.First().Key;
            foreach (var alias in aliases.Skip(1))
            {
                var left = Root(parents, first);
                var right = Root(parents, alias.Key);
                if (StringComparer.Ordinal.Compare(left, right) <= 0)
                {
                    parents[right] = left;
                }
                else
                {
                    parents[left] = right;
                }
            }
        }
        var ambiguousRoots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in files.Where(file => parents.ContainsKey(file.Key)).GroupBy(file => file.Key))
        {
            if (group.GroupBy(file => file.Item.ConnectionId).Any(server => server.Select(file => AssetIdentity.Normalize(file.File.Path)).Distinct(StringComparer.Ordinal).Count() > 1))
            {
                ambiguousRoots.Add(Root(parents, group.Key));
            }
        }
        var components = parents.Keys.ToArray().GroupBy(key => Root(parents, key)).ToDictionary(group => group.Key,
            group => "shared:" + Identity.For([.. group.Order(StringComparer.Ordinal)]), StringComparer.Ordinal);
        foreach (var file in files)
        {
            var root = parents.ContainsKey(file.Key) ? Root(parents, file.Key) : null;
            keys[(file.Item.Id, file.File.Path)] = root is null ? (file.Key, file.Verified) : ambiguousRoots.Contains(root) ?
                ("unknown:" + SourceKey(file.Item, file.File), false) : (components[root], file.Verified);
        }
        AmbiguousFileNames = ambiguousRoots.Count > 0;
        FileReferenceKeys = [.. references.Order(StringComparer.Ordinal)];
    }

    /// <summary>Gets the resolved key for a file in the indexed inventory.</summary>
    /// <param name="source">The owning source movie or episode.</param>
    /// <param name="file">The indexed physical file.</param>
    /// <param name="mapped">Whether an administrator sharing assertion covers this unambiguous file.</param>
    /// <returns>The shared, path-mapped or source-scoped identity.</returns>
    public string Key(SourceItem source, MediaFile file, out bool mapped)
    {
        var result = keys[(source.Id, file.Path)];
        mapped = result.Verified;
        return result.Key;
    }

    /// <summary>Resolves file sets for each provider root using the same identities as storage totals.</summary>
    /// <param name="title">The title and complete source inventory.</param>
    /// <param name="connections">Configured connections.</param>
    /// <returns>One file-identity set per movie/series source for overlap checks and deletion ownership.</returns>
    public static Dictionary<string, HashSet<string>> SourceSets(CatalogTitle title, IReadOnlyDictionary<string, Connection> connections)
    {
        var identity = new TitleAssetIdentity(title.ParentTitleKey ?? title.Key, title.Leaves, connections);
        return title.Sources.ToDictionary(source => source.Id, source => title.Leaves.Where(leaf => leaf.ConnectionId == source.ConnectionId &&
                (source.Kind is MediaKind.Movie or MediaKind.Episode ? leaf.Id == source.Id : leaf.SeriesExternalId == source.ExternalId))
            .SelectMany(leaf => leaf.Files.Select(file => identity.Key(leaf, file, out _))).ToHashSet(StringComparer.Ordinal));
    }

    private static string SharedKey(Connection connection, string titleKey, SourceItem item, MediaFile file)
    {
        var path = AssetIdentity.Normalize(file.Path);
        var name = path is null ? null : path[(path.LastIndexOf('/') + 1)..];
        if (name is null || string.IsNullOrWhiteSpace(Path.GetExtension(name)))
        {
            return "unknown:" + SourceKey(item, file);
        }
        var scope = "movie";
        if (item.Kind == MediaKind.Episode)
        {
            if (item.SeasonNumber is not >= 0 || item.EpisodeNumber is not > 0)
            {
                return "unknown:" + SourceKey(item, file);
            }
            scope = "episode:" + item.SeasonNumber.Value.ToString(CultureInfo.InvariantCulture) + ":" + item.EpisodeNumber.Value.ToString(CultureInfo.InvariantCulture);
        }
        return "shared:" + Identity.For(connection.SharedMediaGroupId!, titleKey, scope, name.ToLowerInvariant());
    }

    private static string SourceKey(SourceItem item, MediaFile file) => "source:" + item.ConnectionId + ":" + (AssetIdentity.Normalize(file.Path) ?? file.Path);

    private static string Root(Dictionary<string, string> parents, string key)
    {
        while (parents[key] != key)
        {
            parents[key] = parents[parents[key]];
            key = parents[key];
        }
        return key;
    }
}
