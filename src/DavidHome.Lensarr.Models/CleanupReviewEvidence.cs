namespace DavidHome.Lensarr.Models;

/// <summary>One coherent worker-only preparation snapshot; never serialize this internal evidence as an API result.</summary>
/// <param name="Batch">The exact captured canonical plan.</param>
/// <param name="Generation">The durable safety generation captured before external checks.</param>
/// <param name="Candidates">Current exact selection decisions, retaining frozen target correspondence.</param>
/// <param name="Connections">Current operation configuration used only inside the worker.</param>
/// <param name="ValidUntil">The earliest clock-only safety boundary.</param>
/// <param name="CheckedAt">The authoritative snapshot check time.</param>
public sealed record CleanupReviewEvidence(CleanupBatch Batch, long Generation, CleanupCandidate[] Candidates,
    Connection[] Connections, DateTimeOffset ValidUntil, DateTimeOffset CheckedAt);
