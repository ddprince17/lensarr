using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

internal static class TvResponseMapping
{
    internal static object Node(TvHierarchyNode node, bool admin, string? revision = null) => new
    {
        node.Key,
        node.SeasonNumber,
        node.EpisodeNumber,
        node.EpisodeCount,
        node.Complete,
        node.SourceItemIds,
        node.EpisodeKeys,
        assetKeys = admin ? node.AssetKeys : [],
        sourceLabels = admin ? node.SourceLabels : [],
        episodeFingerprints = admin ? node.EpisodeFingerprints : [],
        episodeAssets = admin ? node.EpisodeAssets : [],
        fingerprint = admin ? node.Candidate.Metrics.Item.Fingerprint : "",
        item = ApiResponseMapping.TitleDto(node.Candidate.Metrics, admin),
        node.Candidate.Eligible,
        node.Candidate.Reasons,
        node.Candidate.Warnings,
        revision
    };
}
