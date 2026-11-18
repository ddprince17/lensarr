namespace DavidHome.Lensarr.Models;

/// <summary>Authoritative selected rows after one atomic pending-request decision.</summary>
/// <param name="Items">Only the explicitly selected committed rows.</param>
/// <param name="Selected">The deduplicated selected request count.</param>
/// <param name="Changed">The committed decision count.</param>
/// <param name="Unchanged">Zero for pending-only commands; stale replays conflict.</param>
/// <param name="Decision">The shared accepted or declined answer.</param>
public sealed record KeepBulkDecisionResult(KeepRequestRow[] Items, int Selected, int Changed, int Unchanged, string Decision);
