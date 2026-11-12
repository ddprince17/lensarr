using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Operations;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Versioned sign-in endpoints using ASP.NET Core Identity managers and cookies.</summary>
/// <param name="users">The framework user manager and indexed identity queries.</param>
/// <param name="signIn">The framework password sign-in, lockout and cookie manager.</param>
/// <param name="management">Application-specific first-administrator setup.</param>
/// <param name="people">Reviewed media-person linkage for the authenticated user.</param>
/// <param name="antiforgery">Session-bound CSRF token generation.</param>
/// <param name="runtime">Immutable demo and production runtime flags.</param>
/// <param name="startup">Whether reporting-person enrichment is available.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
[IdentityStartupAccess]
public sealed class AuthController(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn,
    AccountManagementService management, CurrentPersonService people, IAntiforgery antiforgery, ReportingRuntime runtime, StartupState startup) : ReportingControllerBase
{
    private readonly UserManager<ApplicationUser> _users = users ?? throw new ArgumentNullException(nameof(users));
    private readonly SignInManager<ApplicationUser> _signIn = signIn ?? throw new ArgumentNullException(nameof(signIn));
    private readonly AccountManagementService _management = management ?? throw new ArgumentNullException(nameof(management));
    private readonly CurrentPersonService _people = people ?? throw new ArgumentNullException(nameof(people));
    private readonly IAntiforgery _antiforgery = antiforgery ?? throw new ArgumentNullException(nameof(antiforgery));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));

    /// <summary>Returns Identity session information and an antiforgery token without exposing credentials.</summary>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The authenticated identity, reviewed person link and setup availability.</returns>
    [HttpGet("session")]
    [AllowAnonymous]
    public async Task<IActionResult> SessionAsync(CancellationToken ct)
    {
        var csrf = _antiforgery.GetAndStoreTokens(HttpContext).RequestToken;
        var reportingReady = startup.Snapshot.Ready;
        return Ok(new
        {
            authenticated = _signIn.IsSignedIn(User),
            setupRequired = !await _users.Users.AnyAsync(ct),
            username = User.Identity?.Name,
            role = IsAdministrator ? ApplicationRoles.Administrator : ApplicationRoles.Viewer,
            personId = reportingReady ? await _people.PersonIdAsync(HttpContext, ct) : null,
            personLinkPending = !reportingReady,
            csrf,
            demo = _runtime.DemoMode
        });
    }

    /// <summary>Creates the first administrator through Identity and signs in with its cookie manager.</summary>
    /// <param name="input">The administrator credentials validated by Identity.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The new administrator's username.</returns>
    [HttpPost("setup")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> SetupAsync([FromBody] SetupInput input, CancellationToken ct)
    {
        var user = await _management.SetupAsync(input.Username, input.Password, ct);
        await _signIn.SignInAsync(user, isPersistent: false);
        return Ok(new { username = user.UserName });
    }

    /// <summary>Uses Identity password verification, persisted lockout and standard cookie issuance.</summary>
    /// <param name="input">The submitted local username and password.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The signed-in username or a generic authentication failure.</returns>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> LoginAsync([FromBody] LoginInput input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await _signIn.PasswordSignInAsync(input.Username.Trim(), input.Password, isPersistent: false, lockoutOnFailure: true);
        if (!result.Succeeded)
        {
            throw new ReportingException("Invalid username or password.", 401);
        }
        return Ok(new { username = input.Username.Trim() });
    }

    /// <summary>Ends the application session through the framework sign-in manager.</summary>
    /// <returns>An empty successful result.</returns>
    [HttpPost("logout")]
    public async Task<IActionResult> LogoutAsync()
    {
        await _signIn.SignOutAsync();
        return Ok();
    }
}
