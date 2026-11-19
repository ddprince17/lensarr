namespace DavidHome.Lensarr.Models;

/// <summary>An exact partition of all captured recipients, independent of search and page boundaries.</summary>
public sealed record NoticeRecipientSummary(int Total, int Eligible, int HeldReview, int HeldBlocked, int Excludable, int Existing)
{
    /// <summary>Recipients who will receive no new notice if the administrator sends the current plan.</summary>
    public int NotNotified => HeldReview + HeldBlocked + Excludable + PersistedNotNotified;
    /// <summary>Persisted no-send outcomes, each without a newly sent message from this action.</summary>
    public int PersistedNotNotified { get; init; }
    /// <summary>Safe reason-code counts for recipients who will not receive a new notice.</summary>
    public IReadOnlyDictionary<string, int> NotNotifiedReasons { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);
    /// <summary>Recipients who already have a delivery record and will not receive another notice from this action.</summary>
    public int AlreadyPrepared => Existing;
    /// <summary>Existing immutable records with an unresolved current review flag; a subset of Existing, not another partition.</summary>
    public int ExistingNeedsReview { get; init; }
}
