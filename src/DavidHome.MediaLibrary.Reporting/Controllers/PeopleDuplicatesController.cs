using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Administrator review of unresolved shared-email profile matches.</summary>
/// <param name="queries">Indexed bounded duplicate metadata queries.</param>
/// <param name="duplicates">Reviewed identity decisions serialized with imports.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/people/duplicates")]
[Authorize(Policy = "admin")]
public sealed class PeopleDuplicatesController(IPersonDuplicateQueries queries, PersonDuplicateService duplicates) : ReportingControllerBase
{
    private readonly IPersonDuplicateQueries _queries = queries ?? throw new ArgumentNullException(nameof(queries));
    private readonly PersonDuplicateService _duplicates = duplicates ?? throw new ArgumentNullException(nameof(duplicates));

    /// <summary>Lists one searchable page of unresolved matches without reading playback history.</summary>
    /// <param name="request">Bounded search and cursor controls.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>One page of matching profile pairs.</returns>
    [HttpGet]
    public async Task<IActionResult> ListAsync([FromQuery] ListingRequest request, CancellationToken ct) =>
        Ok(await _queries.ReadAsync(request, ct));

    /// <summary>Keeps a reviewed shared-email pair separate across future imports.</summary>
    /// <param name="id">One profile in the pair.</param>
    /// <param name="input">The other profile and the expected shared email.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>An empty successful result.</returns>
    [HttpPost("{id}/keep-separate")]
    public async Task<IActionResult> KeepSeparateAsync([FromRoute] string id, [FromBody] KeepProfilesSeparateInput input, CancellationToken ct)
    {
        await _duplicates.KeepSeparateAsync(id, input.TargetPersonId, input.Email, Actor, ct);
        return Ok();
    }
}
