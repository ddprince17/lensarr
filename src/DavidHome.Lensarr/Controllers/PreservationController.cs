using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Preservation API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="runtime">Immutable demo and production runtime flags.</param>
/// <param name="catalog">Coherent reconciled catalog snapshots.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="interpreter">The optional constrained metadata-rule interpreter.</param>
/// <param name="listings">Bounded indexed document history queries.</param>
/// <param name="queries">Indexed catalog metadata queries.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/exceptions")]
public sealed class PreservationController(
    OperationGate gate,
    IReportingStore store,
    ReportingRuntime runtime,
    CatalogService catalog,
    CleanupService cleanup,
    IExceptionRuleInterpreter interpreter, IDocumentListing listings, IReportingQueries queries) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly IExceptionRuleInterpreter _interpreter = interpreter ?? throw new ArgumentNullException(nameof(interpreter));

    /// <summary>Lists manual and metadata preservation rules.</summary>
    /// <param name="request">The bounded page size, optional search and cursor.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ListAsync([FromQuery] ListingRequest request, CancellationToken ct)
    {
        return Ok(await listings.ReadAsync<Protection>(request, cancellationToken: ct));
    }

    /// <summary>Saves or removes an administrator-reviewed preservation rule.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPut("{id}")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> SaveProtectionAsync([FromRoute] string id, [FromBody] ProtectionInput input, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct);
        var snapshot = await _catalog.ReadCatalogAsync(ct);
        PreservationTitles.Validate(input.ItemKeys);
        var requested = input.ItemKeys.Concat(input.ItemKey is null ? [] : [input.ItemKey]).Distinct().ToArray();
        PreservationTitles.Validate(requested);
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 160 || (requested.Length == 0) == (input.Rule is null) || input.ExpiresAt <= DateTimeOffset.UtcNow || input.Prompt?.Length > 2000)
        {
            throw new ReportingException("Name the exception, choose individual titles or a metadata rule, and use a future expiration if supplied.");
        }
        var selected = PreservationTitles.Resolve(snapshot, requested);
        var previous = await _store.ReadAsync<Protection>(id, ct);
        var retained = previous is null ? [] : PreservationTitles.Resolve(snapshot, ProtectionService.ItemKeys(previous)).Select(title => title.Key).ToArray();
        if (selected.Any(title => !title.Available && !retained.Contains(title.Key)))
        {
            throw new ReportingException("A newly selected title is no longer in the catalog. Refresh selected titles and remove unavailable additions before saving.");
        }
        if (input.Rule is not null)
        {
            ProtectionService.Validate(input.Rule, ProtectionService.Vocabulary(snapshot.Titles, snapshot.Connections));
        }
        await _store.WriteAsync(new Protection
        {
            Id = id,
            Name = input.Name,
            ItemKey = input.ItemKeys.Length == 0 ? input.ItemKey : null,
            ItemKeys = input.ItemKeys.Length > 0 ? [.. selected.Select(title => title.Key)] : [],
            Rule = input.Rule,
            ExpiresAt = input.ExpiresAt,
            Prompt = input.Prompt,
            CreatedBy = Actor
        }, ct);
        await _cleanup.AuditAsync(Actor, "protection.saved", input.Name, ct);
        return Ok();
    }

    /// <summary>Saves or removes an administrator-reviewed preservation rule.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpDelete("{id}")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> DeleteAsync([FromRoute] string id, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct);
        await _store.DeleteAsync<Protection>(id, ct);
        await _cleanup.AuditAsync(Actor, "protection.deleted", id, ct);
        return Ok();
    }

    /// <summary>Returns imported metadata values supported by local preservation rules.</summary>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("vocabulary")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> VocabularyAsync(CancellationToken ct)
    {
        return Ok(await queries.VocabularyAsync(ct));
    }

    /// <summary>Previews locally validated metadata-rule matches.</summary>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("preview")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> PreviewRuleAsync([FromBody] RuleInput input, CancellationToken ct)
    {
        var snapshot = await _catalog.ReadCatalogAsync(ct);
        ProtectionService.Validate(input.Rule, ProtectionService.Vocabulary(snapshot.Titles, snapshot.Connections));
        return Ok(snapshot.Titles.Where(x => ProtectionService.Matches(input.Rule, x)).Select(x => new { x.Key, x.Title, x.Kind }));
    }

    /// <summary>Returns a constrained AI proposal for administrator review without saving it.</summary>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("ai-draft")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ProposeRuleAsync([FromBody] AiInput input, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            throw new ReportingException("OpenAI calls are disabled in the isolated demo. Use metadata rules and previews.");
        }
        var snapshot = await _catalog.ReadCatalogAsync(ct);
        var vocabulary = ProtectionService.Vocabulary(snapshot.Titles, snapshot.Connections);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var draft = await _interpreter.InterpretAsync(input.Prompt, vocabulary, settings, ct);
        ProtectionService.Validate(draft.Rule, vocabulary);
        return Ok(new
        {
            draft.Rule,
            draft.Explanation,
            draft.UnresolvedTerms,
            matches = snapshot.Titles.Where(x => ProtectionService.Matches(draft.Rule, x)).Select(x => new { x.Key, x.Title, x.Kind })
        });
    }

    /// <summary>Prepares a complete AI prompt for copy and paste without calling a provider.</summary>
    /// <param name="input">The administrator's preservation request.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A portable prompt and a fingerprint of its exact request and metadata.</returns>
    [HttpPost("ai-prompts")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ExportAiPromptsAsync([FromBody] AiInput input, CancellationToken ct)
    {
        PreservationAiPrompts.ValidatePrompt(input.Prompt);
        var snapshot = await _catalog.ReadCatalogAsync(ct);
        return Ok(ManualPreservationAi.ExportRule(input.Prompt, ProtectionService.Vocabulary(snapshot.Titles, snapshot.Connections)));
    }

    /// <summary>Validates a pasted AI rule and returns the existing review and matching-title preview.</summary>
    /// <param name="input">The original request, exported fingerprint and untrusted AI reply.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A validated editable proposal; no preservation exception is saved.</returns>
    [HttpPost("ai-import")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ImportAiRuleAsync([FromBody] AiImportInput input, CancellationToken ct)
    {
        PreservationAiPrompts.ValidatePrompt(input.Prompt);
        var snapshot = await _catalog.ReadCatalogAsync(ct);
        var vocabulary = ProtectionService.Vocabulary(snapshot.Titles, snapshot.Connections);
        var draft = ManualPreservationAi.ImportRule(input.Prompt, input.RequestId, input.Part, input.Response, vocabulary);
        return Ok(new
        {
            draft.Rule,
            draft.Explanation,
            draft.UnresolvedTerms,
            matches = snapshot.Titles.Where(title => ProtectionService.Matches(draft.Rule, title)).Select(title => new { title.Key, title.Title, title.Kind })
        });
    }
}
