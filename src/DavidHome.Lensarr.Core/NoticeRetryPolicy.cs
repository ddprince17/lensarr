using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Calculates bounded SMTP retry times without sleeping or extending a captured notice lifetime.</summary>
public static class NoticeRetryPolicy
{
    /// <summary>Formats actionable administrator guidance from structured fields only.</summary>
    /// <param name="failure">A proven negative SMTP outcome with sanitized diagnostics kept separately.</param>
    /// <returns>A message without arbitrary provider response text or credentials.</returns>
    public static string Message(SmtpSubmissionException failure)
    {
        var advice = failure.Reason switch
        {
            SmtpFailureReason.Configuration => "Check the configured sender, port and TLS mode.",
            SmtpFailureReason.Connection => "Check the SMTP hostname, port, firewall and certificate configuration.",
            SmtpFailureReason.Authentication => "Check SMTP credentials and whether this account allows SMTP authentication.",
            SmtpFailureReason.Sender => "Check the sender address and the account's permitted sender identities.",
            SmtpFailureReason.Recipient => "Check this recipient's email address and relay permissions.",
            _ => "Check the SMTP sending limits and message policy."
        };
        return (failure.SmtpCode is { } code ? "SMTP returned " + code + ". " : "SMTP did not accept this submission. ") + advice;
    }

    /// <summary>Returns a safe future attempt within configured limits and the original deadline, or null for manual review.</summary>
    /// <param name="now">The authoritative outcome time.</param>
    /// <param name="options">Validated delay and attempt bounds.</param>
    /// <param name="attempt">The durable completed attempt count.</param>
    /// <param name="retryAfter">An optional structured provider delay; never parsed from response text.</param>
    /// <param name="deadline">The original established Waiting deadline, if any.</param>
    /// <returns>The next bounded attempt, never earlier than a valid provider hint.</returns>
    public static DateTimeOffset? NextAttemptAt(DateTimeOffset now, SmtpDeliveryOptions options, int attempt, TimeSpan? retryAfter, DateTimeOffset? deadline)
    {
        if (attempt < 1 || attempt >= options.MaximumAttempts || retryAfter < TimeSpan.Zero || retryAfter > TimeSpan.FromDays(1))
        {
            return null;
        }
        var seconds = Math.Min(options.MaximumRetryDelaySeconds, options.RetryDelaySeconds * Math.Pow(2, Math.Min(attempt - 1, 10)));
        if (retryAfter is { } hint)
        {
            seconds = Math.Max(seconds, hint.TotalSeconds);
        }
        if (seconds > options.MaximumRetryDelaySeconds || now > DateTimeOffset.MaxValue.AddSeconds(-seconds))
        {
            return null;
        }
        var next = now.AddSeconds(seconds);
        return deadline is null || next < deadline ? next : null;
    }

}
