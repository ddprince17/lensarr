using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>Creates credential-safe exception snapshots for structured logging.</summary>
public interface IExceptionDiagnostics
{
    /// <summary>Preserves exception types, causes and stack traces while removing a provider's credentials.</summary>
    /// <param name="exception">The caught failure, whose original details remain private.</param>
    /// <param name="connection">The provider whose saved credentials must be removed.</param>
    /// <returns>A sanitized exception suitable for an ILogger exception argument.</returns>
    Exception Sanitize(Exception exception, Connection connection);

    /// <summary>Removes all configured provider, AI and SMTP credentials at an application boundary.</summary>
    /// <param name="exception">The caught failure, whose original details remain private.</param>
    /// <param name="ct">Cancellation requested while reading the credential configuration.</param>
    /// <returns>A sanitized exception, omitting messages if credentials cannot be verified.</returns>
    Task<Exception> SanitizeAsync(Exception exception, CancellationToken ct = default);
}
