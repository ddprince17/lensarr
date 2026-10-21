using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Library API actions with explicit authorization and injected services.</summary>
/// <param name="queries">Indexed bounded reporting queries.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/library")]
public sealed class LibraryController(IReportingQueries queries) : ReportingControllerBase
{
    /// <summary>Returns a filtered, paged library with administrator-only metadata redacted for viewers.</summary>
    /// <param name="request">Validated search, filters, sorting and cursor boundary.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    public async Task<IActionResult> LibraryAsync([FromQuery] ListingRequest request, CancellationToken ct = default)
    {
        ApiValidation.Days(request.Days);
        var page = await queries.TitlesAsync(request, ct);
        return Ok(new
        {
            items = page.Items.Select(metric => ApiResponseMapping.TitleDto(metric, IsAdministrator)),
            page.HasMore,
            page.NextCursor,
            page.PageSize
        });
    }

    /// <summary>Returns named title-viewer metrics for administrators.</summary>
    /// <param name="key">The canonical catalog title key.</param>
    /// <param name="request">The reporting window and bounded viewer page.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("{key}/watchers")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> WatchersAsync([FromRoute] string key, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        ApiValidation.Days(request.Days);
        return Ok(await queries.ViewersAsync(key, request, ct));
    }
    /// <summary>Reads one bounded page of a source's physical file inventory on demand.</summary>
    [HttpGet("{key}/sources/{connectionId}/files")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> FilesAsync([FromRoute] string key, [FromRoute] string connectionId,
        [FromQuery] ListingRequest request, CancellationToken ct) => Ok(await queries.FilesAsync(key, connectionId, request, ct));

}
