namespace DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;

/// <summary>A page of native activities; nullable fields allow explicit validation before committing an import.</summary>
internal sealed record JellyfinActivityLogPage
{
    /// <summary>The activity entries returned for this page.</summary>
    public JellyfinActivityLogEntry?[]? Items { get; init; }
    /// <summary>The complete number of matching rows, or null when omitted by the server.</summary>
    public int? TotalRecordCount { get; init; }
}
