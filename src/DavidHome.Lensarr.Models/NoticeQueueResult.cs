namespace DavidHome.Lensarr.Models;

/// <summary>The truthful outcome of preparing one captured notice revision; excluded never means delivered.</summary>
/// <param name="Queued">Newly prepared human-recipient notices.</param>
/// <param name="ExcludedSystem">Proven system-only captured profiles excluded before any SMTP claim.</param>
/// <param name="ExcludedMissingEmail">Captured recipients excluded because no usable email exists.</param>
/// <param name="AlreadyPrepared">Captured deliveries already prepared without being resent.</param>
/// <param name="ReviewRequired">All recipients were excluded, so automatic waiting remains blocked.</param>
public sealed record NoticeQueueResult(int Queued, int ExcludedSystem, int ExcludedMissingEmail, int AlreadyPrepared, bool ReviewRequired);
