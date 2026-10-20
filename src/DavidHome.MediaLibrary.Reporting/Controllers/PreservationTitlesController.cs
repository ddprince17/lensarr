using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Searches explicit title selections and produces reviewable AI title proposals.</summary>
/// <param name="catalog">Available catalog titles and retained identities.</param>
/// <param name="store">AI configuration persistence.</param>
/// <param name="runtime">Demo and production feature boundaries.</param>
/// <param name="selector">The optional typed AI title-selection adapter.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/exceptions/titles")]
[Authorize(Policy = "admin")]
public sealed class PreservationTitlesController(CatalogService catalog, IReportingStore store, ReportingRuntime runtime, IExceptionTitleSelector selector) : ReportingControllerBase
{
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly IExceptionTitleSelector _selector = selector ?? throw new ArgumentNullException(nameof(selector));

    /// <summary>Searches the entire available movie/series catalog independently of reporting periods.</summary>
    /// <param name="search">Free text matching title, release year or movie/series type.</param>
    /// <param name="page">The requested page.</param>
    /// <param name="pageSize">The requested page size, bounded to 50.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Paged title labels and total matching/catalog counts.</returns>
    [HttpGet]
    public async Task<IActionResult> SearchAsync([FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        if (search?.Length > 300) throw new ReportingException("Use a title search of at most 300 characters.");
        var snapshot = await _catalog.ReadCatalogAsync(ct);
        var terms = (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var titles = snapshot.Titles.Where(title => terms.All(term =>
            $"{title.Title} {title.Year} {(title.Kind == MediaKind.Series ? "TV series show" : "movie film")}".Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(title => title.Title, StringComparer.OrdinalIgnoreCase).ThenBy(title => title.Year).ThenBy(title => title.Key).ToArray();
        pageSize = Math.Clamp(pageSize, 1, 50);
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling((double)titles.Length / pageSize)));
        return Ok(new
        {
            items = titles.Skip((page - 1) * pageSize).Take(pageSize).Select(title => new PreservationTitle(title.Key, title.Title, title.Kind, title.Year, true)),
            total = titles.Length,
            catalogTotal = snapshot.Titles.Length,
            page,
            pageSize
        });
    }

    /// <summary>Resolves saved selections beyond the current search page, including retained unavailable entries.</summary>
    /// <param name="input">The explicit saved keys or aliases.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Current or retained display labels without provider secrets or playback data.</returns>
    [HttpPost("resolve")]
    public async Task<IActionResult> ResolveAsync([FromBody] TitleKeysInput input, CancellationToken ct)
    {
        PreservationTitles.Validate(input.ItemKeys);
        return Ok(PreservationTitles.Resolve(await _catalog.ReadCatalogAsync(ct), input.ItemKeys));
    }

    /// <summary>Proposes explicit titles using all available catalog metadata without saving a rule.</summary>
    /// <param name="input">The administrator's preservation prompt.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Locally validated title suggestions, explanations and catalog coverage.</returns>
    [HttpPost("ai-draft")]
    public async Task<IActionResult> SuggestAsync([FromBody] AiInput input, CancellationToken ct)
    {
        if (_runtime.DemoMode) throw new ReportingException("OpenAI calls are disabled in the isolated demo. Add individual titles manually.");
        if (string.IsNullOrWhiteSpace(input.Prompt) || input.Prompt.Length is < 3 or > 2000)
            throw new ReportingException("Enter a prompt between 3 and 2,000 characters.");
        var snapshot = await _catalog.ReadCatalogAsync(ct);
        var candidates = snapshot.Titles.Select(title => new TitleSelectionCandidate(title.Key, title.Title, title.Kind, title.Year,
            title.Genres, title.Tags, title.Collections, title.Ratings)).ToArray();
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var draft = await _selector.SelectAsync(input.Prompt, candidates, settings, ct);
        var titles = snapshot.Titles.ToDictionary(title => title.Key);
        if (draft.Selections.Length > candidates.Length || draft.Selections.Any(selection => !titles.ContainsKey(selection.ItemKey)) ||
            draft.Selections.DistinctBy(selection => selection.ItemKey).Count() != draft.Selections.Length)
            throw new ReportingException("The AI proposal contains titles outside the available catalog. No exception was saved.", 502);
        return Ok(new
        {
            items = draft.Selections.Select(selection => new
            {
                title = new PreservationTitle(selection.ItemKey, titles[selection.ItemKey].Title, titles[selection.ItemKey].Kind, titles[selection.ItemKey].Year, true),
                selection.Reason
            }),
            draft.Explanation,
            draft.UnresolvedTerms,
            catalogCount = candidates.Length
        });
    }
}
