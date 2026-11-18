namespace DavidHome.Lensarr.Models;

/// <summary>Administrator-only disposition of one captured obligation; flags are independent of the partition.</summary>
public sealed record NoticeRecipientStatus
{
    /// <summary>The original captured identity, never client-supplied authority.</summary>
    public required string PersonId { get; init; }
    /// <summary>The current name or an explicit unavailable identity label.</summary>
    public required string Name { get; init; }
    /// <summary>Exactly one of eligible, heldReview, heldBlocked, excludable or existing.</summary>
    public required string Disposition { get; init; }
    /// <summary>A stable sanitized reason, without invented historical before-values.</summary>
    public required string Reason { get; init; }
    /// <summary>The supported administrator action.</summary>
    public required string Action { get; init; }
    /// <summary>Whether the current contact lacks a usable mailbox, independently of review requirements.</summary>
    public bool MissingEmail { get; init; }
    /// <summary>Whether current provider-account evidence proves a system-only identity.</summary>
    public bool SystemIdentity { get; init; }
    /// <summary>Whether a captured privacy or identity epoch requires review, not merely an old observation date.</summary>
    public bool RequiresReview { get; init; }
    /// <summary>Whether an explicit current-facts approval currently satisfies this captured obligation's review requirement.</summary>
    public bool ReviewAcknowledged { get; init; }
    /// <summary>Whether durable attempt, claim or any issued capability history prevents replacement.</summary>
    public bool HasDeliveryHistory { get; init; }
    /// <summary>The existing current-revision state, if any.</summary>
    public DeliveryStatus? DeliveryStatus { get; init; }
    /// <summary>Whether explicit current-facts approval may be offered; the command revalidates everything.</summary>
    public bool CanApprove { get; init; }
    /// <summary>Whether explicit audited No Send may be offered; it never means delivered.</summary>
    public bool CanExclude { get; init; }
    /// <summary>Existing authorized report detail for this row, or null when no current preview is available.</summary>
    public RecipientReport? Report { get; init; }
    /// <summary>Existing local cached artwork authorized by this row's report.</summary>
    public IReadOnlyDictionary<string, CachedImage[]> Artwork { get; init; } = new Dictionary<string, CachedImage[]>();
}
