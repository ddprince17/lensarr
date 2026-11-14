using System.Globalization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Resolves explicit finite TV selections without widening them to provider parent addresses.</summary>
public static class CleanupScopes
{
    /// <summary>The maximum number of episode coordinates in a finite selection.</summary>
    public const int EpisodeLimit = 200;
    private const string Marker = "~tv~";

    /// <summary>Creates an opaque catalog scope key from a canonical parent and verified coordinates.</summary>
    public static string Key(string parent, int season, int? episode = null) => parent + Marker +
        season.ToString(CultureInfo.InvariantCulture) + (episode is null ? "" : ":" + episode.Value.ToString(CultureInfo.InvariantCulture));

    /// <summary>Returns the canonical series/movie identity represented by a scope key.</summary>
    public static string ParentKey(string key) => key.Split(Marker, StringSplitOptions.None)[0];

    /// <summary>Resolves a server-generated key against the actual current inventory and selected libraries.</summary>
    public static CatalogTitle Resolve(CatalogSnapshot snapshot, string key, string[]? libraryIds = null)
    {
        var root = snapshot.Titles.SingleOrDefault(title => title.Key == ParentKey(key))
            ?? throw new ReportingException("The selected title is no longer available. Refresh the hierarchy.", 409);
        var roots = root.Sources.Where(source => libraryIds is not { Length: > 0 } ||
            libraryIds.Contains(source.ConnectionId + ":" + source.LibraryId)).ToArray();
        var parents = roots.Select(source => (source.ConnectionId, source.ExternalId)).ToHashSet();
        var leaves = root.Leaves.Where(leaf => root.Kind == MediaKind.Movie ? roots.Any(source => source.Id == leaf.Id) :
            parents.Contains((leaf.ConnectionId, leaf.SeriesExternalId ?? ""))).ToArray();
        var kind = CleanupScopeKind.WholeTitle;
        int? season = null;
        int? episode = null;
        if (key != root.Key)
        {
            var parts = key[(root.Key.Length + Marker.Length)..].Split(':');
            if (root.Kind != MediaKind.Series || parts.Length is < 1 or > 2 ||
                !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var seasonValue) || seasonValue < 0 ||
                parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1))
            {
                throw new ReportingException("Choose a verified season or episode from the hierarchy.", 400);
            }
            season = seasonValue;
            episode = parts.Length == 2 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : null;
            kind = episode is null ? CleanupScopeKind.Season : CleanupScopeKind.Episode;
            leaves = leaves.Where(leaf => leaf.SeasonNumber == season && (episode is null || leaf.EpisodeNumber == episode)).ToArray();
        }
        return Build(root, roots, leaves, snapshot.Connections, kind, season, episode);
    }

    /// <summary>Builds one finite scope from its complete server-resolved inventory.</summary>
    public static CatalogTitle Build(CatalogTitle root, SourceItem[] roots, SourceItem[] leaves, Connection[] connections,
        CleanupScopeKind kind, int? season, int? episode, TitleAssetIdentity? resolvedIdentity = null)
    {
        var selected = leaves.Select(leaf => leaf.Id).ToHashSet();
        var mapping = resolvedIdentity ?? new TitleAssetIdentity(root.Key, root.Leaves, connections.ToDictionary(connection => connection.Id));
        var files = leaves.SelectMany(leaf => leaf.Files.Select(file =>
        {
            var key = mapping.Key(leaf, file, out var mapped);
            return (Leaf: leaf, File: file, Key: key, Mapped: mapped);
        })).ToArray();
        var assets = files.Select(file => file.Key).ToHashSet();
        var reasons = new List<string>();
        if (roots.Length == 0 || leaves.Length == 0)
        {
            reasons.Add("No verified episode/file inventory is available for this selection.");
        }
        if (root.Kind == MediaKind.Series && leaves.Any(leaf => !roots.Any(parent => parent.ConnectionId == leaf.ConnectionId &&
            parent.ExternalId == leaf.SeriesExternalId && parent.LibraryId == leaf.LibraryId)))
        {
            reasons.Add("Episode and parent library membership disagree. Resync the exact source/library before creating a plan.");
        }
        var coordinates = leaves.Select(leaf => (leaf.SeasonNumber, leaf.EpisodeNumber)).Distinct().Count();
        if (kind != CleanupScopeKind.WholeTitle)
        {
            if (roots.Any(source => string.IsNullOrWhiteSpace(connections.Single(connection => connection.Id == source.ConnectionId).ServerIdentity)))
            {
                reasons.Add("The media-server identity has not been verified. Test/sync this connection before selecting episodes.");
            }
            if (coordinates > EpisodeLimit)
            {
                reasons.Add("Choose at most 200 episodes in a finite scope. Nothing was selected automatically.");
            }
            if (leaves.Any(leaf => !leaf.ItemDeletionVerified || leaf.SeasonNumber is not >= 0 || leaf.EpisodeNumber is not > 0 ||
                leaf.EpisodeEndNumber is { } end && end != leaf.EpisodeNumber || leaf.Files.Count == 0))
            {
                reasons.Add("The episode item, numbering, version or complete file ownership cannot be verified for selective deletion.");
            }
            if (leaves.GroupBy(leaf => (leaf.ConnectionId, leaf.SeriesExternalId, leaf.SeasonNumber, leaf.EpisodeNumber)).Any(group => group.Count() > 1))
            {
                reasons.Add("Several provider items use the same episode coordinates. Resolve their identity/version mapping first.");
            }
        }
        var unselected = root.Leaves.Where(leaf => !selected.Contains(leaf.Id) &&
            leaf.Files.Any(file => assets.Contains(mapping.Key(leaf, file, out _)))).ToArray();
        if (unselected.Length > 0)
        {
            reasons.Add("A selected file also contains or is used by unselected episodes/copies: " +
                string.Join(", ", unselected.Take(5).Select(leaf => Label(leaf))) + ". Select a complete safe scope or retain this file.");
        }
        var key = kind == CleanupScopeKind.WholeTitle ? root.Key : Key(root.Key, season!.Value, episode);
        var groups = files.GroupBy(file => file.Key).ToArray();
        var title = kind switch
        {
            CleanupScopeKind.Season => root.Title + " — " + (season == 0 ? "Specials" : "Season " + season),
            CleanupScopeKind.Episode => root.Title + " — " + Label(leaves.FirstOrDefault(), season, episode),
            _ => root.Title
        };
        return root with
        {
            Key = key,
            Title = title,
            ScopeKind = kind,
            ParentTitleKey = kind == CleanupScopeKind.WholeTitle ? null : root.Key,
            ParentSources = kind == CleanupScopeKind.WholeTitle ? [] : roots,
            Sources = kind == CleanupScopeKind.WholeTitle ? roots : leaves,
            Leaves = leaves,
            SeasonNumber = season,
            EpisodeNumber = episode,
            EpisodeCount = root.Kind == MediaKind.Series ? coordinates : 0,
            ScopeReasons = [.. reasons],
            LibraryIds = [.. roots.Select(source => source.ConnectionId + ":" + source.LibraryId).Distinct().Order()],
            FirstObservedAt = leaves.Length == 0 ? root.FirstObservedAt : leaves.Min(leaf => leaf.FirstObservedAt),
            LatestAddedAt = leaves.Length == 0 ? root.LatestAddedAt : leaves.Max(leaf => leaf.SourceAddedAt ?? leaf.FirstObservedAt),
            EstimatedBytes = groups.Length == 0 || groups.Any(group => group.All(file => file.File.SizeBytes is null)) ? null :
                groups.Sum(group => group.Max(file => file.File.SizeBytes ?? 0)),
            AssetKeys = [.. assets.Order()],
            FileReferenceKeys = files.SelectMany(file => new[]
            {
                AssetIdentity.Key(connections.Single(connection => connection.Id == file.Leaf.ConnectionId), file.File, out _),
                "source:" + file.Leaf.ConnectionId + ":" + (AssetIdentity.Normalize(file.File.Path) ?? file.File.Path)
            }).Distinct().Order().ToArray(),
            SharedAssetsVerified = files.Length > 0 && files.All(file => !file.Key.StartsWith("unknown:", StringComparison.Ordinal)) &&
                (leaves.Select(leaf => leaf.ConnectionId).Distinct().Count() <= 1 || files.All(file => file.Mapped)) &&
                roots.SelectMany(source => source.ProviderIds).Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
                    .GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).All(group => group.Select(pair => pair.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() <= 1) &&
                groups.All(group => group.Select(file => file.File.SizeBytes).Where(size => size is not null).Distinct().Count() <= 1),
            Fingerprint = CleanupActions.Hash(new
            {
                key,
                kind,
                season,
                episode,
                Parents = roots.OrderBy(source => source.Id).Select(source => new
                {
                    source.Id,
                    source.ConnectionId,
                    source.ExternalId,
                    source.LibraryId,
                    source.LibraryUuid,
                    source.ContentGuid,
                    source.ProviderIds,
                    Connection = kind == CleanupScopeKind.WholeTitle ? null : connections.Where(connection => connection.Id == source.ConnectionId).Select(connection => new
                    {
                        connection.BaseUrl,
                        connection.ServerIdentity,
                        connection.Kind,
                        connection.LibraryIds,
                        connection.StorageRoots,
                        connection.SharedMediaGroupId
                    }).Single()
                }),
                Members = leaves.OrderBy(leaf => leaf.Id).Select(leaf => new
                {
                    leaf.Id,
                    leaf.ConnectionId,
                    leaf.ExternalId,
                    leaf.LibraryId,
                    leaf.LibraryUuid,
                    leaf.SeriesExternalId,
                    leaf.ContentGuid,
                    leaf.ProviderIds,
                    leaf.Title,
                    leaf.SeasonNumber,
                    leaf.EpisodeNumber,
                    leaf.EpisodeEndNumber,
                    leaf.ItemDeletionVerified,
                    leaf.SourceAddedAt,
                    Files = leaf.Files.OrderBy(file => file.Path).ThenBy(file => file.MediaId).ThenBy(file => file.PartId)
                })
            })
        };
    }

    /// <summary>Formats an exact selected member without manufacturing missing numbering.</summary>
    public static string Label(SourceItem? leaf, int? season = null, int? episode = null) =>
        (season ?? leaf?.SeasonNumber) is { } s && (episode ?? leaf?.EpisodeNumber) is { } e
            ? "S" + s.ToString("00", CultureInfo.InvariantCulture) + "E" + e.ToString("00", CultureInfo.InvariantCulture) + " " + leaf?.Title
            : (leaf?.Title ?? "Episode") + " (numbering not provided)";

    /// <summary>Checks scope intersection for inherited keeps, protection and unresolved outcomes.</summary>
    public static bool Overlaps(CatalogTitle item, string other) => item.Aliases.Append(ParentKey(item.Key)).Any(root =>
        ParentKey(root) == ParentKey(other)) && Intersects(item.Key, other);

    /// <summary>Checks whether two explicit scope keys contain any of the same logical episodes.</summary>
    public static bool Intersects(string left, string right)
    {
        var a = left.Split(Marker, StringSplitOptions.None);
        var b = right.Split(Marker, StringSplitOptions.None);
        return a.Length == 1 || b.Length == 1 || a[1] == b[1] || a[1].Split(':')[0] == b[1].Split(':')[0] &&
            (a[1].Split(':').Length == 1 || b[1].Split(':').Length == 1);
    }

    /// <summary>Builds a request-local evidence mapping to selected leaves without changing shared history semantics.</summary>
    public static LibrarySnapshot ForMetrics(LibrarySnapshot snapshot, CatalogTitle scope) => snapshot with
    {
        Titles = [scope],
        Identities = [new ContentIdentity { Id = scope.Key, Kind = scope.Kind, SourceItemIds = scope.Sources.Select(source => source.Id).ToArray() }]
    };
}
