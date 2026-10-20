using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Anonymous health and embedded-version information for container smoke checks.</summary>
[ApiVersionNeutral]
public sealed class HealthController : ReportingControllerBase
{
    /// <summary>Returns the application health status and embedded semantic version.</summary>
    /// <returns>A successful JSON health response without application secrets or library data.</returns>
    [HttpGet("/health")]
    [AllowAnonymous]
    public IActionResult Get() => Ok(new { status = "healthy", version = ApplicationVersion.SemanticVersion });
}
