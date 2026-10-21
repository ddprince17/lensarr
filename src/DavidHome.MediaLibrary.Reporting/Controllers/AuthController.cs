using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Auth API actions with explicit authorization and injected services.</summary>
/// <param name="accounts">Local authentication and reviewed person linkage.</param>
/// <param name="antiforgery">Session-bound CSRF token generation.</param>
/// <param name="runtime">Immutable demo and production runtime flags.</param>
/// <param name="listings">Bounded setup-existence lookup.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
public sealed class AuthController(AccountService accounts, IAntiforgery antiforgery, ReportingRuntime runtime, IDocumentListing listings) : ReportingControllerBase
{
    private readonly AccountService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly IAntiforgery _antiforgery = antiforgery ?? throw new ArgumentNullException(nameof(antiforgery));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));

    /// <summary>Returns session identity and an antiforgery token without exposing credentials.</summary>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("session")]
    [AllowAnonymous]
    public async Task<IActionResult> SessionAsync(CancellationToken ct)
    {
        var csrf = _antiforgery.GetAndStoreTokens(HttpContext).RequestToken;
        return Ok(new
        {
            authenticated = HttpContext.User.Identity?.IsAuthenticated ?? false,
            setupRequired = (await listings.ReadAsync<LocalAccount>(new()
            {
                PageSize = 1
            }, cancellationToken: ct)).Items.Length == 0,
            username = HttpContext.User.Identity?.Name,
            role = IsAdministrator ? "admin" : "viewer",
            personId = await _accounts.PersonIdAsync(HttpContext, ct),
            csrf,
            demo = _runtime.DemoMode
        });
    }

    /// <summary>Creates and signs in the first administrator while setup is still available.</summary>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("setup")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> SetupAsync([FromBody] SetupInput input, CancellationToken ct)
    {
        var account = await _accounts.SetupAsync(input.Username, input.Password, ct);
        await AccountService.SignInAsync(HttpContext, account);
        return Ok(new
        {
            username = account.Username
        });
    }

    /// <summary>Authenticates a local account and issues the session cookie.</summary>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> LoginAsync([FromBody] LoginInput input, CancellationToken ct)
    {
        var account = await _accounts.LoginAsync(input.Username, input.Password, ct);
        await AccountService.SignInAsync(HttpContext, account);
        return Ok(new
        {
            username = account.Username
        });
    }

    /// <summary>Ends the current authenticated session.</summary>

    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("logout")]
    public async Task<IActionResult> LogoutAsync()
    {
        await HttpContext.SignOutAsync();
        return Ok();
    }
}
