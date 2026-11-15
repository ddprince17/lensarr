namespace DavidHome.Lensarr.Models;

/// <summary>Bounded progress for an atomic write; processed records are not yet committed.</summary>
/// <param name="Stage">The current persistence stage.</param>
/// <param name="RecordsProcessed">Records inspected or written within this transaction.</param>
/// <param name="RecordsTotal">The supplied record count when known without enumerating twice.</param>
public sealed record StorageWriteProgress(StorageWriteStage Stage, int RecordsProcessed, int? RecordsTotal);
