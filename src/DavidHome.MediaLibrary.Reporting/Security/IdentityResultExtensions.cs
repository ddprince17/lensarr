using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Identity;

namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>Exposes Identity validation failures through the existing API error boundary.</summary>
public static class IdentityResultExtensions
{
    /// <summary>Rejects an unsuccessful Identity operation without implementing credential validation.</summary>
    /// <param name="result">The framework operation's validation result.</param>
    public static void RequireSuccess(this IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new ReportingException(string.Join(" ", result.Errors.Select(error => error.Description)));
        }
    }
}
