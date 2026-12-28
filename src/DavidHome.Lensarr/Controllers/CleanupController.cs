using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Administrator cleanup workflow with separate notice consent and final execution authorization.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/cleanup")]
[Authorize(Policy = "admin")]
public sealed class CleanupController(IReportingStore store, BackgroundOperations operations, CleanupService cleanup,
    IReportingQueries queries, IDocumentListing listings, CleanupWorkflowService workflow, CleanupLifecycleService lifecycle, ICleanupPlanOwnership ownership) : ReportingControllerBase
{
    /// <summary>Evaluates criteria without creating a plan or changing media.</summary>
    [HttpPost("preview")]
    public async Task<IActionResult> PreviewAsync([FromBody] CleanupPolicy policy, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        var page = await queries.CleanupAsync(policy, request, ct);
        return Ok(new
        {
            items = page.Items.Select(candidate => new { item = ApiResponseMapping.TitleDto(candidate.Metrics, true), candidate.Eligible, candidate.Reasons, candidate.Warnings, candidate.Eligibility, candidate.ActivePlan }),
            page.HasMore,
            page.NextCursor,
            page.PageSize
        });
    }

    /// <summary>Reviews explicit whole-title or finite child selections without creating drafts or provider actions.</summary>
    /// <param name="input">Captured policy and exact canonical keys; membership is verified in full without a user count limit.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Current authoritative action eligibility and independent policy states for each selected scope.</returns>
    [HttpPost("selections/preview")]
    public async Task<IActionResult> SelectionPreviewAsync([FromBody] CleanupSelectionInput input, CancellationToken ct)
    {
        if (input.ItemKeys is not { Length: > 0 } || input.ItemKeys.Any(string.IsNullOrWhiteSpace))
        {
            throw new ReportingException("Choose at least one explicit catalog scope.");
        }
        var candidates = await cleanup.PreviewSelectionsAsync(input.Policy, input.ItemKeys, ct);
        return Ok(new
        {
            items = candidates.Select(candidate => new
            {
                item = ApiResponseMapping.TitleDto(candidate.Metrics, true),
                candidate.Eligible,
                candidate.Reasons,
                candidate.Warnings,
                candidate.Eligibility,
                candidate.ActivePlan,
                fingerprint = candidate.Metrics.Item.Fingerprint
            })
        });
    }

    /// <summary>Returns a bounded administrator-only list of active plans owning one effective proposed scope.</summary>
    [HttpGet("ownership/plans")]
    public async Task<IActionResult> OwnersAsync([FromQuery] string itemKey, [FromQuery] string? cursor, CancellationToken ct, [FromQuery] int pageSize = 25, [FromQuery] string[]? libraryIds = null)
    {
        return Ok(await ownership.OwnersAsync(itemKey, new ListingRequest { Cursor = cursor, PageSize = pageSize }, ct, libraryIds));
    }

    /// <summary>Returns a bounded active or historical plan page.</summary>
    [HttpGet("batches")]
    public async Task<IActionResult> BatchesAsync([FromQuery] ListingRequest request, CancellationToken ct, [FromQuery] bool summaries = false)
    {
        if (summaries)
        {
            return Ok(await listings.ReadAsync<CleanupPlanSummary>(request, cancellationToken: ct));
        }
        return Ok(await listings.ReadAsync<CleanupBatch>(request, cancellationToken: ct));
    }

    /// <summary>Reads one bounded administrator-only page of the plan's frozen title records.</summary>
    [HttpGet("batches/{id}/targets")]
    public async Task<IActionResult> TargetsAsync(string id, [FromQuery] int revision, [FromQuery] string? version, [FromQuery] ListingRequest request, CancellationToken ct)
    {
        return Ok(await listings.CleanupTargetsAsync(id, revision, version, request, ct));
    }

    /// <summary>Creates an unapproved exact title selection.</summary>
    [HttpPost("batches")]
    public async Task<IActionResult> CreateAsync([FromBody] BatchInput input, CancellationToken ct)
    {
        if (input.ItemKeys.Any(key => key.Contains("~tv~", StringComparison.Ordinal)) &&
            (input.ScopeFingerprints is null || input.ItemKeys.Where(key => key.Contains("~tv~", StringComparison.Ordinal)).Any(key => !input.ScopeFingerprints.ContainsKey(key))))
        {
            throw new ReportingException("Refresh and review the exact finite episode inventory before creating a draft.", 409);
        }
        return Ok(await cleanup.CreateAsync(input.Name, input.Policy, input.ItemKeys, Actor, ct, input.ScopeFingerprints));
    }

    /// <summary>Returns server totals and editable notice defaults across all pages.</summary>
    [HttpGet("summary")]
    public async Task<IActionResult> SummaryAsync(CancellationToken ct)
    {
        var settings = await store.ReadAsync<AppSettings>("settings", ct) ?? new();
        return Ok(new { counts = await listings.CleanupCountsAsync(ct), settings.NoticeDays, settings.RequireNotices, smtpConfigured = !string.IsNullOrWhiteSpace(settings.Smtp.Host) });
    }

    /// <summary>Prepares notices and captures this plan's wait without authorizing any media changes.</summary>
    [HttpPost("batches/{id}/prepare-notices")]
    public async Task<IActionResult> PrepareNoticesAsync(string id, [FromBody] NoticePlanInput input, CancellationToken ct)
    {
        var batch = await workflow.StartNoticesAsync(id, Actor, ct, input.NoticeDays, input.ReadyEmail, input.RequireNotices, input.NotifyByEmail, input.ExpectedRevision);
        operations.CheckDeadline(batch);
        return Ok(batch);
    }

    /// <summary>Confirms externally delivered notices and starts the captured waiting period.</summary>
    [HttpPost("batches/{id}/notices")]
    public async Task<IActionResult> ConfirmNoticesAsync(string id, [FromBody] ConfirmationInput input, CancellationToken ct)
    {
        ApiValidation.Confirm(input, "NOTICES SENT");
        var batch = await workflow.ConfirmNoticesAsync(id, Actor, ct);
        operations.CheckDeadline(batch);
        return Ok(batch);
    }

    /// <summary>Consumes one fresh final review and queues its explicitly confirmed operations.</summary>
    [HttpPost("batches/{id}/execute")]
    public async Task<IActionResult> ExecuteAsync(string id, [FromBody] CleanupExecutionInput input, CancellationToken ct)
    {
        ApiValidation.Confirm(new ConfirmationInput(input.Confirmation), "DELETE MEDIA");
        await workflow.QueueExecutionAsync(id, input.ReviewId, Actor, ct);
        var actor = Actor;
        try
        {
            operations.Enqueue((services, token) => services.GetRequiredService<CleanupService>().ExecuteAsync(id, actor, token));
        }
        catch (ReportingException)
        {
            await workflow.ReleaseQueuedAsync(id, input.ReviewId, CancellationToken.None);
            throw;
        }
        return Accepted();
    }

    /// <summary>Durably stops future side-effect claims; an already claimed operation may complete.</summary>
    [HttpPost("batches/{id}/cancel")]
    public async Task<IActionResult> CancelAsync(string id, CancellationToken ct)
    {
        var batch = await workflow.CancelAsync(id, Actor, ct);
        return batch.Status == BatchStatus.Executing ? Accepted(batch) : Ok(batch);
    }

    /// <summary>Explicitly retries a failed or verified uncertain optional readiness email.</summary>
    [HttpPost("batches/{id}/ready-email/retry")]
    public async Task<IActionResult> RetryReadyEmailAsync(string id, [FromBody] ConfirmationInput input, CancellationToken ct)
    {
        ApiValidation.Confirm(input, "RESEND EMAIL");
        await lifecycle.RetryAsync(id, ct);
        return Accepted();
    }

    /// <summary>Records an independently verified file outcome without retrying provider operations.</summary>
    [HttpPost("batches/{id}/targets/{key}/resolve")]
    public async Task<IActionResult> ResolveAsync(string id, string key, [FromBody] OutcomeInput input, CancellationToken ct)
    {
        ApiValidation.Confirm(new ConfirmationInput(input.Confirmation), "VERIFIED OUTCOME");
        await cleanup.ResolveAsync(id, key, input.FilesDeleted, Actor, ct);
        return Ok();
    }

    /// <summary>Records independent verification of a single uncertain monitoring or deletion operation.</summary>
    [HttpPost("batches/{id}/targets/{key}/actions/{index:int}/resolve")]
    public async Task<IActionResult> ResolveActionAsync(string id, string key, int index, [FromBody] OutcomeInput input, CancellationToken ct)
    {
        ApiValidation.Confirm(new ConfirmationInput(input.Confirmation), "VERIFIED OUTCOME");
        await cleanup.ResolveActionAsync(id, key, index, input.FilesDeleted, Actor, ct);
        return Ok();
    }
}
