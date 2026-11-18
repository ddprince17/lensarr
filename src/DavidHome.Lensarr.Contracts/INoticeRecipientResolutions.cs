using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Fresh canonical transactions for explicit per-recipient review; never contacts SMTP or providers.</summary>
public interface INoticeRecipientResolutions
{
    /// <summary>Reviews current facts for exactly one captured recipient, including all historical claims and capabilities.</summary>
    Task<NoticeHeldRecipientReview> ReviewAsync(string batchId, string personId, CancellationToken ct);
    /// <summary>Approves current fresh same-identity facts without queuing mail, changing a revision or starting a wait.</summary>
    Task<NoticeRecipientStatus> ApproveAsync(string batchId, string personId, int revision, string fingerprint, string actor, CancellationToken ct);
    /// <summary>Explicitly excludes a never-notified held obligation with a required audit reason; never accepted or delivered.</summary>
    Task<NoticeRecipientStatus> ExcludeAsync(string batchId, string personId, int revision, string fingerprint, string reason, string actor, CancellationToken ct);
}
