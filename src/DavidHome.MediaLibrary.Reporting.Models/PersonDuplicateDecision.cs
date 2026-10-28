namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>An administrator's decision that two profiles sharing an email remain separate.</summary>
public sealed record PersonDuplicateDecision : Entity
{
    /// <summary>The normalized shared email evaluated during review.</summary>
    public string Email { get; init; } = "";
    /// <summary>The first profile identifier, ordered ordinally for stable decisions.</summary>
    public string FirstPersonId { get; init; } = "";
    /// <summary>The second profile identifier.</summary>
    public string SecondPersonId { get; init; } = "";
    /// <summary>The administrator who reviewed the match.</summary>
    public string Actor { get; init; } = "";
    /// <summary>When the decision was recorded.</summary>
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}
