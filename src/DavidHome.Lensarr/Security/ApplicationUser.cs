using Microsoft.AspNetCore.Identity;

namespace DavidHome.Lensarr.Security;

/// <summary>An ASP.NET Core Identity user with a reviewed media-person link.</summary>
public sealed class ApplicationUser : IdentityUser
{
    /// <summary>The canonical media person whose personal reporting this account may access.</summary>
    public string? PersonId { get; set; }
}
