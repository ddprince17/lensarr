using System.Security.Claims;
using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.PlexSetup;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Administrator-only, versioned routes for Plex-hosted authorization and server discovery.</summary>
/// <param name="setup">The scoped authorization coordinator with a factory-managed HTTP client.</param>
/// <param name="runtime">The runtime flags that prevent external calls in the isolated demo.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/connections/plex/setup")]
[Authorize(Policy = "admin")]
public sealed class PlexSetupController(PlexSetupService setup, ReportingRuntime runtime) : ReportingControllerBase
{
    private readonly PlexSetupService _setup = setup ?? throw new ArgumentNullException(nameof(setup));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private string Owner => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new ReportingException("Sign in again to set up Plex.", 401);

    /// <summary>Creates a short-lived authorization challenge for the signed-in administrator.</summary>
    /// <param name="input">The connection for which credentials are being requested.</param>
    /// <param name="ct">Cancellation requested by the HTTP client.</param>
    /// <returns>The Plex-hosted sign-in URL without a token.</returns>
    [HttpPost]
    public async Task<IActionResult> StartAsync([FromBody] PlexSetupInput input, CancellationToken ct)
    {
        EnsureLive();
        return Ok(await _setup.StartAsync(Owner, input.ConnectionId, ct));
    }

    /// <summary>Checks authorization and returns owned server choices without credentials.</summary>
    /// <param name="id">The opaque setup identifier issued to this administrator.</param>
    /// <param name="ct">Cancellation requested by the HTTP client.</param>
    /// <returns>The current status and any discovered server addresses.</returns>
    [HttpPost("{id}/status")]
    public async Task<IActionResult> StatusAsync([FromRoute] string id, CancellationToken ct)
    {
        EnsureLive();
        return Ok(await _setup.CheckAsync(Owner, id, ct));
    }

    /// <summary>Verifies the selected server's advertised addresses from the application host.</summary>
    /// <param name="id">The opaque setup identifier issued to this administrator.</param>
    /// <param name="input">The owned server selected from the status response.</param>
    /// <param name="ct">Cancellation requested by the HTTP client.</param>
    /// <returns>The reachable address and available libraries without a token.</returns>
    [HttpPost("{id}/server")]
    public async Task<IActionResult> SelectAsync([FromRoute] string id, [FromBody] PlexServerInput input, CancellationToken ct)
    {
        EnsureLive();
        return Ok(await _setup.SelectAsync(Owner, id, input.ServerId, ct));
    }

    /// <summary>Discards temporary credentials when an administrator cancels setup.</summary>
    /// <param name="id">The opaque setup identifier issued to this administrator.</param>
    /// <returns>An empty success response, including for an already expired attempt.</returns>
    [HttpDelete("{id}")]
    public IActionResult Cancel([FromRoute] string id)
    {
        _setup.Cancel(Owner, id);
        return NoContent();
    }

    private void EnsureLive()
    {
        if (_runtime.DemoMode)
        {
            throw new ReportingException("Plex sign-in is disabled in the isolated demo.");
        }
    }
}
