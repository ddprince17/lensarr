namespace DavidHome.Lensarr.Models;

/// <summary>Compact all-viewer, all-time policy facts for one exact source/library scope.</summary>
/// <param name="Kind">The movie or series media kind, including finite TV scopes.</param>
/// <param name="AddedAt">The latest catalog addition among the scope's members.</param>
/// <param name="LastPlayedAt">The latest applicable retained playback or counter date.</param>
/// <param name="RecordedPlays">Selected qualified sessions and native records.</param>
/// <param name="ProviderPlayCount">The applicable retained provider counter, when known.</param>
/// <param name="HasResumePosition">Whether any scoped member has unfinished playback.</param>
/// <param name="EstimatedBytes">The complete distinct-asset size, or null when unknown.</param>
/// <param name="LibraryIncluded">Whether the captured library filter includes this scope.</param>
public readonly record struct CleanupPolicyFacts(MediaKind Kind, DateTimeOffset AddedAt, DateTimeOffset? LastPlayedAt,
    int RecordedPlays, int? ProviderPlayCount, bool HasResumePosition, long? EstimatedBytes, bool LibraryIncluded = true);
