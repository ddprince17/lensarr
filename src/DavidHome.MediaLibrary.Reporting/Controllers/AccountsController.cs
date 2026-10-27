using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Administrator account management backed by standard Identity users and roles.</summary>
/// <param name="management">Application account workflows using Identity managers.</param>
/// <param name="listings">Bounded Identity user and role queries.</param>
/// <param name="store">Reviewed media-person display data.</param>
/// <param name="cleanup">Credential-free administrator audit operations.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/accounts")]
[Authorize(Policy = ApplicationRoles.Administrator)]
public sealed class AccountsController(AccountManagementService management, IdentityAccountListing listings,
    IReportingStore store, CleanupService cleanup) : ReportingControllerBase
{
    private readonly AccountManagementService _management = management ?? throw new ArgumentNullException(nameof(management));
    private readonly IdentityAccountListing _listings = listings ?? throw new ArgumentNullException(nameof(listings));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));

    /// <summary>Lists only safe Identity account fields and linked-person names for one page.</summary>
    /// <param name="request">The bounded page size, search and preceding page boundary.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>A cursor page with no password hashes, tokens or security stamps.</returns>
    [HttpGet]
    public async Task<IActionResult> ListAsync([FromQuery] ListingRequest request, CancellationToken ct)
    {
        var page = await _listings.ReadAsync(request, ct);
        var items = new List<AccountSummary>();
        foreach (var account in page.Items)
        {
            var person = account.PersonId is null ? null : await _store.ReadAsync<Person>(account.PersonId, ct);
            items.Add(account with { PersonName = person?.Name });
        }
        return Ok(page with { Items = [.. items] });
    }

    /// <summary>Uses Identity user, password-reset, role and lockout APIs for account administration.</summary>
    /// <param name="id">The Identity user identifier selected by the administrator.</param>
    /// <param name="input">The requested account changes.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>An empty successful result after a credential-free audit entry is recorded.</returns>
    [HttpPut("{id}")]
    public async Task<IActionResult> SaveAccountAsync([FromRoute] string id, [FromBody] AccountInput input, CancellationToken ct)
    {
        var user = await _management.SaveAsync(id, input, ct);
        await _cleanup.AuditAsync(Actor, "local-account.updated", user.UserName!, ct);
        return Ok();
    }
}
