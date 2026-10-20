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
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/external-users")]
public sealed class ExternalUsersController(
    IReportingStore store,
    PersonAccountService links) : ReportingControllerBase
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly PersonAccountService _links = links ?? throw new ArgumentNullException(nameof(links));

    /// <summary>Lists imported accounts and their current canonical links for an administrator's searchable picker.</summary>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>Credential-free account identities and connection/person display information.</returns>
    [HttpGet]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> AccountsAsync(CancellationToken ct)
    {
        var connections = (await _store.ReadAllAsync<Connection>(ct)).ToDictionary(connection => connection.Id);
        var people = (await _store.ReadAllAsync<Person>(ct)).ToDictionary(person => person.Id);
        var users = await _store.ReadAllAsync<ExternalUser>(ct);
        return Ok(users.OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase).ThenBy(user => user.Id).Select(user =>
        {
            var personId = Identity.PersonId(user.PersonId, people);
            var connection = connections.GetValueOrDefault(user.ConnectionId);
            return new
            {
                user.Id,
                user.ConnectionId,
                user.ExternalId,
                name = string.IsNullOrWhiteSpace(user.Name) ? "Account " + user.ExternalId : user.Name,
                user.Email,
                user.IdentityResolved,
                user.IsManaged,
                user.JoinedAt,
                user.ExpiresAt,
                user.MembershipStatus,
                provider = connection?.Kind.ToString().ToLowerInvariant() ?? "unknown",
                connectionName = connection?.Name ?? "Removed connection",
                personId,
                personName = people.GetValueOrDefault(personId)?.Name
            };
        }));
    }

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
        return Ok(new { personId = person.Id });
    }
}
