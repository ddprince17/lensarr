using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Models;

/// <summary>A durable no-send outcome retained alongside the unchanged captured recipient list.</summary>
/// <param name="PersonId">The exact captured canonical profile.</param>
/// <param name="Reason">The non-delivery reason.</param>
/// <param name="Revision">The captured notice revision to which this decision belongs.</param>
/// <param name="DeliveryId">The corresponding never-attempted excluded outbox record.</param>
/// <param name="At">The time the administrator requested this exclusion through Send notices.</param>
public sealed record NoticeRecipientExclusion(string PersonId, NoticeExclusionReason Reason, int Revision, string DeliveryId, DateTimeOffset At)
{
    /// <summary>The authenticated actor for a historical explicit No Send decision; absent for system-generated outcomes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Actor { get; init; }
    /// <summary>The historical administrator explanation, distinct from delivery acceptance.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewReason { get; init; }
    /// <summary>The exact historical reviewed current held facts, checked atomically before the decision.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewFingerprint { get; init; }
    /// <summary>The complete original frozen selection binding; this decision grants no read or keep authority.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FrozenSelectionHash { get; init; }
    /// <summary>A system-generated, non-authorizing safety category for an automatic first-send exclusion.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasonCode { get; init; }
}
