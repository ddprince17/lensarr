namespace DavidHome.Lensarr.Models;

/// <summary>A bounded authorized keep-request row, with explicit decision eligibility and no private notice secrets.</summary>
public sealed record KeepRequestRow
{
    /// <summary>The stable request key.</summary>
    public required string Id { get; init; }
    /// <summary>The unchanged cleanup plan.</summary>
    public required string BatchId { get; init; }
    /// <summary>The exact whole-title or finite TV scope key.</summary>
    public required string ItemKey { get; init; }
    /// <summary>The captured recipient key.</summary>
    public required string PersonId { get; init; }
    /// <summary>The current or safely retained historical display name.</summary>
    public required string PersonName { get; init; }
    /// <summary>The frozen planned title label, without provider paths.</summary>
    public required string ItemTitle { get; init; }
    /// <summary>A readable whole-title, season or episode scope.</summary>
    public required string ScopeLabel { get; init; }
    /// <summary>The recipient-entered explanation, possibly empty for an optional bulk reason.</summary>
    public required string Reason { get; init; }
    /// <summary>The durable request status.</summary>
    public required string Status { get; init; }
    /// <summary>The original request time.</summary>
    public DateTimeOffset CreatedAt { get; init; }
    /// <summary>The optimistic answer version; old undecorated records begin at zero.</summary>
    public int DecisionVersion { get; init; }
    /// <summary>The current canonical plan revision required by an admin command.</summary>
    public int PlanRevision { get; init; }
    /// <summary>Whether a first pending decision is currently supported.</summary>
    public bool CanDecide { get; init; }
    /// <summary>Whether a terminal answer can currently be changed.</summary>
    public bool CanChangeDecision { get; init; }
    /// <summary>A stable structured reason when the admin action is unavailable.</summary>
    public string? DecisionBlocker { get; init; }
    /// <summary>Actionable administrator guidance, not a provider response.</summary>
    public string? DecisionMessage { get; init; }
    /// <summary>The most recent explicit decision time.</summary>
    public DateTimeOffset? DecidedAt { get; init; }
    /// <summary>The administrator audit identity, omitted from non-admin views.</summary>
    public string? DecidedBy { get; init; }
    /// <summary>The explicit correction explanation.</summary>
    public string? DecisionReason { get; init; }
    /// <summary>The existing preservation-review route when ownership cannot be verified.</summary>
    public string? ProtectionReviewUrl { get; init; }
}
