namespace DavidHome.Lensarr.Models;

/// <summary>Durable queue preparation only; SMTP acceptance occurs later in the background worker.</summary>
/// <param name="Queued">Known failed original envelopes atomically queued.</param>
/// <param name="Blocked">Reviewed failures unchanged by this action.</param>
/// <param name="RemainingFailedCount">Further failures available through explicit next-batch review.</param>
/// <param name="NextAfterId">The explicit next review boundary.</param>
public sealed record NoticeRetryQueueResult(int Queued, int Blocked, int RemainingFailedCount, string? NextAfterId);
