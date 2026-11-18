namespace DavidHome.Lensarr.Models;

/// <summary>An exact partition of all captured recipients, independent of search and page boundaries.</summary>
public sealed record NoticeRecipientSummary(int Total, int Eligible, int HeldReview, int HeldBlocked, int Excludable, int Existing)
{
    /// <summary>Existing immutable records with an unresolved current review flag; a subset of Existing, not another partition.</summary>
    public int ExistingNeedsReview { get; init; }
}
