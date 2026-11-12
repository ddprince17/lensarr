using Asp.Versioning;
using DavidHome.Lensarr.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Database-free preparation progress without credentials or library records.</summary>
/// <param name="startup">The supervised job's current public state.</param>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/startup")]
[AllowAnonymous]
[StartupPublic]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class StartupController(StartupState startup) : ControllerBase
{
    /// <summary>Returns public progress even while preparation has failed or is still running.</summary>
    /// <returns>The current phase, readiness and safe failure code.</returns>
    [HttpGet]
    public IActionResult Get() => Ok(startup.Snapshot);
}
