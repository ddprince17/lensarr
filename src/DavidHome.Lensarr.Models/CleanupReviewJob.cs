namespace DavidHome.Lensarr.Models;

/// <summary>Dedicated cleanup review preparation metadata; never provider execution authorization.</summary>
/// <param name="BatchId">The exact plan.</param>
/// <param name="Revision">The captured canonical revision.</param>
/// <param name="Generation">The monotonically requested generation.</param>
/// <param name="Owner">The durable worker claim owner.</param>
/// <param name="LeaseUntil">The exclusive claim expiry.</param>
/// <param name="Attempts">The bounded attempt count.</param>
/// <param name="ForReady">Whether the canonical Ready transition requested current provider checks.</param>
/// <param name="DeadlineStamp">The exact original timestamp encoding, never a rounded scheduling number.</param>
/// <param name="Deadline">The unchanged captured wait deadline.</param>
public sealed record CleanupReviewJob(string BatchId, int Revision, long Generation, string Owner, DateTimeOffset LeaseUntil, int Attempts, DateTimeOffset Deadline, string DeadlineStamp, bool ForReady);
