using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>KeepRequests API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="accounts">Identity-backed reviewed media-person linkage.</param>
/// <param name="catalog">Coherent reconciled catalog snapshots.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="listings">Bounded indexed document history queries.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/keep-requests")]
public sealed class KeepRequestsController(
    OperationGate gate,
    IReportingStore store,
    CurrentPersonService accounts,
    CatalogService catalog,
    CleanupService cleanup, IDocumentListing listings) : ReportingControllerBase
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
        if (batch.Status != BatchStatus.Approved || !report.Requested.Concat(report.Other).Any(x => x.ItemKey == input.ItemKey) || input.Reason.Length is < 3 or > 1000)
        {
            throw new ReportingException("Select a planned item you can access and provide a reason between 3 and 1,000 characters.");
        }
        var keep = new KeepRequest
        {
            Id = Identity.For(batch.Id, input.ItemKey, personId),
            BatchId = batch.Id,
            ItemKey = input.ItemKey,
            PersonId = personId,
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
        var page = await listings.ReadAsync<KeepRequest>(request, personId, ct);
        var items = new List<object>();
        foreach (var item in page.Items)
        {
            var person = await _store.ReadAsync<Person>(item.PersonId, ct);
            items.Add(new
            {
                item.Id,
                item.BatchId,
                item.ItemKey,
                item.PersonId,
                item.Reason,
                item.Status,
                item.CreatedAt,
                personName = person?.Name
            });
        }
        return Ok(new
        {
            items,
            page.HasMore,
            page.NextCursor,
            page.PageSize
        });
    }

    /// <summary>Records an administrator decision and preserves accepted titles.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("{id}/decision")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> DecideKeepRequestAsync([FromRoute] string id, [FromBody] KeepDecisionInput input, CancellationToken ct)
    {
        if (input.Decision is not ("accepted" or "declined"))
        {
            throw new ReportingException("Choose accepted or declined.");
        }
        using var lease = await _gate.EnterAsync(ct);
        var store = _store;
        var keep = await store.ReadAsync<KeepRequest>(id, ct) ?? throw new ReportingException("Keep request not found.", 404);
        keep.Status = input.Decision;
        var changes = new List<StoredChange> { ModelJson.Change(keep) };
        if (input.Decision == "accepted")
        {
            changes.Add(ModelJson.Change(new Protection
            {
                Id = Identity.For("keep", keep.Id),
                Name = "Accepted keep request",
                ItemKey = keep.ItemKey,
                CreatedBy = Actor
            }));
        }
        await store.CommitAsync(changes, ct);
        await _cleanup.AuditAsync(Actor, "keep-request." + input.Decision, id, ct);
        return Ok();
    }
}
