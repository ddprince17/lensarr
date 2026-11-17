namespace DavidHome.Lensarr.Models;

/// <summary>A known negative SMTP outcome before acceptance, distinct from an ambiguous transport failure.</summary>
/// <param name="message">A credential-safe, actionable description.</param>
/// <param name="temporary">Whether the server explicitly rejected temporarily or connection failed before submission.</param>
/// <param name="smtpCode">The structured SMTP status code when provided.</param>
/// <param name="retryAfter">A structured transport retry hint, never parsed from free text.</param>
/// <param name="innerException">The sanitized complete diagnostic cause.</param>
/// <param name="reason">The structured actionable category, never parsed from response text.</param>
public sealed class SmtpSubmissionException(string message, bool temporary, int? smtpCode = null, TimeSpan? retryAfter = null, Exception? innerException = null, SmtpFailureReason reason = SmtpFailureReason.Message)
    : ReportingException(message, 502, innerException)
{
    /// <summary>Whether automatic retry is safe before the configured attempt and notice deadline limits.</summary>
    public bool Temporary { get; } = temporary;
    /// <summary>The fixed numeric protocol response, without provider response text.</summary>
    public int? SmtpCode { get; } = smtpCode;
    /// <summary>An optional reliable transport retry period.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
    /// <summary>The safe actionable classification.</summary>
    public SmtpFailureReason Reason { get; } = reason;
}
