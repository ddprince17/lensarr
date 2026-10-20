using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>SMTP submission of a prepared removal notice; successful completion means server acceptance.</summary>
public interface IReportSender
{
    /// <summary>Submits the prepared notice and completes only after SMTP acceptance.</summary>
    /// <param name="delivery">The persisted, prepared recipient removal notice.</param>
    /// <param name="settings">Editable application analytics or provider configuration.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task representing submission; failure after sending can be an uncertain outcome.</returns>
    /// <remarks>Adapters translate expected SMTP protocol, authentication and connection failures into credential-safe domain errors. Unexpected defects and caller cancellation propagate.</remarks>
    Task SendAsync(ReportDelivery delivery, SmtpSettings settings, CancellationToken cancellationToken);
}
