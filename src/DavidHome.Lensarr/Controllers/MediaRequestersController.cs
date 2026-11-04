using Asp.Versioning;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Administrator-only named request evidence, matching the visibility of title viewers and People.</summary>
/// <param name="queries">Indexed retained request reads; no provider is contacted.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/library/{key}/requesters")]
[Authorize(Policy = "admin")]
public sealed class MediaRequestersController(IMediaRequesterQueries queries) : ReportingControllerBase
{
    private readonly IMediaRequesterQueries queries = queries ?? throw new ArgumentNullException(nameof(queries));

    /// <summary>Reads one bounded page of request attribution for a canonical catalog root.</summary>
    /// <param name="key">The canonical movie or series key.</param>
    /// <param name="request">The bounded page and cursor controls.</param>
    /// <param name="ct">Cancellation requested by the client.</param>
    /// <returns>Retained request evidence and source freshness, without account secrets or contact details.</returns>
    [HttpGet]
    public async Task<IActionResult> ReadAsync([FromRoute] string key, [FromQuery] ListingRequest request, CancellationToken ct) =>
        Ok(await queries.ReadAsync(key, request, ct));
}
