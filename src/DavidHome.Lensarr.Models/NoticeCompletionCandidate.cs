namespace DavidHome.Lensarr.Models;

/// <summary>A bounded current-revision candidate whose required delivery states are already complete.</summary>
/// <param name="Batch">The current canonical plan snapshot, rechecked before transition.</param>
/// <param name="AcceptedAt">The latest resolved acceptance or exclusion time, never a polling timestamp; the selector still requires at least one actual SMTP acceptance.</param>
public sealed record NoticeCompletionCandidate(CleanupBatch Batch, DateTimeOffset? AcceptedAt);
