using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Models;

/// <summary>An explicit no-send decision retained alongside the unchanged captured recipient list.</summary>
/// <param name="PersonId">The exact captured canonical profile.</param>
/// <param name="Reason">The reviewed non-delivery reason.</param>
/// <param name="Revision">The captured notice revision to which this decision belongs.</param>
/// <param name="DeliveryId">The corresponding never-attempted excluded outbox record.</param>
/// <param name="At">The time the administrator requested this exclusion through Send notices.</param>
public sealed record NoticeRecipientExclusion(string PersonId, NoticeExclusionReason Reason, int Revision, string DeliveryId, DateTimeOffset At)
{
    /// <summary>The authenticated actor for explicit No Send; absent for the original system/contact exclusion policy.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Actor { get; init; }
    /// <summary>The required administrator explanation, distinct from delivery acceptance.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewReason { get; init; }
    /// <summary>The exact reviewed current held facts, checked atomically before this decision.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewFingerprint { get; init; }
    /// <summary>The complete original frozen selection binding; this decision grants no read or keep authority.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FrozenSelectionHash { get; init; }
}
