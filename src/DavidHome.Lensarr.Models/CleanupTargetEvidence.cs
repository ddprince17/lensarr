namespace DavidHome.Lensarr.Models;

/// <summary>One execution-time decision and the source family used to verify the selected scope.</summary>
/// <param name="Candidate">Eligibility, exact selected members and current fingerprint.</param>
/// <param name="Connections">Current provider settings, including associated monitoring managers.</param>
/// <param name="Sources">The canonical title's source copies and episodes, including unselected siblings.</param>
public sealed record CleanupTargetEvidence(CleanupCandidate Candidate, Connection[] Connections, SourceItem[] Sources);
