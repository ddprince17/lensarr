using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace DavidHome.Lensarr.Security;

/// <summary>Provides no ambient identity on public notice routes; services verify explicit read and separately scoped write proofs.</summary>
/// <param name="options">Framework scheme options.</param>
/// <param name="logger">Framework authentication diagnostics.</param>
/// <param name="encoder">Framework URL encoding.</param>
public sealed class PublicNoticeAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <inheritdoc />
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
}
