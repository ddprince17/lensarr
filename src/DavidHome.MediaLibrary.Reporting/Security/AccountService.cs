using System.Security.Claims;
using System.Text.RegularExpressions;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>Local account setup, password verification, lockout and session revocation.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="hasher">Salted local password hashing and verification.</param>
/// <param name="gate">The shared gate that serializes operations affecting cleanup decisions.</param>
public sealed partial class AccountService(IReportingStore store, IPasswordHasher<LocalAccount> hasher, OperationGate gate)
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IPasswordHasher<LocalAccount> _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));

    /// <summary>Creates the first administrator and closes setup to subsequent attempts.</summary>
    /// <param name="username">The requested local login name.</param>
    /// <param name="password">The submitted local password; it is verified or hashed and never persisted as plaintext.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The newly created administrator account.</returns>
    public async Task<LocalAccount> SetupAsync(string username, string password, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct);
        if ((await _store.ReadAllAsync<LocalAccount>(ct)).Length > 0)
        {
            throw new ReportingException("Setup has already been completed.", 409);
        }
        Validate(username, password);
        var account = new LocalAccount { Username = username.Trim(), Role = "admin" };
        account.PasswordHash = _hasher.HashPassword(account, password);
        await _store.WriteAsync(account, ct);
        return account;
    }

    /// <summary>Verifies local credentials, persists lockout attempts and upgrades password hashes when needed.</summary>
    /// <param name="username">The requested local login name.</param>
    /// <param name="password">The submitted local password; it is verified or hashed and never persisted as plaintext.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The enabled, verified local account or a user-safe authentication error.</returns>
    public async Task<LocalAccount> LoginAsync(string username, string password, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct);
        var account = (await _store.ReadAllAsync<LocalAccount>(ct)).FirstOrDefault(x => x.Username.Equals(username.Trim(), StringComparison.OrdinalIgnoreCase));
        if (account is null)
        {
            // Spend comparable hashing work for unknown usernames.
            _hasher.VerifyHashedPassword(new LocalAccount(), DummyHash, password);
            throw new ReportingException("Invalid username or password.", 401);
        }
        if (account.Disabled || account.LockedUntil > DateTimeOffset.UtcNow)
        {
            throw new ReportingException("Invalid credentials or account temporarily locked.", 401);
        }
        var result = _hasher.VerifyHashedPassword(account, account.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            account.FailedAttempts++;
            account.LockedUntil = account.FailedAttempts >= 5 ? DateTimeOffset.UtcNow.AddMinutes(15) : null;
            await _store.WriteAsync(account, ct);
            throw new ReportingException("Invalid username or password.", 401);
        }
        account.FailedAttempts = 0;
        account.LockedUntil = null;
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            account.PasswordHash = _hasher.HashPassword(account, password);
        }
        await _store.WriteAsync(account, ct);
        return account;
    }

    private static readonly string DummyHash = new PasswordHasher<LocalAccount>().HashPassword(new LocalAccount(), Guid.NewGuid().ToString("N"));

    /// <summary>Enforces local username syntax and password length before account creation or update.</summary>
    /// <param name="username">The requested local login name.</param>
    /// <param name="password">The submitted local password; it is verified or hashed and never persisted as plaintext.</param>
    public static void Validate(string username, string password)
    {
        if (!UsernameRegex().IsMatch(username.Trim()) || password.Length is < 12 or > 128)
        {
            throw new ReportingException("Use a 3–64 character username (letters, numbers, dots, dashes, underscores) and a 12–128 character password.");
        }
    }

    /// <summary>Issues a nonpersistent role-bearing cookie with the account&apos;s revocation stamp.</summary>
    /// <param name="context">The HTTP authentication context for the signed-in account.</param>
    /// <param name="account">The verified local account whose role and security stamp are issued in a cookie.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public static Task SignInAsync(HttpContext context, LocalAccount account) => context.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, account.Id), new Claim(ClaimTypes.Name, account.Username),
            new Claim(ClaimTypes.Role, account.Role), new Claim("stamp", account.SecurityStamp)
        ], CookieAuthenticationDefaults.AuthenticationScheme)),
        new AuthenticationProperties { IsPersistent = false, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(12) });

    /// <summary>Rejects cookies for deleted, disabled or security-stamp-changed local accounts.</summary>
    /// <param name="context">The HTTP authentication context for the signed-in account.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task ValidateCookieAsync(CookieValidatePrincipalContext context)
    {
        var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var account = id is null ? null : await _store.ReadAsync<LocalAccount>(id, context.HttpContext.RequestAborted);
        if (account is null || account.Disabled || account.SecurityStamp != context.Principal!.FindFirstValue("stamp"))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync();
        }
    }

    /// <summary>Resolves the signed-in account&apos;s reviewed canonical-person link.</summary>
    /// <param name="context">The HTTP authentication context for the signed-in account.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The canonical person identifier, or null when the local account is not linked.</returns>
    public async Task<string?> PersonIdAsync(HttpContext context, CancellationToken ct)
    {
        var accountId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var account = accountId is null ? null : await _store.ReadAsync<LocalAccount>(accountId, ct);
        if (account?.PersonId is null)
        {
            return null;
        }
        var current = account.PersonId;
        var visited = new HashSet<string>();
        while (visited.Add(current) && await _store.ReadAsync<Person>(current, ct) is { MergedIntoId: { } next })
        {
            current = next;
        }

        return current;
    }

    [GeneratedRegex(@"^[a-zA-Z0-9_.-]{3,64}$")]
    private static partial Regex UsernameRegex();
}
