using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>People API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="accounts">Identity-backed reviewed media-person linkage.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="queries">Indexed bounded reporting queries.</param>
/// <param name="libraryAccess">Current permission views and reviewed typed access mutations.</param>
/// <param name="preferences">Atomic reviewed person preferences.</param>
/// <param name="duplicates">Reviewed profile merges and retained aliases.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/people")]
public sealed class PeopleController(
    OperationGate gate,
    IReportingStore store,
    CurrentPersonService accounts,
    CleanupService cleanup,
    IReportingQueries queries, PersonDuplicateService duplicates, PersonPreferenceService preferences, LibraryAccessService libraryAccess) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CurrentPersonService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly PersonDuplicateService _duplicates = duplicates ?? throw new ArgumentNullException(nameof(duplicates));

    /// <summary>Returns the same authorized bounded directory as the browse route.</summary>
    [HttpGet]
    public Task<IActionResult> PeopleAsync([FromQuery] ListingRequest request, CancellationToken ct) => BrowseAsync(request, ct);

    /// <summary>Searches basic profile choices without calculating playback metrics.</summary>
    [HttpGet("choices")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ChoicesAsync([FromQuery] ListingRequest request, CancellationToken ct) =>
        Ok(await queries.PersonChoicesAsync(request, ct));

    /// <summary>Searches, filters and sorts authorized people before selecting one page.</summary>
    /// <param name="query">The validated directory filters and pagination controls.</param>
    /// <param name="ct">Cancellation requested by the client or host shutdown.</param>
    /// <returns>One bounded page, continuation controls and platform choices.</returns>
    [HttpGet("browse")]
    public async Task<IActionResult> BrowseAsync([FromQuery] ListingRequest query, CancellationToken ct)
    {
        ApiValidation.Days(query.Days);
        var personId = IsAdministrator ? null : await _accounts.PersonIdAsync(HttpContext, ct) ?? "unlinked";
        var page = await queries.PeopleAsync(query, personId, ct);
        var connections = await _store.ReadAllAsync<Connection>(ct);
        return Ok(new
        {
            items = page.Items.Select(person => ApiResponseMapping.PersonDto(person, connections)),
            page.HasMore,
            page.NextCursor,
            page.PageSize,
            platforms = connections.Select(connection => connection.Kind).Distinct().Order().ToArray()
        });
    }

    /// <summary>Returns the requested person's selected playback and source details within the caller's access.</summary>
    /// <param name="id">The canonical person identifier.</param>
    /// <param name="request">The reporting window, optional canonical title/server history filters and history cursor.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The authorized person, a history page and reconciled source explanations.</returns>
    [HttpGet("{id}/activity")]
    public async Task<IActionResult> ActivityAsync([FromRoute] string id, [FromQuery] ListingRequest request, CancellationToken ct = default)
    {
        ApiValidation.Days(request.Days);
        if (!IsAdministrator && await _accounts.PersonIdAsync(HttpContext, ct) != id)
        {
            throw new ReportingException("Person not found.", 404);
        }

        var report = await queries.PersonDetailsAsync(id, request, ct);
        var connections = await _store.ReadAllAsync<Connection>(ct);
        return Ok(new
        {
            person = ApiResponseMapping.PersonDto(report.Person, connections),
            report.Activity,
            sources = report.Sources.Select(source => source with { Name = IsAdministrator ? source.Name : source.Provider.ToString() }),
            report.RequestCounts
        });
    }

    /// <summary>Reads current local permission sources and the complete bounded saved selection.</summary>
    [HttpGet("{id}/library-access")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> LibraryAccessAsync(string id, CancellationToken ct) => Ok(await libraryAccess.ReadAsync(id, ct));

    /// <summary>Searches known local libraries without calling a provider.</summary>
    [HttpGet("libraries")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> LibrariesAsync([FromQuery] string? personId, [FromQuery] string? search,
        [FromQuery] string? cursor, CancellationToken ct, [FromQuery] int pageSize = 50) =>
        Ok(await libraryAccess.CatalogAsync(personId, search, cursor, pageSize, ct));

    /// <summary>Updates reviewed person details and report entitlements.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPut("{id}")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> SavePersonAsync([FromRoute] string id, [FromBody] PersonInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 100 || input.Email?.Length > 254)
        {
            throw new ReportingException("Provide a name and a valid-length email address.");
        }
        await libraryAccess.SaveAsync(id, input.Name, input.Email, input.ReportEnabled, input.LibraryAccess,
            input.AllowedLibraryIds, input.LibraryAccessConfirmed, Actor, ct);
        return Ok();
    }

    /// <summary>Updates selected people’s reviewed preferences in one atomic commit.</summary>
    /// <param name="input">Selected canonical identifiers and explicit optional preference choices.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>Changed and unchanged counts for distinct selected people.</returns>
    [HttpPatch("bulk")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> BulkUpdateAsync([FromBody] BulkPeopleInput input, CancellationToken ct)
    {
        var result = await preferences.UpdateAsync(input.Ids, input.LibraryAccessConfirmed, input.ReportEnabled, Actor, ct, input.AccessAction);
        return Ok(new { changed = result.Changed, unchanged = result.Unchanged });
    }

    /// <summary>Merges two reviewed profiles while retaining destination entitlements.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("{id}/merge")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> MergePeopleAsync([FromRoute] string id, [FromBody] MergeInput input, CancellationToken ct)
    {
        await _duplicates.MergeAsync(id, input.TargetPersonId, input.MatchingEmail, Actor, ct, input.MatchingUsername);
        return Ok();
    }
}
