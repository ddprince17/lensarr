namespace DavidHome.Lensarr.Models;

/// <summary>Explicit bounded failed-only review; its fingerprint cannot authorize a different snapshot.</summary>
/// <param name="BatchId">The unchanged captured plan.</param>
/// <param name="Revision">The current notice revision.</param>
/// <param name="Items">At most one hundred exact failed envelopes.</param>
/// <param name="EligibleCount">The number which can be safely queued after confirmation.</param>
/// <param name="BlockedCount">Failures retained for separate review.</param>
/// <param name="RemainingFailedCount">Further failed envelopes beyond this explicit batch.</param>
/// <param name="NextAfterId">An explicit continuation, never an automatic select-all.</param>
/// <param name="Fingerprint">The opaque reviewed snapshot and eligibility fingerprint.</param>
public sealed record NoticeRetryReview(string BatchId, int Revision, NoticeRetryItem[] Items, int EligibleCount, int BlockedCount,
    int RemainingFailedCount, string? NextAfterId, string Fingerprint);
