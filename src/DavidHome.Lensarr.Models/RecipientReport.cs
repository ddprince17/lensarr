namespace DavidHome.Lensarr.Models;

/// <summary>A recipient&apos;s entitled planned titles, separated into requested and other items.</summary>
/// <param name="BatchId">The stable cleanup plan identifier.</param>
/// <param name="PersonId">The canonical person identifier, resolved through reviewed merge links.</param>
/// <param name="Name">The display name shown to the administrator or recipient.</param>
/// <param name="Email">The reviewed or provider-reported email address; reports require an explicit recipient mapping.</param>
/// <param name="DeleteAfter">The earliest permissible removal time after the captured notice period.</param>
/// <param name="Requested">Entitled planned titles with a matched explicit request from this recipient.</param>
/// <param name="Other">Entitled planned titles without a matched explicit imported request from this recipient.</param>
/// <param name="Warnings">Missing capabilities or incomplete evidence that require administrator review.</param>
public record RecipientReport(
    string BatchId,
    string PersonId,
    string Name,
    string? Email,
    DateTimeOffset? DeleteAfter,
    ReportItem[] Requested,
    ReportItem[] Other,
    string[] Warnings)
{
    /// <summary>Whether a planned identity could not be verified for safe rendering or delivery.</summary>
    public bool IdentityVerificationFailed { get; init; }
    /// <summary>The promised wait after every required notice is complete; it does not schedule deletion.</summary>
    public int NoticeDays { get; init; }
    /// <summary>The exact cleanup plan name represented by this personalized preview.</summary>
    public string BatchName { get; init; } = "";
    /// <summary>The captured notice revision represented by the report contents.</summary>
    public int BatchRevision { get; init; }
}
