using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Cleanup API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="operations">The bounded background operation queue.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="queries">Indexed bounded reporting queries.</param>
/// <param name="listings">Bounded indexed document history queries.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/cleanup")]
public sealed class CleanupController(OperationGate gate, IReportingStore store, BackgroundOperations operations, CleanupService cleanup, IReportingQueries queries, IDocumentListing listings) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly BackgroundOperations _operations = operations ?? throw new ArgumentNullException(nameof(operations));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));

    /// <summary>Evaluates a cleanup policy without approving or deleting media.</summary>
    /// <param name="policy">The requested inactivity, age, play-count and size conditions.</param>
    /// <param name="request">Search, eligibility filter and page cursor.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("preview")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> PreviewAsync([FromBody] CleanupPolicy policy, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        var page = await queries.CleanupAsync(policy, request, ct);
        return Ok(new
        {
            items = page.Items.Select(candidate => new
            {
                item = ApiResponseMapping.TitleDto(candidate.Metrics, true),
                candidate.Eligible,
                candidate.Reasons,
                candidate.Warnings
            }),
            page.HasMore,
            page.NextCursor,
            page.PageSize
        });
    }

    /// <summary>Lists or creates reviewed cleanup drafts.</summary>
    /// <param name="request">The bounded page size, optional search and cursor.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("batches")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> BatchesAsync([FromQuery] ListingRequest request, CancellationToken ct)
    {
        return Ok(await listings.ReadAsync<CleanupBatch>(request, cancellationToken: ct));
    }

    /// <summary>Lists or creates reviewed cleanup drafts.</summary>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("batches")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> CreateAsync([FromBody] BatchInput input, CancellationToken ct)
    {
        return Ok(await _cleanup.CreateAsync(input.Name, input.Policy, input.ItemKeys, Actor, ct));
    }

    /// <summary>Approves the exact reviewed inventory after explicit confirmation.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("batches/{id}/approve")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ApproveAsync([FromRoute] string id, [FromBody] ConfirmationInput input, CancellationToken ct)
    {
        ApiValidation.Confirm(input, "APPROVE DELETION");
        return Ok(await _cleanup.ApproveAsync(id, Actor, ct));
    }

    /// <summary>Confirms external notices and starts the captured waiting period.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("batches/{id}/notices")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ConfirmNoticesAsync([FromRoute] string id, [FromBody] ConfirmationInput input, CancellationToken ct)
    {
        ApiValidation.Confirm(input, "NOTICES SENT");
        return Ok(await _cleanup.ConfirmNoticesAsync(id, Actor, ct));
    }

    /// <summary>Queues an approved deletion after checking notices and the waiting period.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("batches/{id}/execute")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ExecuteAsync([FromRoute] string id, [FromBody] ConfirmationInput input, CancellationToken ct)
    {
        ApiValidation.Confirm(input, "DELETE MEDIA");
        var cleanup = _cleanup;
        var batch = await cleanup.RequiredAsync(id, ct);
        if (batch.Status != BatchStatus.Approved || batch.NoticesCompletedAt is null || batch.DeleteAfter > DateTimeOffset.UtcNow)
        {
            throw new ReportingException("Complete approval and the notice period before execution.", 409);
        }
        var actor = Actor;
        _operations.Enqueue((services, token) =>
            services.GetRequiredService<CleanupService>().ExecuteAsync(id, actor, token));
        return Accepted();
    }

    /// <summary>Cancels an unexecuted cleanup draft or approved plan.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("batches/{id}/cancel")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> CancelAsync([FromRoute] string id, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct);
        var batch = await _cleanup.RequiredAsync(id, ct);
        if (batch.Status is not (BatchStatus.Draft or BatchStatus.Approved))
        {
            throw new ReportingException("Only an unexecuted batch can be cancelled.", 409);
        }
        batch.Status = BatchStatus.Cancelled;
        await _store.WriteAsync(batch, ct);
        await _cleanup.AuditAsync(Actor, "batch.cancelled", id, ct);
        return Ok(batch);
    }

    /// <summary>Records a verified outcome for an uncertain deletion.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="key">The canonical catalog title key.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("batches/{id}/targets/{key}/resolve")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ResolveAsync([FromRoute] string id, [FromRoute] string key, [FromBody] OutcomeInput input, CancellationToken ct)
    {
        ApiValidation.Confirm(new ConfirmationInput(input.Confirmation), "VERIFIED OUTCOME");
        await _cleanup.ResolveAsync(id, key, input.FilesDeleted, Actor, ct);
        return Ok();
    }
}
