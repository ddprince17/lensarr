using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>Credential-safe response projections with viewer metadata redaction.</summary>
internal static class ApiResponseMapping
{
    internal static object TitleDto(TitleMetrics m, bool admin) => new
    {
        key = m.Item.Key,
        m.Item.Title,
        m.Item.ScopeKind,
        m.Item.ParentTitleKey,
        m.Item.SeasonNumber,
        m.Item.EpisodeNumber,
        m.Item.EpisodeCount,
        posterUrl = ImageUrl(m.Item.Sources.Select(source => source.PosterImage).FirstOrDefault(image => image is not null)),
        m.Item.Kind,
        m.Item.Year,
        m.Item.Genres,
        m.Item.Tags,
        m.Item.Collections,
        m.Item.Ratings,
        m.Item.LibraryIds,
        m.Item.FirstAvailableAt,
        m.Item.FirstObservedAt,
        m.Item.LatestAddedAt,
        m.Item.EstimatedBytes,
        m.Plays,
        m.NativeHistoryPlays,
        m.RecordedPlays,
        m.ProviderPlayCount,
        m.WatchHours,
        m.WatchTime,
        m.UniqueViewers,
        m.Completions,
        m.LastPlayedAt,
        protectedItem = m.ProtectionReasons.Length > 0,
        protectionReasons = admin ? m.ProtectionReasons : [],
        historyReliable = admin && m.HistoryReliable,
        m.Item.SharedAssetsVerified,
        viewerIds = admin ? m.ViewerIds : [],
        sources = admin ? m.Item.Sources.Select(x => new
        {
            x.Id,
            x.ConnectionId,
            x.ExternalId,
            x.LibraryId,
            x.LibraryName,
            x.ProviderIds,
            x.SourceAddedAt,
            files = m.Item.Leaves.Where(leaf => leaf.ConnectionId == x.ConnectionId &&
                (x.Kind is MediaKind.Movie or MediaKind.Episode ? leaf.Id == x.Id : leaf.SeriesExternalId == x.ExternalId))
                .SelectMany(leaf => leaf.Files).Take(250)
        }).ToArray() : []
    };

    internal static object PersonDto(PersonMetrics m, LibrarySnapshot snapshot) => PersonDto(m, snapshot.Connections);

    internal static object PersonDto(PersonMetrics m, Connection[] connections) => new
    {
        m.Person.Id,
        m.Person.Name,
        avatarUrl = ImageUrl(m.Accounts.Select(account => account.AvatarImage).FirstOrDefault(image => image is not null)),
        m.Person.Email,
        m.Person.ReportEnabled,
        m.Person.LibraryAccessConfirmed,
        m.Person.AllowedLibraryIds,
        m.Plays,
        m.NativeHistoryPlays,
        m.ProviderPlayCount,
        m.FavoriteBasis,
        m.RecordedPlays,
        m.WatchHours,
        m.WatchTime,
        m.UniqueTitles,
        m.FavoriteMovie,
        m.FavoriteSeries,
        m.LastPlayedAt,
        accounts = m.Accounts.Select(x => new
        {
            x.Id,
            x.ConnectionId,
            x.ExternalId,
            x.Name,
            x.Email,
            x.IdentityResolved,
            x.IsManaged,
            x.JoinedAt,
            provider = connections.FirstOrDefault(c => c.Id == x.ConnectionId)?.Kind
        })
    };

    private static string? ImageUrl(CachedImage? image) => image is null ? null : $"/api/v1/artwork/{image.Key}?v={image.Hash}";

    internal static object ConnectionDto(Connection x) => new
    {
        x.Id,
        x.Kind,
        x.Name,
        x.BaseUrl,
        hasSecret = x.SecretCiphertext.Length > 0,
        x.Enabled,
        x.MediaServerConnectionId,
        x.ServerIdentity,
        x.Version,
        x.LibraryIds,
        x.StorageRoots,
        x.SharedMediaGroupId,
        x.HistoryReliableSince,
        x.DeletionEnabled,
        x.UnmonitorBeforeDelete,
        x.LegacyQueryApiKey,
        x.ImportPlaybackReporting,
        x.HistoryImportDays,
        x.EstimateWatchTime,
        x.LastSuccessfulSync,
        x.LastAttempt,
        x.Error,
        x.Warnings
    };
}
