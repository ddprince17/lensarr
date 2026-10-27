using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Accounts API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="passwordHasher">Salted local-account password hashing.</param>
/// <param name="listings">Bounded indexed document history queries.</param>
/// <param name="accountGate">Shared serialization with setup, login and lockout updates.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/accounts")]
public sealed class AccountsController(
    OperationGate gate,
    IReportingStore store,
    CleanupService cleanup,
    IPasswordHasher<LocalAccount> passwordHasher, IDocumentListing listings, AccountGate accountGate) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly AccountGate _accountGate = accountGate ?? throw new ArgumentNullException(nameof(accountGate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly IPasswordHasher<LocalAccount> _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));

    /// <summary>Lists local accounts without passwords or security stamps.</summary>
    /// <param name="request">The bounded page size, optional search and cursor.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ListAsync([FromQuery] ListingRequest request, CancellationToken ct)
    {
        var page = await listings.ReadAsync<LocalAccount>(request, cancellationToken: ct);
        var items = new List<object>();
        foreach (var account in page.Items)
        {
            var person = account.PersonId is null ? null : await _store.ReadAsync<Person>(account.PersonId, ct);
            items.Add(new
            {
                account.Id,
                account.Username,
                account.Role,
                account.PersonId,
                account.Disabled,
                personName = person?.Name
            });
        }
        return Ok(new
        {
            items,
            page.HasMore,
            page.NextCursor,
            page.PageSize
        });
    }

    /// <summary>Creates or updates an account while preserving an enabled administrator.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPut("{id}")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> SaveAccountAsync([FromRoute] string id, [FromBody] AccountInput input, CancellationToken ct)
    {
        if (input.Role is not ("viewer" or "admin"))
        {
            throw new ReportingException("Select viewer or admin.");
        }
        using var lease = await _gate.EnterAsync(ct);
        // Wait for provider operations before taking the account gate so pending edits cannot block login behind an import.
        using var accountLease = await _accountGate.EnterAsync(ct);
        var store = _store;
        var account = await store.ReadAsync<LocalAccount>(id, ct) ?? new LocalAccount { Id = id };
        AccountService.Validate(input.Username, input.Password ?? "placeholder-password");
        var all = await store.ReadAllAsync<LocalAccount>(ct);
        if (all.Any(x => x.Id != id && x.Username.Equals(input.Username, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ReportingException("That username is already used.");
        }
        if (account.Role == "admin" && (input.Role != "admin" || input.Disabled) && !all.Any(x => x.Id != id && x.Role == "admin" && !x.Disabled))
        {
            throw new ReportingException("Keep at least one enabled administrator.");
        }
        if (input.PersonId is not null && await store.ReadAsync<Person>(input.PersonId, ct) is null)
        {
            throw new ReportingException("Select an existing person to link this account.");
        }
        account.Username = input.Username.Trim();
        account.Role = input.Role;
        account.PersonId = input.PersonId;
        account.Disabled = input.Disabled;
        if (!string.IsNullOrEmpty(input.Password))
        {
            account.PasswordHash = _passwordHasher.HashPassword(account, input.Password);
            account.FailedAttempts = 0;
            account.LockedUntil = null;
        }
        if (account.PasswordHash.Length == 0)
        {
            throw new ReportingException("A new account requires a password.");
        }
        account.SecurityStamp = Guid.NewGuid().ToString("N");
        await store.WriteAsync(account, ct);
        await _cleanup.AuditAsync(Actor, "local-account.updated", account.Username, ct);
        return Ok();
    }
}
