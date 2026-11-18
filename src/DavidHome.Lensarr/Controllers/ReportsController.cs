using Asp.Versioning;
using System.Text;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Reports API actions with explicit authorization and injected services.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="accounts">Identity-backed reviewed media-person linkage.</param>
/// <param name="runtime">Immutable demo and production runtime flags.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="reports">Entitled notice generation and queued delivery.</param>
/// <param name="listings">Bounded indexed document history queries.</param>
/// <param name="queries">Indexed recipient previews without playback-history reads.</param>
/// <param name="deliveries">Compact acceptance pages and current-plan progress.</param>
/// <param name="resolutions">Explicit never-notified recipient review and No Send, without resetting a plan.</param>
/// <param name="clock">The authoritative progress and retry deadline clock.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/reports")]
public sealed class ReportsController(
    IReportingStore store,
    CurrentPersonService accounts,
    ReportingRuntime runtime,
    CleanupService cleanup,
    ReportService reports, IDocumentListing listings, IReportingQueries queries, INoticeDeliveryQueries deliveries, TimeProvider clock, NoticeRecipientResolutionService resolutions) : ReportingControllerBase
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CurrentPersonService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly ReportService _reports = reports ?? throw new ArgumentNullException(nameof(reports));

    /// <summary>Returns active, entitled personalized notices for the caller.</summary>
    /// <param name="request">The bounded notice-history cursor.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    public async Task<IActionResult> ReportsForViewerAsync([FromQuery] ListingRequest request, CancellationToken ct)
    {
        var personId = await _accounts.PersonIdAsync(HttpContext, ct);
        if (personId is null)
        {
            return Ok(new CursorPage<RecipientReport>([], false, null, request.PageSize));
        }

        var batches = await listings.ReadAsync<CleanupBatch>(request with
        {
            Activity = "published"
        }, cancellationToken: ct);
        var reports = new List<RecipientReport>();
        foreach (var batch in batches.Items)
        {
            reports.AddRange((await queries.ReportsAsync(batch.Id, new()
            {
                PageSize = 1
            }, personId, ct)).Items);
        }

        return Ok(new CursorPage<RecipientReport>([.. reports], batches.HasMore, batches.NextCursor, request.PageSize));
    }

    /// <summary>Exports an entitled personalized notice as HTML or CSV.</summary>
    /// <param name="batchId">The reviewed cleanup plan identifier.</param>
    /// <param name="personId">The canonical recipient identifier.</param>
    /// <param name="format">The export format; csv selects CSV and other values select HTML.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("{batchId}/{personId}/export")]
    public async Task<IActionResult> ExportReportAsync([FromRoute] string batchId, [FromRoute] string personId, [FromQuery] string? format, CancellationToken ct)
    {
        if (!IsAdministrator && personId != await _accounts.PersonIdAsync(HttpContext, ct))
        {
            return Forbid();
        }
        var batch = await _cleanup.RequiredAsync(batchId, ct);
        if (!IsAdministrator && batch.Status is not (BatchStatus.Notices or BatchStatus.Waiting or BatchStatus.Ready))
        {
            return Forbid();
        }
        var report = (await queries.ReportsAsync(batchId, new()
        {
            PageSize = 1
        }, personId, ct)).Items.SingleOrDefault()
            ?? throw new ReportingException("Person not found.", 404);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var csv = format == "csv";
        var content = csv ? ReportService.RenderCsv(report) : await _reports.RenderHtmlAsync(report, settings.ApplicationUrl, ct);
        return File(Encoding.UTF8.GetBytes(content), csv ? "text/csv; charset=utf-8" : "text/html; charset=utf-8", "library-notice." + (csv ? "csv" : "html"));
    }

    /// <summary>Builds administrator previews without sending notices.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="request">The recipient search and cursor page.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("{id}/preview")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> PreviewAsync([FromRoute] string id, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        return Ok(await queries.AdminReportPreviewsAsync(id, request, ct));
    }

    /// <summary>Lists every captured recipient, including held identities without a current preview.</summary>
    [HttpGet("{id}/recipient-status")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> RecipientStatusAsync(string id, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        return Ok(await queries.NoticeRecipientStatusesAsync(id, request, clock.GetUtcNow(), ct));
    }

    /// <summary>Shows preparation totals without listing recipient records or queuing any mail.</summary>
    [HttpGet("{id}/preparation")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> PreparationAsync(string id, CancellationToken ct)
    {
        return Ok(await queries.NoticePreparationAsync(id, clock.GetUtcNow(), ct));
    }

    /// <summary>Reviews exactly one never-notified held captured recipient without issuing authority.</summary>
    [HttpGet("{id}/recipients/{personId}/review")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> HeldRecipientReviewAsync(string id, string personId, CancellationToken ct)
    {
        return Ok(await resolutions.ReviewAsync(id, personId, ct));
    }

    /// <summary>Explicitly approves current same-identity facts; a separate Send action is still required.</summary>
    [HttpPost("{id}/recipients/{personId}/review")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ApproveHeldRecipientAsync(string id, string personId, [FromBody] DavidHome.Lensarr.Api.NoticeRecipientReviewInput input, CancellationToken ct)
    {
        return Ok(await resolutions.ApproveAsync(id, personId, input.Revision, input.Fingerprint, Actor, ct));
    }

    /// <summary>Explicitly records No Send with a required reason; the recipient is not notified or accepted.</summary>
    [HttpPost("{id}/recipients/{personId}/exclude")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ExcludeHeldRecipientAsync(string id, string personId, [FromBody] DavidHome.Lensarr.Api.NoticeRecipientNoSendInput input, CancellationToken ct)
    {
        return Ok(await resolutions.ExcludeAsync(id, personId, input.Revision, input.Fingerprint, input.Reason, Actor, ct));
    }

    /// <summary>Shows admin-only eligibility facts for an explicit unchanged-recipient review.</summary>
    [HttpGet("{id}/recipient-review")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ReviewRecipientsAsync(string id, CancellationToken ct)
    {
        return Ok(await _reports.ReviewRecipientsAsync(id, ct));
    }

    /// <summary>Prepares a new notice revision without queuing mail or starting a wait.</summary>
    [HttpPost("{id}/recipient-review")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> PrepareRecipientRevisionAsync(string id, [FromBody] DavidHome.Lensarr.Api.NoticeRecipientReviewInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Fingerprint) || input.Fingerprint.Length != 64 || input.Revision < 0)
        {
            throw new ReportingException("Open Review recipients again before confirming.");
        }
        return Ok(await _reports.PrepareRecipientRevisionAsync(id, input.Revision, input.Fingerprint, Actor, ct));
    }

    /// <summary>Queues notices for the notice-stage plan's captured recipients.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("{id}/send")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> QueueAsync([FromRoute] string id, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            throw new ReportingException("Email sending is disabled in the isolated demo. Preview or export reports.");
        }
        var host = Request.Host.Value ?? "";
        var requestBase = host.Length > 0 && !host.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || "/\\?#@".Contains(character))
            ? Request.Scheme + "://" + Request.Host.ToUriComponent() + Request.PathBase.ToUriComponent() : null;
        return Accepted(await _reports.QueueAsync(id, Actor, ct, requestBase));
    }

    /// <summary>Lists notice acceptance and uncertain SMTP outcomes.</summary>
    /// <param name="request">The bounded page size, optional search and cursor.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <param name="batch">Optional exact current-plan status scope.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("deliveries")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> DeliveriesAsync([FromQuery] ListingRequest request, CancellationToken ct, [FromQuery] string? batch = null)
    {
        return Ok(await deliveries.ReadAsync(batch, request, _runtime.SmtpDelivery.MaximumAttempts, clock.GetUtcNow(), ct));
    }
    /// <summary>Requeues one known failed removal notice without changing its original message or waiting deadline.</summary>
    [HttpPost("deliveries/{id}/retry")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> RetryDeliveryAsync(string id, [FromBody] DavidHome.Lensarr.Api.ConfirmationInput input, CancellationToken ct)
    {
        DavidHome.Lensarr.Api.ApiValidation.Confirm(input, "RESEND NOTICE");
        if (_runtime.DemoMode)
        {
            throw new ReportingException("Email submission is disabled in demo mode.");
        }
        await _reports.RetryAsync(id, Actor, ct);
        return Accepted();
    }

    /// <summary>Reviews one exact bounded failed-only batch without sending mail.</summary>
    /// <param name="id">The current captured plan.</param>
    /// <param name="afterId">An optional explicit review continuation.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Eligible and blocked recipients plus the current snapshot fingerprint.</returns>
    [HttpGet("{id}/failed-retry")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ReviewFailedAsync(string id, [FromQuery] string? afterId, CancellationToken ct) =>
        Ok(await _reports.ReviewFailedAsync(id, afterId, ct));

    /// <summary>Atomically queues only eligible envelopes from the exact explicitly confirmed failed review.</summary>
    /// <param name="id">The unchanged captured plan.</param>
    /// <param name="input">The displayed revision, snapshot and explicit confirmation.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>A durable queue summary, never SMTP acceptance.</returns>
    [HttpPost("{id}/failed-retry")]
    [RequestSizeLimit(4096)]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> RetryFailedAsync(string id, [FromBody] DavidHome.Lensarr.Api.NoticeFailedRetryInput input, CancellationToken ct)
    {
        DavidHome.Lensarr.Api.ApiValidation.Confirm(new(input.Confirmation), "RETRY FAILED NOTICES");
        return Accepted(await _reports.RetryFailedBatchAsync(id, input.ExpectedRevision, input.Fingerprint, input.AfterId, Actor, ct));
    }

}
