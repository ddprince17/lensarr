using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Lightweight globally paged TV discovery, deferred history and explicit finite selection review.</summary>
/// <param name="queries">Indexed current-catalog reads and finite scope certification.</param>
/// <param name="people">The caller's reviewed canonical-person linkage.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/tv")]
public sealed class TvBrowseController(ITvBrowseQueries queries, CurrentPersonService people) : ReportingControllerBase
{
    /// <summary>Returns current display summaries without certifying or selecting any media.</summary>
    /// <param name="request">Search, root, period, ordering and paging controls.</param>
    /// <param name="view">Seasons or episodes.</param>
    /// <param name="season">An optional season coordinate or unknown.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Only the requested page of lightweight TV rows.</returns>
    [HttpGet("browse")]
    public async Task<IActionResult> BrowseAsync([FromQuery] ListingRequest request, [FromQuery] string view = "seasons",
        [FromQuery] string? season = null, CancellationToken ct = default) =>
        Page(await queries.ReadAsync(view, season, Defaults(request), null, ct));

    /// <summary>Returns display summaries within captured cleanup/library filters without eager certification.</summary>
    /// <param name="policy">Captured cleanup and library conditions.</param>
    /// <param name="request">Search, root, ordering and paging controls.</param>
    /// <param name="view">Seasons or episodes.</param>
    /// <param name="season">An optional season coordinate or unknown.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A lightweight metadata page whose eligibility remains unknown until explicit review.</returns>
    [HttpPost("browse/preview")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> PreviewAsync([FromBody] CleanupPolicy policy, [FromQuery] ListingRequest request,
        [FromQuery] string view = "seasons", [FromQuery] string? season = null, CancellationToken ct = default) =>
        Page(await queries.ReadAsync(view, season, Defaults(request), policy, ct));

    /// <summary>Checks one explicitly selected finite scope using the displayed reporting revision.</summary>
    /// <param name="rootKey">The canonical parent series.</param>
    /// <param name="scopeKey">The exact server-issued season or episode key.</param>
    /// <param name="revision">The opaque revision returned by browsing.</param>
    /// <param name="policy">The captured cleanup conditions.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Current finite membership, proof and actual eligibility without authorizing mutations.</returns>
    [HttpPost("{rootKey}/scopes/{scopeKey}/preview")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ReviewAsync(string rootKey, string scopeKey, [FromQuery] string revision,
        [FromBody] CleanupPolicy policy, CancellationToken ct)
    {
        var review = await queries.ReviewAsync(rootKey, scopeKey, revision, policy, ct);
        return Ok(TvResponseMapping.Node(review.Node, true, review.Revision));
    }

    /// <summary>Pages actual catalog copies only when the history source picker is opened.</summary>
    /// <param name="rootKey">The canonical parent series.</param>
    /// <param name="scopeKey">The indexed season or episode.</param>
    /// <param name="request">Search and paging controls.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Credential-safe copy choices, without files or selection proof.</returns>
    [HttpGet("{rootKey}/scopes/{scopeKey}/sources")]
    public async Task<IActionResult> SourcesAsync(string rootKey, string scopeKey, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        var page = await queries.SourcesAsync(rootKey, scopeKey, request, ct);
        return Ok(page with
        {
            Items = [.. page.Items.Select(source => source with { ConnectionName = IsAdministrator ? source.ConnectionName : source.Provider.ToString() })]
        });
    }

    /// <summary>Returns only an authorized person's selected evidence for current scope membership.</summary>
    /// <param name="rootKey">The canonical parent series.</param>
    /// <param name="scopeKey">The indexed season or episode, including unknown numbering.</param>
    /// <param name="personId">The authorized canonical person.</param>
    /// <param name="request">Period, exact source copy and paging controls.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>One bounded page of selected playback evidence.</returns>
    [HttpGet("{rootKey}/scopes/{scopeKey}/history/{personId}")]
    public async Task<IActionResult> HistoryAsync(string rootKey, string scopeKey, string personId, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        if (!IsAdministrator && await people.PersonIdAsync(HttpContext, ct) != personId)
        {
            throw new ReportingException("You can only view your linked playback records.", 403);
        }
        return Ok(await queries.ActivityAsync(rootKey, scopeKey, personId, request, ct));
    }

    /// <summary>Returns chronological playback records across all authorized viewers of an exact catalog scope.</summary>
    /// <param name="rootKey">Canonical catalog root.</param>
    /// <param name="scopeKey">Exact root, season or episode scope.</param>
    /// <param name="request">Optional viewer and master-series season filters.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>At most four records, each identifying its viewer.</returns>
    [HttpGet("{rootKey}/scopes/{scopeKey}/history")]
    public async Task<IActionResult> AggregateHistoryAsync(string rootKey, string scopeKey, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        var person = await HistoryPersonAsync(ct);
        var page = await queries.HistoryAsync(rootKey, scopeKey, request, person, ct);
        return Ok(page with
        {
            Items = [.. page.Items.Select(record => record with { ConnectionName = IsAdministrator ? record.ConnectionName : record.MediaServer.ToString() })]
        });
    }

    /// <summary>Returns current catalog seasons for the master-series history filter.</summary>
    /// <param name="rootKey">Canonical master series.</param>
    /// <param name="request">Bounded paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>A bounded page of season choices.</returns>
    [HttpGet("{rootKey}/history/seasons")]
    public async Task<IActionResult> HistorySeasonsAsync(string rootKey, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        await HistoryPersonAsync(ct);
        return Ok(await queries.SeasonsAsync(rootKey, request, ct));
    }

    private async Task<string?> HistoryPersonAsync(CancellationToken ct)
    {
        if (IsAdministrator)
        {
            return null;
        }
        return await people.PersonIdAsync(HttpContext, ct)
            ?? throw new ReportingException("Link your account to view playback records.", 403);
    }

    private ListingRequest Defaults(ListingRequest request) => request.TitleKey is not null && !HttpContext.Request.Query.ContainsKey("pageSize") ?
        request with { PageSize = 12 } : request;

    private IActionResult Page(TvBrowsePage page) => Ok(new
    {
        items = page.Items.Select(node => new
        {
            node.Key,
            node.Kind,
            rootKey = node.Root.Item.Key,
            rootTitle = node.Root.Item.Title,
            rootYear = node.Root.Item.Year,
            rootItem = ApiResponseMapping.TitleDto(node.Root, IsAdministrator),
            node.Metrics.Item.SeasonNumber,
            node.Metrics.Item.EpisodeNumber,
            node.EpisodeCount,
            node.SourceCount,
            node.NumberingKnown,
            node.CanReview,
            node.CanReviewReason,
            reviewRequired = true,
            eligible = node.Eligibility.PolicyEligible == false || node.Eligibility.AncestorPolicyEligible == false ? false : (bool?)null,
            node.Eligibility,
            item = ApiResponseMapping.TitleDto(node.Metrics, false)
        }),
        page.TotalCount,
        page.HasMore,
        page.NextCursor,
        page.PageSize,
        page.Revision
    });
}
