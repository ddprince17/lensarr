using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Common MVC API behavior and authenticated actor information for reporting controllers.</summary>
[ApiController]
[Authorize]
public abstract class ReportingControllerBase : ControllerBase
{
    /// <summary>The authenticated administrator name used in audit records.</summary>
    protected string Actor => User.Identity?.Name ?? "system";

    /// <summary>Whether the authenticated principal has administrator privileges.</summary>
    protected bool IsAdministrator => User.IsInRole("admin");
}
