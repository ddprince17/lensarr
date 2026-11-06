using Asp.Versioning;
using DavidHome.Lensarr.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Anonymous health and embedded-version information for container smoke checks.</summary>
/// <param name="startup">Database-free readiness for the supervised preparation job.</param>
[ApiVersionNeutral]
[ApiController]
[AllowAnonymous]
[StartupPublic]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class HealthController(StartupState startup) : ControllerBase
{
    /// <summary>Returns the application health status and embedded semantic version.</summary>
    /// <returns>A successful JSON health response without application secrets or library data.</returns>
    [HttpGet("/health")]
    [AllowAnonymous]
    public IActionResult Get() => Ok(new { status = "healthy", version = ApplicationVersion.SemanticVersion });

    /// <summary>Reports operational readiness separately from HTTP liveness.</summary>
    /// <returns>Success after recovery commits, or an explicit unavailable preparation snapshot.</returns>
    [HttpGet("/ready")]
    public IActionResult Ready()
    {
        var snapshot = startup.Snapshot;
        if (!snapshot.Ready)
        {
            Response.Headers.RetryAfter = "5";
        }
        return StatusCode(snapshot.Ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable, snapshot);
    }
}
