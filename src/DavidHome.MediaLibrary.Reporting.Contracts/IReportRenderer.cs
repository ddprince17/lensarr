using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>Renders entitled notice models without coupling core workflows to a web view engine.</summary>
public interface IReportRenderer
{
    /// <summary>Renders one personalized HTML notice with escaped content and an optional preservation link.</summary>
    /// <param name="report">The already entitled recipient notice, separated into requested and other titles.</param>
    /// <param name="applicationUrl">The configured public application root for authenticated keep requests.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The standalone HTML used by email delivery and HTML exports.</returns>
    Task<string> RenderAsync(RecipientReport report, string applicationUrl, CancellationToken cancellationToken);
}
