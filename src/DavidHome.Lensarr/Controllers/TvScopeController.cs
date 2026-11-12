using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Read-only exact root/season/episode details; child errors never fall back to root statistics.</summary>
/// <param name="queries">Indexed complete scoped reads.</param>
/// <param name="requesters">Retained scope-related request evidence.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/tv/{rootKey}/scopes/{scopeKey}")]
public sealed class TvScopeController(ITvScopeQueries queries, IMediaRequesterQueries requesters) : ReportingControllerBase
{
    /// <summary>Reads one exact scope overview without eager viewers, history, files or action certification.</summary>
    /// <param name="rootKey">The canonical movie or series root.</param>
    /// <param name="scopeKey">The exact root or child scope key.</param>
    /// <param name="request">Period and optional source/server scope.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Own scope metrics, small parent navigation and explicit supported sections.</returns>
    [HttpGet("overview")]
    public async Task<IActionResult> OverviewAsync(string rootKey, string scopeKey, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        var overview = await queries.OverviewAsync(rootKey, scopeKey, request, ct);
        return Ok(new
        {
            overview.Scope,
            item = ApiResponseMapping.TitleDto(overview.Item, IsAdministrator),
            overview.Parents,
            overview.Artwork,
            capabilities = overview.Capabilities with
            {
                Viewers = IsAdministrator && overview.Capabilities.Viewers,
                Files = IsAdministrator && overview.Capabilities.Files,
                RelatedRequests = IsAdministrator && overview.Capabilities.RelatedRequests,
                Preserve = IsAdministrator && scopeKey == rootKey
            }
        });
    }

    /// <summary>Pages canonical viewers of the actual requested scope.</summary>
    /// <param name="rootKey">The canonical root.</param>
    /// <param name="scopeKey">The exact scope.</param>
    /// <param name="request">Period, exact-source and page controls.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>One scope-bound viewer page.</returns>
    [HttpGet("viewers")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ViewersAsync(string rootKey, string scopeKey, [FromQuery] ListingRequest request, CancellationToken ct) =>
        Ok(await queries.ViewersAsync(rootKey, scopeKey, request, ct));

    /// <summary>Pages exact current file references for all or an intersecting source copy.</summary>
    /// <param name="rootKey">The canonical root.</param>
    /// <param name="scopeKey">The exact scope.</param>
    /// <param name="connectionId">An optional source connection intersection.</param>
    /// <param name="request">Exact source/server and bounded paging controls.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>One authorized file page with explicit source provenance.</returns>
    [HttpGet("files")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> FilesAsync(string rootKey, string scopeKey, [FromQuery] string? connectionId,
        [FromQuery] ListingRequest request, CancellationToken ct) => Ok(await queries.FilesAsync(rootKey, scopeKey, connectionId, request, ct));
    /// <summary>Pages only explicit retained season requests related to this scope.</summary>
    /// <param name="rootKey">The canonical root.</param>
    /// <param name="scopeKey">The validated catalog scope.</param>
    /// <param name="request">Bounded request-history continuation controls.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Original requester provenance, never invented episode attribution.</returns>
    [HttpGet("requesters")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> RequestersAsync(string rootKey, string scopeKey, [FromQuery] ListingRequest request, CancellationToken ct) =>
        Ok(await requesters.ReadScopeAsync(rootKey, scopeKey, request, ct));

}
