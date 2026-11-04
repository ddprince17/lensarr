namespace DavidHome.Lensarr.Models;

/// <summary>A bounded request-history page and source freshness for one catalog root.</summary>
/// <param name="TitleKey">The canonical root title key.</param>
/// <param name="Kind">Movie or series; TV requests are never episode-level evidence.</param>
/// <param name="Requests">One bounded page of distinct retained request events.</param>
/// <param name="Sources">Configured Seerr sources, including disabled or unavailable sources.</param>
/// <param name="HasProviderIds">Whether root catalog metadata has a usable typed request-provider identity.</param>
public sealed record MediaRequesterReport(string TitleKey, MediaKind Kind, CursorPage<MediaRequester> Requests, MediaRequestSource[] Sources, bool HasProviderIds);
