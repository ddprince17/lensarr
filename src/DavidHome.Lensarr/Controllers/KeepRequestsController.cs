using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>KeepRequests API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="accounts">Identity-backed reviewed media-person linkage.</param>
/// <param name="catalog">Coherent reconciled catalog snapshots.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="requests">Bounded keep rows and transactional request persistence.</param>
/// <param name="decisions">Versioned decisions with exact owned-rule changes.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/keep-requests")]
public sealed class KeepRequestsController(
    OperationGate gate,
    IReportingStore store,
    CurrentPersonService accounts,
    CatalogService catalog,
    CleanupService cleanup, IKeepRequestStore requests, KeepDecisionService decisions) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CurrentPersonService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));

    /// <summary>Lists entitled keep requests or submits a request for an accessible planned title.</summary>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost]
    public async Task<IActionResult> CreateKeepRequestAsync([FromBody] KeepInput input, CancellationToken ct)
    {
        var personId = await _accounts.PersonIdAsync(HttpContext, ct) ?? throw new ReportingException("An administrator must link your local account to a person first.", 403);
        using var lease = await _gate.EnterAsync(ct);
        var store = _store;
        var batch = await _cleanup.RequiredAsync(input.BatchId, ct);
        var snapshot = await _catalog.ReadAsync(ct);
        var person = snapshot.People.First(x => x.Id == personId);
        var report = ReportService.Build(batch, person, snapshot);
        if (batch.Status is not (BatchStatus.Notices or BatchStatus.Waiting or BatchStatus.Ready) || !report.Requested.Concat(report.Other).Any(x => x.ItemKey == input.ItemKey) || input.Reason.Length is < 3 or > 1000)
        {
            throw new ReportingException("Select a planned item you can access and provide a reason between 3 and 1,000 characters.");
        }
        var keep = new KeepRequest
        {
            Id = Identity.For(batch.Id, input.ItemKey, personId),
            BatchId = batch.Id,
            ItemKey = input.ItemKey,
            PersonId = personId,
            CapturedPersonName = person.Name,
            CapturedItemTitle = batch.Targets.Single(target => target.ItemKey == input.ItemKey).Title,
            TargetFingerprint = KeepDecisionRules.TargetFingerprint(batch.Targets.Single(target => target.ItemKey == input.ItemKey)),
            Reason = input.Reason,
            CreatedAt = DateTimeOffset.UtcNow
        };
        if (await store.ReadAsync<KeepRequest>(keep.Id, ct) is not null)
        {
            throw new ReportingException("You have already submitted a keep request for this item.", 409);
        }
        await store.WriteAsync(keep, ct);
        await _cleanup.AuditAsync(Actor, "keep-request.created", keep.Id, ct);
        return Ok(keep);
    }

    /// <summary>Lists entitled keep requests or submits a request for an accessible planned title.</summary>
    /// <param name="request">The bounded page size, optional search and cursor.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    public async Task<IActionResult> ListAsync([FromQuery] ListingRequest request, CancellationToken ct)
    {
        var personId = IsAdministrator ? null : await _accounts.PersonIdAsync(HttpContext, ct) ?? "unlinked";
        return Ok(await requests.ListAsync(request, personId, IsAdministrator, ct));
    }

    /// <summary>Records an administrator decision and preserves accepted titles.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("{id}/decision")]
    [RequestSizeLimit(8192)]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> DecideKeepRequestAsync([FromRoute] string id, [FromBody] KeepDecisionInput input, CancellationToken ct)
    {
        return Ok(await decisions.DecideAsync(id,
            new(input.Decision, input.ExpectedVersion, input.ExpectedPlanRevision, input.Reason, Actor), ct));
    }

    /// <summary>Atomically answers only the explicitly selected current pending requests.</summary>
    /// <param name="input">Bounded displayed keys and optimistic expectations.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Only authoritative committed selected rows, or a safe conflict with no partial writes.</returns>
    [HttpPost("decisions/bulk")]
    [RequestSizeLimit(65536)]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> DecideBulkAsync([FromBody] KeepBulkDecisionInput input, CancellationToken ct)
    {
        return Ok(await decisions.DecideBulkAsync(input.Items, input.Decision, Actor, ct));
    }

}
