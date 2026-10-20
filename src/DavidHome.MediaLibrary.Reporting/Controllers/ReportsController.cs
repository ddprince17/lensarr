using Asp.Versioning;
using System.Text;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Reports API actions with explicit authorization and injected services.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="accounts">Local authentication and reviewed person linkage.</param>
/// <param name="runtime">Immutable demo and production runtime flags.</param>
/// <param name="catalog">Coherent reconciled catalog snapshots.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="reports">Entitled notice generation and queued delivery.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/reports")]
public sealed class ReportsController(
    IReportingStore store,
    AccountService accounts,
    ReportingRuntime runtime,
    CatalogService catalog,
    CleanupService cleanup,
    ReportService reports) : ReportingControllerBase
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly AccountService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly ReportService _reports = reports ?? throw new ArgumentNullException(nameof(reports));

    /// <summary>Returns approved, entitled personalized notices for the caller.</summary>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    public async Task<IActionResult> ReportsForViewerAsync(CancellationToken ct)
    {
        var snapshot = await _catalog.ReadAsync(ct);
        var personId = await _accounts.PersonIdAsync(HttpContext, ct);
        var people = snapshot.People.Where(x => x.MergedIntoId is null && (IsAdministrator ? x.ReportEnabled : x.Id == personId)).ToArray();
        var batches = (await _store.ReadAllAsync<CleanupBatch>(ct)).Where(x => x.Status == BatchStatus.Approved).OrderByDescending(x => x.CreatedAt);
        return Ok(batches.SelectMany(batch => people.Select(p => ReportService.Build(batch, p, snapshot))));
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
        if (!IsAdministrator && batch.Status != BatchStatus.Approved)
        {
            return Forbid();
        }
        var snapshot = await _catalog.ReadAsync(ct);
        var person = snapshot.People.FirstOrDefault(x => x.Id == personId && x.MergedIntoId is null) ?? throw new ReportingException("Person not found.", 404);
        var report = ReportService.Build(batch, person, snapshot);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var csv = format == "csv";
        var content = csv ? ReportService.RenderCsv(report) : await _reports.RenderHtmlAsync(report, settings.ApplicationUrl, ct);
        return File(Encoding.UTF8.GetBytes(content), csv ? "text/csv; charset=utf-8" : "text/html; charset=utf-8", "library-notice." + (csv ? "csv" : "html"));
    }

    /// <summary>Builds administrator previews without sending notices.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("{id}/preview")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> PreviewAsync([FromRoute] string id, CancellationToken ct)
    {
        return Ok(await _reports.PreviewAsync(id, ct));
    }

    /// <summary>Queues notices for the approved plan's captured recipients.</summary>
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
        await _reports.QueueAsync(id, Actor, ct);
        return Accepted();
    }

    /// <summary>Lists notice acceptance and uncertain SMTP outcomes.</summary>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("deliveries")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> DeliveriesAsync(CancellationToken ct)
    {
        return Ok((await _store.ReadAllAsync<ReportDelivery>(ct)).Select(x => new
        { x.Id, x.BatchId, x.PersonId, x.Recipient, x.Status, x.CreatedAt, x.SentAt, x.Error }));
    }
}
