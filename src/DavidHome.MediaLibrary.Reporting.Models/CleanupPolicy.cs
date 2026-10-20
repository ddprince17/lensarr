namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Administrator criteria for a cleanup preview; safety checks apply independently.</summary>
public record CleanupPolicy
{
    /// <summary>Required days since the last known playback timestamp.</summary>
    public int InactiveDays { get; set; } = 365;
    /// <summary>Required catalog age before a played title can qualify for cleanup.</summary>
    public int MinimumAgeDays { get; set; } = 90;
    /// <summary>Whether titles with no known plays in imported history may qualify after age and deletion checks.</summary>
    public bool IncludeNeverPlayed { get; set; }
    /// <summary>Required catalog age for titles without known playback evidence.</summary>
    public int NeverPlayedAgeDays { get; set; } = 365;
    /// <summary>Optional upper bound for observed counts; separate evidence is evaluated conservatively.</summary>
    public int? MaximumPlays { get; set; }
    /// <summary>Optional minimum estimated physical size in bytes.</summary>
    public long? MinimumSizeBytes { get; set; }
    /// <summary>Selected library identifiers; an empty selection means all applicable libraries.</summary>
    public string[] LibraryIds { get; set; } = [];
    /// <summary>Applicable media kinds; cleanup only supports movies and whole series.</summary>
    public MediaKind[] Kinds { get; set; } = [MediaKind.Movie, MediaKind.Series];
}
