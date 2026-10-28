namespace DavidHome.Lensarr.Models;

/// <summary>An administrator's decision that two suggested profiles remain separate.</summary>
public sealed record PersonDuplicateDecision : Entity
{
    /// <summary>The normalized shared email, when the dismissed suggestion was based on email.</summary>
    public string? Email { get; init; }
    /// <summary>The first profile identifier, ordered ordinally for stable decisions.</summary>
    public string FirstPersonId { get; init; } = "";
    /// <summary>The second profile identifier.</summary>
    public string SecondPersonId { get; init; } = "";
    /// <summary>The administrator who reviewed the match.</summary>
    public string Actor { get; init; } = "";
    /// <summary>When the decision was recorded.</summary>
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}
