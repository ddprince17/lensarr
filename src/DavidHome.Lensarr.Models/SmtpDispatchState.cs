namespace DavidHome.Lensarr.Models;

/// <summary>One durable SMTP-only lease and pacing record shared by application processes.</summary>
public sealed record SmtpDispatchState : Entity
{
    /// <summary>The unique dispatcher claim, never a provider credential.</summary>
    public string Owner { get; init; } = "";
    /// <summary>The last renewed lease deadline; expiry never makes a Sending delivery retryable.</summary>
    public DateTimeOffset LeaseUntil { get; init; }
    /// <summary>The earliest permitted SMTP start after pacing or a server-wide temporary deferral.</summary>
    public DateTimeOffset NextStartAt { get; init; }
    /// <summary>The last bounded completion candidate, so an ineligible plan cannot starve later plans.</summary>
    public string? CompletionCursor { get; init; }
}
