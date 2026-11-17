namespace DavidHome.Lensarr.Models;

/// <summary>A bounded current-revision candidate whose required delivery states are already complete.</summary>
/// <param name="Batch">The current canonical plan snapshot, rechecked before transition.</param>
/// <param name="AcceptedAt">The latest recorded SMTP acceptance, never a polling timestamp.</param>
public sealed record NoticeCompletionCandidate(CleanupBatch Batch, DateTimeOffset? AcceptedAt);
