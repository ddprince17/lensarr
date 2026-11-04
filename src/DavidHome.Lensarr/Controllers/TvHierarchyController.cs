using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Bounded TV hierarchy, scoped eligibility and authorized exact-member history.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/tv/{key}")]
public sealed class TvHierarchyController(ITvHierarchyQueries hierarchy, IPlaybackScopeQueries history, CurrentPersonService people) : ReportingControllerBase
{
    /// <summary>Returns a bounded season page without selecting or modifying media.</summary>
    [HttpGet("seasons")]
    public async Task<IActionResult> SeasonsAsync(string key, [FromQuery] ListingRequest request, CancellationToken ct) =>
        Page(await hierarchy.ReadAsync(key, null, false, request, null, ct));

    /// <summary>Returns a bounded episode page; unknown seasons use the explicit unknown group.</summary>
    [HttpGet("seasons/{season}/episodes")]
    public async Task<IActionResult> EpisodesAsync(string key, string season, [FromQuery] ListingRequest request, CancellationToken ct) =>
        Page(await hierarchy.ReadAsync(key, Season(season), true, request, null, ct));

    /// <summary>Evaluates complete season scopes with current all-viewer leaf activity.</summary>
    [HttpPost("seasons/preview")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> SeasonPreviewAsync(string key, [FromBody] CleanupPolicy policy, [FromQuery] ListingRequest request, CancellationToken ct) =>
        Page(await hierarchy.ReadAsync(key, null, false, request, policy, ct));

    /// <summary>Evaluates exact episode scopes without authorizing provider operations.</summary>
    [HttpPost("seasons/{season}/episodes/preview")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> EpisodePreviewAsync(string key, string season, [FromBody] CleanupPolicy policy, [FromQuery] ListingRequest request, CancellationToken ct) =>
        Page(await hierarchy.ReadAsync(key, Season(season), true, request, policy, ct));

    /// <summary>Intersects authorized person history with complete server-resolved season/episode membership before paging.</summary>
    [HttpGet("seasons/{season:int}/history/{personId}")]
    public async Task<IActionResult> HistoryAsync(string key, int season, string personId, [FromQuery] int? episode,
        [FromQuery] ListingRequest request, CancellationToken ct)
    {
        if (!IsAdministrator && await people.PersonIdAsync(HttpContext, ct) != personId)
        {
            throw new ReportingException("You can only view your linked playback records.", 403);
        }
        var sources = await hierarchy.MembershipAsync(key, season, episode, ct);
        return Ok(await history.ActivityForSourcesAsync(personId, request with { TitleKey = key }, sources, ct));
    }

    private IActionResult Page(CursorPage<TvHierarchyNode> page) => Ok(new
    {
        items = page.Items.Select(node => new
        {
            node.Key,
            node.SeasonNumber,
            node.EpisodeNumber,
            node.EpisodeCount,
            node.Complete,
            node.SourceItemIds,
            node.EpisodeKeys,
            assetKeys = IsAdministrator ? node.AssetKeys : [],
            sourceLabels = IsAdministrator ? node.SourceLabels : [],
            episodeFingerprints = IsAdministrator ? node.EpisodeFingerprints : [],
            episodeAssets = IsAdministrator ? node.EpisodeAssets : [],
            fingerprint = IsAdministrator ? node.Candidate.Metrics.Item.Fingerprint : "",
            item = ApiResponseMapping.TitleDto(node.Candidate.Metrics, IsAdministrator),
            node.Candidate.Eligible,
            node.Candidate.Reasons,
            node.Candidate.Warnings
        }),
        page.HasMore,
        page.NextCursor,
        page.PageSize
    });

    private static int? Season(string season) => season == "unknown" ? null : int.TryParse(season, out var value) && value >= 0 ? value :
        throw new ReportingException("Choose a known season or the unknown-numbering group.");
}
