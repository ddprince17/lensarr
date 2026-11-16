using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Renders entitled notice models without coupling core workflows to a web view engine.</summary>
public interface IReportRenderer
{
    /// <summary>Renders one personalized HTML notice with escaped content and an optional preservation link.</summary>
    /// <param name="report">The already entitled recipient notice, separated into requested and other titles.</param>
    /// <param name="applicationUrl">The configured public application root for authenticated keep requests.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The standalone HTML used by email delivery and HTML exports.</returns>
    Task<string> RenderAsync(RecipientReport report, string applicationUrl, CancellationToken cancellationToken);
    /// <summary>Renders the explicit email-only selection with truthful shown/total counts.</summary>
    /// <param name="email">The capped presentation, retaining full section counts and an optional private full-list link.</param>
    /// <param name="applicationUrl">The configured application root for authenticated keep requests.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>The escaped email HTML, without changing full report exports.</returns>
    Task<string> RenderEmailAsync(EmailNotice email, string applicationUrl, CancellationToken cancellationToken);

}
