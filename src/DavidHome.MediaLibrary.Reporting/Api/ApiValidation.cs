using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Shared reporting-window, confirmation and configured-URL validation.</summary>
internal static class ApiValidation
{
    internal static void Days(int? days)
    {
        if (days is < 1 or > 36500)
        {
            throw new ReportingException("Reporting days must be between 1 and 36,500.");
        }
    }

    internal static void Confirm(ConfirmationInput input, string expected)
    {
        if (input.Confirmation != expected)
        {
            throw new ReportingException("Enter the exact confirmation text: " + expected);
        }
    }

    internal static void ValidateUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new ReportingException("Use an absolute HTTP(S) base URL without credentials, query parameters or a fragment.");
        }
    }
}
