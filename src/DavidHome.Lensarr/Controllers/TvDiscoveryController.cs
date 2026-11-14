using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Opt-in unified root/season/episode discovery with exact identities and bounded context.</summary>
/// <param name="queries">Indexed global discovery reads.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/tv/discover")]
public sealed class TvDiscoveryController(ITvDiscoveryQueries queries) : ReportingControllerBase
{
    /// <summary>Searches the whole catalog independently of implicit cleanup criteria.</summary>
    /// <param name="request">Raw search, type, ordering, period and bounded paging.</param>
    /// <param name="view">Grouped, movies, series, seasons or episodes.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Direct matches with at most two ancestors each.</returns>
    [HttpGet]
    public async Task<IActionResult> ReadAsync([FromQuery] ListingRequest request, [FromQuery] string view = "grouped", CancellationToken ct = default) =>
        Page(await queries.ReadAsync(view, Defaults(request), null, ct));

    /// <summary>Applies captured cleanup policy and inherited policy exclusion before search paging.</summary>
    /// <param name="policy">The captured cleanup criteria.</param>
    /// <param name="request">Raw search, filters, visible blocked-state toggle and paging.</param>
    /// <param name="view">The requested catalog presentation.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Current direct matches and structured policy decisions, without action authorization.</returns>
    [HttpPost("preview")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> PreviewAsync([FromBody] CleanupPolicy policy, [FromQuery] ListingRequest request,
        [FromQuery] string view = "grouped", CancellationToken ct = default) => Page(await queries.ReadAsync(view, Defaults(request), policy, ct));

    private ListingRequest Defaults(ListingRequest request) => HttpContext?.Request.Query.ContainsKey("pageSize") == true ? request :
        request with { PageSize = request.TitleKey is null ? 24 : 12 };

    private IActionResult Page(TvDiscoveryPage page) => Ok(new
    {
        items = page.Items.Select(hit => new
        {
            hit.Key,
            hit.Kind,
            hit.RootKey,
            hit.SeasonNumber,
            hit.EpisodeNumber,
            hit.Title,
            hit.DisplayTitle,
            root = ApiResponseMapping.TitleDto(hit.Root, IsAdministrator),
            item = ApiResponseMapping.TitleDto(hit.Item, IsAdministrator),
            hit.Path,
            hit.Artwork,
            hit.Eligibility,
            hit.CanReview,
            hit.CanReviewReason,
            preparedSelection = hit.PreparedSelection is null ? null : TvResponseMapping.PreparedNode(hit.PreparedSelection, IsAdministrator, page.Revision),
            hit.EpisodeCount,
            hit.SourceCount
        }),
        page.HasMore,
        page.NextCursor,
        page.PageSize,
        page.TotalCount,
        page.Revision
    });
}
