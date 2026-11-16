namespace DavidHome.Lensarr.Models;

/// <summary>A structured explanation that never contains provider credentials or response bodies.</summary>
public enum LibraryAccessReason
{
    /// <summary>Complete supported provider permissions were observed.</summary>
    None,
    /// <summary>The provider did not return a complete supported policy.</summary>
    IncompletePolicy,
    /// <summary>The account is disabled or playback is explicitly denied.</summary>
    AccountDisabled,
    /// <summary>Content or contextual restrictions cannot safely be represented as whole-library grants.</summary>
    ContentRestricted,
    /// <summary>The complete current policy grants no selected library.</summary>
    NoLibraries,
    /// <summary>The last verified permissions exceeded the configured freshness window.</summary>
    Stale,
    /// <summary>The source is unavailable or not an authoritative permissions provider.</summary>
    Unavailable,
    /// <summary>This source does not provide media-library permission information.</summary>
    NotApplicable,
    /// <summary>No permission observation has been recorded for this media-server account.</summary>
    NotObserved,
}
