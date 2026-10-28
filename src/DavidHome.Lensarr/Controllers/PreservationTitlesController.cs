using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Searches explicit title selections and produces reviewable AI title proposals.</summary>
/// <param name="catalog">Available catalog titles and retained identities.</param>
/// <param name="store">AI configuration persistence.</param>
/// <param name="runtime">Demo and production feature boundaries.</param>
/// <param name="selector">The optional typed AI title-selection adapter.</param>
/// <param name="queries">Indexed bounded reporting queries.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/exceptions/titles")]
[Authorize(Policy = "admin")]
public sealed class PreservationTitlesController(CatalogService catalog, IReportingStore store, ReportingRuntime runtime, IExceptionTitleSelector selector, IReportingQueries queries) : ReportingControllerBase
{
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly IExceptionTitleSelector _selector = selector ?? throw new ArgumentNullException(nameof(selector));

    /// <summary>Searches the entire available movie/series catalog independently of reporting periods.</summary>
    /// <param name="request">The title search and cursor boundary.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Paged title labels and total matching/catalog counts.</returns>
    [HttpGet]
    public async Task<IActionResult> SearchAsync([FromQuery] ListingRequest request, CancellationToken ct = default) =>
        Ok(await queries.SearchTitlesAsync(request, ct));

    /// <summary>Resolves saved selections beyond the current search page, including retained unavailable entries.</summary>
    /// <param name="input">The explicit saved keys or aliases.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Current or retained display labels without provider secrets or playback data.</returns>
    [HttpPost("resolve")]
    public async Task<IActionResult> ResolveAsync([FromBody] TitleKeysInput input, CancellationToken ct)
    {
        PreservationTitles.Validate(input.ItemKeys);
        return Ok(await queries.ResolveTitlesAsync(input.ItemKeys, ct));
    }

    /// <summary>Proposes explicit titles using all available catalog metadata without saving a rule.</summary>
    /// <param name="input">The administrator's preservation prompt.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Locally validated title suggestions, explanations and catalog coverage.</returns>
    [HttpPost("ai-draft")]
    public async Task<IActionResult> SuggestAsync([FromBody] AiInput input, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            throw new ReportingException("OpenAI calls are disabled in the isolated demo. Add individual titles manually.");
        }

        if (string.IsNullOrWhiteSpace(input.Prompt) || input.Prompt.Length is < 3 or > 2000)
        {
            throw new ReportingException("Enter a prompt between 3 and 2,000 characters.");
        }

        var snapshot = await _catalog.ReadCatalogAsync(ct);
        var candidates = Candidates(snapshot);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var draft = await _selector.SelectAsync(input.Prompt, candidates, settings, ct);
        return Proposal(draft, snapshot);
    }

    /// <summary>Prepares bounded prompts covering the complete available catalog without a provider call.</summary>
    /// <param name="input">The administrator's preservation request.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Numbered portable prompts, their common fingerprint and full catalog count.</returns>
    [HttpPost("ai-prompts")]
    public async Task<IActionResult> ExportAiPromptsAsync([FromBody] AiInput input, CancellationToken ct)
    {
        PreservationAiPrompts.ValidatePrompt(input.Prompt);
        var snapshot = await _catalog.ReadCatalogAsync(ct);
        return Ok(ManualPreservationAi.ExportTitles(input.Prompt, Candidates(snapshot)));
    }

    /// <summary>Validates one pasted catalog-part reply using the original request and current title identities.</summary>
    /// <param name="input">The request, exported fingerprint, part number and untrusted reply.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Reviewable title suggestions for this part, without adding or saving selections.</returns>
    [HttpPost("ai-import")]
    public async Task<IActionResult> ImportAiTitlesAsync([FromBody] AiImportInput input, CancellationToken ct)
    {
        PreservationAiPrompts.ValidatePrompt(input.Prompt);
        var snapshot = await _catalog.ReadCatalogAsync(ct);
        var draft = ManualPreservationAi.ImportTitles(input.Prompt, input.RequestId, input.Part, input.Response, Candidates(snapshot));
        return Proposal(draft, snapshot);
    }

    private static TitleSelectionCandidate[] Candidates(CatalogSnapshot snapshot) =>
        [.. snapshot.Titles.Select(title => new TitleSelectionCandidate(title.Key, title.Title, title.Kind, title.Year,
            title.Genres, title.Tags, title.Collections, title.Ratings))];

    private IActionResult Proposal(TitleSelectionDraft draft, CatalogSnapshot snapshot)
    {
        var titles = snapshot.Titles.ToDictionary(title => title.Key);
        if (draft.Selections.Length > titles.Count || draft.Selections.Any(selection => !titles.ContainsKey(selection.ItemKey)) ||
            draft.Selections.DistinctBy(selection => selection.ItemKey).Count() != draft.Selections.Length)
        {
            throw new ReportingException("The AI proposal contains titles outside the available catalog. No exception was saved.", 502);
        }

        return Ok(new
        {
            items = draft.Selections.Select(selection => new
            {
                title = new PreservationTitle(selection.ItemKey, titles[selection.ItemKey].Title, titles[selection.ItemKey].Kind, titles[selection.ItemKey].Year, true),
                selection.Reason
            }),
            draft.Explanation,
            draft.UnresolvedTerms,
            catalogCount = titles.Count
        });
    }
}
