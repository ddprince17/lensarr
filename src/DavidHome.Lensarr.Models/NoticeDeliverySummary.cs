namespace DavidHome.Lensarr.Models;

/// <summary>Current-revision SMTP progress; exclusion is never delivery or permission to execute cleanup.</summary>
public sealed record NoticeDeliverySummary
{
    /// <summary>The captured cleanup plan key.</summary>
    public string BatchId { get; init; } = "";
    /// <summary>The current notice revision.</summary>
    public int Revision { get; init; }
    /// <summary>The current canonical phase, including accepted cancellation.</summary>
    public BatchStatus Phase { get; init; }
    /// <summary>The original established waiting deadline, never extended by retry.</summary>
    public DateTimeOffset? DeleteAfter { get; init; }
    /// <summary>All prepared deliveries in this revision, independent of the page search.</summary>
    public int Total { get; init; }
    /// <summary>Messages durably queued for background submission.</summary>
    public int Queued { get; init; }
    /// <summary>Messages currently claimed for SMTP submission.</summary>
    public int Sending { get; init; }
    /// <summary>Messages whose SMTP acceptance is known.</summary>
    public int Accepted { get; init; }
    /// <summary>Known failed messages requiring an explicit eligible retry.</summary>
    public int Failed { get; init; }
    /// <summary>Known negative temporary responses scheduled for a later attempt.</summary>
    public int Deferred { get; init; }
    /// <summary>Messages paused pending current permission verification.</summary>
    public int Paused { get; init; }
    /// <summary>Messages whose SMTP acceptance is unknown and must not be automatically resent.</summary>
    public int Uncertain { get; init; }
    /// <summary>Explicit no-send decisions, never counted as delivery.</summary>
    public int Excluded { get; init; }
    /// <summary>Whether a currently active cross-process SMTP lease is submitting a message.</summary>
    public bool SmtpBusy { get; init; }
    /// <summary>The durable global pacing or provider cooldown, if it has not elapsed.</summary>
    public DateTimeOffset? GlobalNextStartAt { get; init; }
}
