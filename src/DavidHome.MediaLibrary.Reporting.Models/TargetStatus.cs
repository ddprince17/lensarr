namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>The outcome of one title in a deletion plan.</summary>
public enum TargetStatus
{
    /// <summary>A selected target for which no irreversible request has been attempted.</summary>
    Pending,
    /// <summary>The provider accepted deletion of the selected media inventory.</summary>
    Deleted,
    /// <summary>Fresh evidence, changed inventory or recovery prevented a deletion attempt.</summary>
    Skipped,
    /// <summary>A known failure occurred before an ambiguous irreversible outcome.</summary>
    Failed,
    /// <summary>A persisted irreversible intent whose outcome requires independent administrator verification.</summary>
    Uncertain
}
