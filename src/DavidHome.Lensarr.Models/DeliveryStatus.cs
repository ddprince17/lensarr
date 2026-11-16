namespace DavidHome.Lensarr.Models;

/// <summary>The persisted state of a removal-notice delivery attempt.</summary>
public enum DeliveryStatus
{
    /// <summary>Explicitly prepared notice waiting for its first send attempt.</summary>
    Queued,
    /// <summary>Persisted send intent; interruption becomes uncertain on recovery.</summary>
    Sending,
    /// <summary>The SMTP server accepted submission; inbox delivery is not guaranteed.</summary>
    Accepted,
    /// <summary>A known preparation or configuration failure before ambiguous submission.</summary>
    Failed,
    /// <summary>Submission may have occurred and must not be retried automatically.</summary>
    Uncertain,
    /// <summary>Cancellation durably suppressed this delivery before its send claim.</summary>
    Cancelled,
    /// <summary>An explicit audited no-send decision before any SMTP attempt; never accepted or delivered.</summary>
    Excluded
}
