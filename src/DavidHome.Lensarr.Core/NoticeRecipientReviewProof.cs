using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Verifies unchanged frozen notice selections without granting cleanup authorization.</summary>
public static class NoticeRecipientReviewProof
{
    /// <summary>Checks that one issued frozen notice still represents the identical original plan selection.</summary>
    /// <param name="original">The original current canonical plan target, never recomputed or widened.</param>
    /// <param name="issued">The issued item with stripped private asset keys and opaque asset proof.</param>
    /// <returns>Whether all selected identities and the complete captured asset set match.</returns>
    public static bool MatchesIssued(CleanupTarget original, CleanupTarget issued) => original.Status == TargetStatus.Pending &&
        original.ItemKey == issued.ItemKey && original.ParentTitleKey == issued.ParentTitleKey && original.ScopeKind == issued.ScopeKind &&
        original.SeasonNumber == issued.SeasonNumber && original.EpisodeNumber == issued.EpisodeNumber && original.Fingerprint == issued.Fingerprint &&
        original.SourceItemIds.SequenceEqual(issued.SourceItemIds) && original.LibraryIds.SequenceEqual(issued.LibraryIds) &&
        original.EpisodeSourceItemIds.SequenceEqual(issued.EpisodeSourceItemIds) && original.AssetKeys.Length > 0 &&
        issued.NoticeAssetFingerprint.Length == 64 && NoticeTokens.Equal(NoticeAssetImpact.Fingerprint(original.AssetKeys), issued.NoticeAssetFingerprint);

    /// <summary>Checks selected source membership, canonical aliases and physical inventory for every frozen target.</summary>
    /// <param name="batch">The unchanged captured plan.</param>
    /// <param name="snapshot">Current inventory limited to that plan.</param>
    /// <returns>True only when rebuilding the original finite selection yields the exact captured proof.</returns>
    public static bool Matches(CleanupBatch batch, LibrarySnapshot snapshot)
    {
        foreach (var target in batch.Targets)
        {
            var key = target.ParentTitleKey ?? CleanupScopes.ParentKey(target.ItemKey);
            var title = snapshot.Titles.SingleOrDefault(title => title.Key == key || title.Aliases.Contains(key));
            if (title is null || target.SourceItemIds.Length == 0 || string.IsNullOrWhiteSpace(target.Fingerprint))
            {
                return false;
            }
            if (title.Key != key && (title.Kind != MediaKind.Movie || target.ScopeKind != CleanupScopeKind.WholeTitle))
            {
                return false;
            }
            var available = snapshot.Sources.Where(source => source.Available &&
                snapshot.Connections.Any(connection => connection.Id == source.ConnectionId && connection.Enabled)).ToDictionary(source => source.Id);
            var roots = title.Sources.Where(source => available.ContainsKey(source.Id)).Select(source => available[source.Id]).ToArray();
            var selected = target.ScopeKind == CleanupScopeKind.WholeTitle
                ? roots.Where(source => target.SourceItemIds.Contains(source.Id)).ToArray()
                : roots.Where(source => snapshot.Sources.Any(leaf => target.SourceItemIds.Contains(leaf.Id) && leaf.Kind == MediaKind.Episode &&
                    leaf.ConnectionId == source.ConnectionId && leaf.SeriesExternalId == source.ExternalId && leaf.LibraryId == source.LibraryId)).ToArray();
            if (selected.Length == 0 || target.ScopeKind == CleanupScopeKind.WholeTitle &&
                selected.Length != target.SourceItemIds.Distinct(StringComparer.Ordinal).Count() ||
                !selected.Select(source => source.ConnectionId + ":" + source.LibraryId).ToHashSet(StringComparer.Ordinal).SetEquals(target.LibraryIds))
            {
                return false;
            }
            var leaves = title.Kind == MediaKind.Movie ? roots : snapshot.Sources.Where(source => source.Available && source.Kind == MediaKind.Episode &&
                roots.Any(root => root.ConnectionId == source.ConnectionId && root.ExternalId == source.SeriesExternalId && root.LibraryId == source.LibraryId)).ToArray();
            var selectedLeaves = title.Kind == MediaKind.Movie ? selected : leaves.Where(leaf =>
                selected.Any(root => root.ConnectionId == leaf.ConnectionId && root.ExternalId == leaf.SeriesExternalId && root.LibraryId == leaf.LibraryId) &&
                (target.ScopeKind == CleanupScopeKind.WholeTitle || leaf.SeasonNumber == target.SeasonNumber &&
                    (target.ScopeKind == CleanupScopeKind.Season || leaf.EpisodeNumber == target.EpisodeNumber))).ToArray();
            if (title.Kind == MediaKind.Series && (!selectedLeaves.Select(leaf => leaf.Id).ToHashSet(StringComparer.Ordinal).SetEquals(target.EpisodeSourceItemIds) ||
                target.ScopeKind != CleanupScopeKind.WholeTitle && !selectedLeaves.Select(leaf => leaf.Id).ToHashSet(StringComparer.Ordinal).SetEquals(target.SourceItemIds)))
            {
                return false;
            }
            var frozen = title with { Key = key, Sources = roots, Leaves = leaves };
            var current = CleanupScopes.Build(frozen, selected, selectedLeaves, snapshot.Connections, target.ScopeKind, target.SeasonNumber, target.EpisodeNumber);
            if (current.Fingerprint != target.Fingerprint || target.AssetKeys.Length == 0 ||
                !current.AssetKeys.ToHashSet(StringComparer.Ordinal).SetEquals(target.AssetKeys))
            {
                return false;
            }
        }
        return batch.Targets.Count > 0;
    }
}
