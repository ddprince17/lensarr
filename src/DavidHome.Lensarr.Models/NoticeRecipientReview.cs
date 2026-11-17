namespace DavidHome.Lensarr.Models;

/// <summary>Read-only review of the same captured recipients, never a send or deletion authorization.</summary>
/// <param name="Revision">The revision being reviewed.</param>
/// <param name="CapturedAt">The original capture time.</param>
/// <param name="NoticeDays">The unchanged waiting duration.</param>
/// <param name="Fingerprint">Opaque concurrency proof of the reviewed plan and current recipient facts.</param>
/// <param name="CanPrepare">Whether explicit confirmation may create a new notice revision.</param>
/// <param name="Blocker">A safe explanation when the command is unavailable.</param>
/// <param name="Recipients">The original recipient identities and current eligibility.</param>
public sealed record NoticeRecipientReview(int Revision, DateTimeOffset? CapturedAt, int NoticeDays, string Fingerprint,
    bool CanPrepare, string? Blocker, NoticeRecipientReviewEntry[] Recipients);
