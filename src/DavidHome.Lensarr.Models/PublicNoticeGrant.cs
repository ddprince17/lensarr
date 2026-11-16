namespace DavidHome.Lensarr.Models;

/// <summary>A read-only capability whose identifier is the SHA-256 hash of a random bearer.</summary>
public sealed record PublicNoticeGrant : Entity
{
    /// <summary>The captured cleanup plan.</summary>
    public string BatchId { get; init; } = "";
    /// <summary>The captured notice revision.</summary>
    public int Revision { get; init; }
    /// <summary>The captured notice-stage generation, preventing a later phase cycle from reviving the link.</summary>
    public DateTimeOffset NoticesStartedAt { get; init; }
    /// <summary>The plan's captured waiting duration, never the current global setting.</summary>
    public int NoticeDays { get; init; }
    /// <summary>The sole captured recipient.</summary>
    public string PersonId { get; init; } = "";
    /// <summary>The captured recipient privacy and preference fingerprint.</summary>
    public string PreferenceFingerprint { get; init; } = "";
    /// <summary>The frozen plan name already disclosed in the email.</summary>
    public string PlanName { get; init; } = "";
    /// <summary>The full frozen authorized item count.</summary>
    public int TotalItems { get; init; }
    /// <summary>Each frozen item requires at least one currently usable alternative library grant.</summary>
    public string[][] LibraryAccessRequirements { get; init; } = [];
    /// <summary>The frozen report guidance.</summary>
    public string[] Warnings { get; init; } = [];
}
