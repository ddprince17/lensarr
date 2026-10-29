namespace DavidHome.Lensarr.Models;

/// <summary>A short-lived final review bound to current checks and exact provider operations.</summary>
public sealed record CleanupExecutionReview : Entity
{
    /// <summary>The plan reviewed by the administrator.</summary>
    public string BatchId { get; init; } = "";
    /// <summary>The captured revision of that plan.</summary>
    public int BatchRevision { get; init; }
    /// <summary>When current checks were evaluated.</summary>
    public DateTimeOffset CreatedAt { get; init; }
    /// <summary>The expiry requiring another explicit administrator review.</summary>
    public DateTimeOffset ExpiresAt { get; init; }
    /// <summary>A hash binding confirmation to this inventory, eligibility and operation snapshot.</summary>
    public string Stamp { get; init; } = "";
    /// <summary>Every captured title, including blocked or missing titles.</summary>
    public CleanupReviewItem[] Items { get; init; } = [];
    /// <summary>When this one-use authorization was consumed, including abandoned queue attempts.</summary>
    public DateTimeOffset? ConsumedAt { get; set; }
}
