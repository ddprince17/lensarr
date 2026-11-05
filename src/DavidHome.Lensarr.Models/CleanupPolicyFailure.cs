namespace DavidHome.Lensarr.Models;

/// <summary>Structured policy criteria, independent of inventory certification and operation limits.</summary>
[Flags]
public enum CleanupPolicyFailure
{
    /// <summary>Every evaluated policy criterion passes.</summary>
    None = 0,
    /// <summary>The media kind is outside the captured policy.</summary>
    KindExcluded = 1,
    /// <summary>The exact source libraries are outside the captured policy.</summary>
    LibraryExcluded = 2,
    /// <summary>The item or one of its members was added too recently.</summary>
    AddedRecently = 4,
    /// <summary>Retained activity falls within the inactivity window.</summary>
    PlayedRecently = 8,
    /// <summary>The policy excludes never-played media.</summary>
    NeverPlayedExcluded = 16,
    /// <summary>Never-played media has not reached the required age.</summary>
    NeverPlayedTooNew = 32,
    /// <summary>Retained plays have no reliable date for evaluating inactivity.</summary>
    PlaybackDateUnknown = 64,
    /// <summary>A provider reports unfinished playback.</summary>
    ResumePosition = 128,
    /// <summary>The supported play evidence exceeds the captured maximum.</summary>
    PlayCountExceeded = 256,
    /// <summary>The complete asset size is unavailable.</summary>
    SizeUnknown = 512,
    /// <summary>The known size is below the captured minimum.</summary>
    SizeBelowMinimum = 1024
}
