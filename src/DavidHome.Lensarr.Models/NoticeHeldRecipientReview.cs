namespace DavidHome.Lensarr.Models;

/// <summary>Explicit administrator review of one never-notified held obligation, without changing the plan or issuing a capability.</summary>
public sealed record NoticeHeldRecipientReview(int Revision, string Fingerprint, string Reason, bool CanApprove, bool CanExclude,
    string? Blocker, int AuthorizedItems, int TotalItems, DateTimeOffset? AccessChangedAt);
