using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Proves notice-only access through complete copies of an exact frozen movie asset set.</summary>
internal static class NoticeAssetImpact
{
    internal static string Fingerprint(IEnumerable<string> assets) => CleanupActions.Hash(new
    {
        Domain = "lensarr.notice-asset-set.v1",
        Assets = assets.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
    });

    internal static string[] Libraries(CleanupTarget target, CatalogTitle title, LibrarySnapshot snapshot)
    {
        if (title.Kind != MediaKind.Movie || target.ScopeKind != CleanupScopeKind.WholeTitle ||
            target.SourceItemIds.Length == 0 || target.LibraryIds.Length == 0 || string.IsNullOrWhiteSpace(target.Fingerprint) ||
            target.AssetKeys.Length == 0 && target.NoticeAssetFingerprint.Length == 0)
        {
            return [];
        }
        var roots = snapshot.Sources.Where(source => source.Kind == MediaKind.Movie && source.Available &&
            title.Sources.Any(root => root.Id == source.Id) && snapshot.Connections.Any(connection => connection.Id == source.ConnectionId && connection.Enabled)).ToArray();
        var selected = roots.Where(source => target.SourceItemIds.Contains(source.Id)).ToArray();
        if (selected.Length == roots.Length || selected.Length != target.SourceItemIds.Length || selected.Any(source => !target.LibraryIds.Contains(source.ConnectionId + ":" + source.LibraryId)))
        {
            return [];
        }
        var frozenKey = target.ParentTitleKey ?? CleanupScopes.ParentKey(target.ItemKey);
        var mapping = new TitleAssetIdentity(frozenKey, roots, snapshot.Connections.ToDictionary(connection => connection.Id));
        var files = selected.SelectMany(source => source.Files.Select(file =>
        {
            var key = mapping.Key(source, file, out var verified);
            return (Key: key, Verified: verified, file.SizeBytes);
        })).ToArray();
        if (mapping.AmbiguousFileNames || files.Length == 0 || files.Any(file => !file.Verified || file.SizeBytes is null) ||
            files.GroupBy(file => file.Key).Any(group => group.Select(file => file.SizeBytes).Distinct().Count() != 1))
        {
            return [];
        }
        var assets = files.Select(file => file.Key).ToHashSet(StringComparer.Ordinal);
        var proof = target.AssetKeys.Length > 0 ? Fingerprint(target.AssetKeys) : target.NoticeAssetFingerprint;
        if (proof.Length != 64 || proof.Any(character => !Uri.IsHexDigit(character)) || !NoticeTokens.Equal(proof, Fingerprint(assets)))
        {
            return [];
        }
        var current = CleanupScopes.Build(title with { Key = frozenKey, Sources = roots, Leaves = roots }, selected, selected,
            snapshot.Connections, target.ScopeKind, target.SeasonNumber, target.EpisodeNumber, mapping);
        if (current.Fingerprint != target.Fingerprint)
        {
            return [];
        }
        var sizes = files.GroupBy(file => file.Key).ToDictionary(group => group.Key, group => group.First().SizeBytes);
        return roots.Where(source => !target.SourceItemIds.Contains(source.Id) && source.Files.Count > 0 &&
            source.ProviderIds.All(pair => selected.All(root => !root.ProviderIds.TryGetValue(pair.Key, out var value) || value == pair.Value)) &&
            source.Files.All(file =>
            {
                var key = mapping.Key(source, file, out var verified);
                return verified && sizes.TryGetValue(key, out var size) && size == file.SizeBytes;
            }) && assets.SetEquals(source.Files.Select(file => mapping.Key(source, file, out _))))
            .Select(source => source.ConnectionId + ":" + source.LibraryId).Distinct(StringComparer.Ordinal).ToArray();
    }
}
