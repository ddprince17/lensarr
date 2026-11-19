namespace DavidHome.Lensarr.Models;

/// <summary>The truthful outcome of preparing one captured notice revision; excluded never means delivered.</summary>
/// <param name="Queued">Newly prepared human-recipient notices.</param>
/// <param name="ExcludedSystem">Proven system-only captured profiles excluded before any SMTP claim.</param>
/// <param name="ExcludedMissingEmail">Captured recipients excluded because no usable email exists.</param>
/// <param name="AlreadyPrepared">Captured deliveries already prepared without being resent.</param>
/// <param name="ReviewRequired">Held or unresolved existing obligations, or an all-excluded plan, keep automatic waiting blocked.</param>
public sealed record NoticeQueueResult(int Queued, int ExcludedSystem, int ExcludedMissingEmail, int AlreadyPrepared, bool ReviewRequired)
{
    /// <summary>Existing immutable records whose current review flag remains unresolved.</summary>
    public int ExistingNeedsReview { get; init; }
    /// <summary>Captured obligations explicitly marked Not notified by an administrator.</summary>
    public int ExcludedNoSend { get; init; }
    /// <summary>Recipients safely marked Not notified before SMTP because current first-send facts did not permit delivery.</summary>
    public int NotNotified { get; init; }
    /// <summary>Never-attempted obligations held for explicit current-facts review.</summary>
    public int HeldReview { get; init; }
    /// <summary>Never-attempted obligations held because current eligibility cannot be established.</summary>
    public int HeldBlocked { get; init; }
}
