using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Reviewed linkage of imported provider accounts to canonical people.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="links">Atomic reviewed account-linking and unlinking operations.</param>
/// <param name="queries">Bounded profile and account choices.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/external-users")]
public sealed class ExternalUsersController(
    IReportingStore store,
    PersonAccountService links, IReportingQueries queries) : ReportingControllerBase
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly PersonAccountService _links = links ?? throw new ArgumentNullException(nameof(links));

    /// <summary>Lists imported accounts and their current canonical links for an administrator's searchable picker.</summary>
    /// <param name="request">The search and bounded cursor page.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>Credential-free account identities and connection/person display information.</returns>
    [HttpGet]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> AccountsAsync([FromQuery] ListingRequest request, CancellationToken ct) =>
        Ok(await queries.AccountChoicesAsync(request, ct));

    /// <summary>Links an external account to a reviewed canonical person.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPut("{id}/person")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> LinkAccountAsync([FromRoute] string id, [FromBody] LinkInput input, CancellationToken ct)
    {
        await _links.LinkAsync(id, input.PersonId, input.PreviousPersonId, Actor, ct);
        return Ok();
    }

    /// <summary>Unlinks one imported account into its own profile, retaining its history.</summary>
    /// <param name="id">The stable provider-account document identifier.</param>
    /// <param name="personId">The expected current canonical person.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The independent profile identifier after the atomic adjustment.</returns>
    [HttpDelete("{id}/person")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> UnlinkAccountAsync([FromRoute] string id, [FromQuery] string personId, CancellationToken ct)
    {
        var person = await _links.UnlinkAsync(id, personId, Actor, ct);
        return Ok(new
        {
            personId = person.Id
        });
    }
}
