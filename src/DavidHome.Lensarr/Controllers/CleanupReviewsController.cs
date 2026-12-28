using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Short metadata requests and immutable bounded final-review pages.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/cleanup/batches/{id}/review")]
[Authorize(Policy = "admin")]
public sealed class CleanupReviewsController(ICleanupReviewStore reviews, TimeProvider clock, CleanupReviewWorker worker) : ReportingControllerBase
{
    /// <summary>Durably requests preparation without waiting for provider imports.</summary>
    [HttpPost]
    public async Task<IActionResult> PrepareAsync(string id, [FromBody] CleanupReviewInput input, CancellationToken ct)
    {
        var status = await reviews.RequestAsync(id, input.ExpectedRevision, input.LastSeenGeneration, input.Refresh, clock.GetUtcNow(), ct);
        if (status.Status == "queued" && status.EligibleAt <= clock.GetUtcNow())
        {
            worker.Notify();
        }
        return AcceptedAtRoute("CleanupReviewStatus", new { id, version = "1" }, status);
    }

    /// <summary>Reads current metadata without creating work or loading result bodies.</summary>
    [HttpGet("status", Name = "CleanupReviewStatus")]
    public async Task<IActionResult> StatusAsync(string id, CancellationToken ct)
    {
        return Ok(await reviews.StatusAsync(id, clock.GetUtcNow(), ct));
    }

    /// <summary>Reads one generation-bound page of captured items.</summary>
    [HttpGet("items")]
    public async Task<IActionResult> ItemsAsync(string id, [FromQuery] int revision, [FromQuery] long generation,
        [FromQuery] string? cursor, CancellationToken ct, [FromQuery] int pageSize = 25)
    {
        return Ok(await reviews.ItemsAsync(id, revision, generation, new ListingRequest { Cursor = cursor, PageSize = pageSize }, clock.GetUtcNow(), ct));
    }

    /// <summary>Reads one generation-bound page of captured actions.</summary>
    [HttpGet("items/{itemPosition:int}/actions")]
    public async Task<IActionResult> ActionsAsync(string id, int itemPosition, [FromQuery] int revision, [FromQuery] long generation,
        [FromQuery] string? cursor, CancellationToken ct, [FromQuery] int pageSize = 25)
    {
        return Ok(await reviews.ActionsAsync(id, revision, generation, itemPosition, new ListingRequest { Cursor = cursor, PageSize = pageSize }, clock.GetUtcNow(), ct));
    }

    /// <summary>Reads one generation-bound page of captured files.</summary>
    [HttpGet("items/{itemPosition:int}/actions/{actionPosition:int}/files")]
    public async Task<IActionResult> FilesAsync(string id, int itemPosition, int actionPosition, [FromQuery] int revision, [FromQuery] long generation,
        [FromQuery] string? cursor, CancellationToken ct, [FromQuery] int pageSize = 25)
    {
        return Ok(await reviews.FilesAsync(id, revision, generation, itemPosition, actionPosition, new ListingRequest { Cursor = cursor, PageSize = pageSize }, clock.GetUtcNow(), ct));
    }

    /// <summary>Reads one generation-bound page of captured episodes.</summary>
    [HttpGet("items/{itemPosition:int}/episodes")]
    public async Task<IActionResult> EpisodesAsync(string id, int itemPosition, [FromQuery] int revision, [FromQuery] long generation,
        [FromQuery] string? cursor, CancellationToken ct, [FromQuery] int pageSize = 25)
    {
        return Ok(await reviews.EpisodesAsync(id, revision, generation, itemPosition, new ListingRequest { Cursor = cursor, PageSize = pageSize }, clock.GetUtcNow(), ct));
    }
}
