using System.Net;

namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A credential-safe HTTP failure that preserves the provider's status for remediation.</summary>
/// <param name="code">The upstream HTTP status without its response body or request URI.</param>
public class ProviderHttpException(HttpStatusCode code)
    : ReportingException($"The provider returned HTTP {(int)code}. Verify its URL, permissions and API credential.", 502)
{
    /// <summary>The upstream status, independent of the reporting API's own status.</summary>
    public HttpStatusCode ProviderStatusCode { get; } = code;
}
