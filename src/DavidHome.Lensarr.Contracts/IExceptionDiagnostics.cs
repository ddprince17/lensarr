using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Creates credential-safe exception snapshots for structured logging.</summary>
public interface IExceptionDiagnostics
{
    /// <summary>Preserves exception types, causes and stack traces while removing a provider's credentials.</summary>
    /// <param name="exception">The caught failure, whose original details remain private.</param>
    /// <param name="connection">The provider whose saved credentials must be removed.</param>
    /// <returns>A sanitized exception suitable for an ILogger exception argument.</returns>
    Exception Sanitize(Exception exception, Connection connection);

    /// <summary>Redacts provider credentials from bounded troubleshooting text intended for an administrator.</summary>
    /// <param name="text">Provider text that must not be displayed before redaction.</param>
    /// <param name="connection">The provider configuration, including any unsaved protected credential.</param>
    /// <returns>Credential-safe text, or an omission notice when redaction cannot be verified.</returns>
    string SanitizeText(string text, Connection connection);

    /// <summary>Removes all configured provider, AI and SMTP credentials at an application boundary.</summary>
    /// <param name="exception">The caught failure, whose original details remain private.</param>
    /// <param name="ct">Cancellation requested while reading the credential configuration.</param>
    /// <returns>A sanitized exception, omitting messages if credentials cannot be verified.</returns>
    Task<Exception> SanitizeAsync(Exception exception, CancellationToken ct = default);
}
