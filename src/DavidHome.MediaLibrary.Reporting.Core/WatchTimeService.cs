using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Combines independent media-server durations without adding Plex totals to sessions from the same server.</summary>
public static class WatchTimeService
{
    /// <summary>Combines dated playback hours and applicable Plex totals while retaining each source's scope.</summary>
    /// <param name="snapshot">The coherent catalog, account, playback and server-total snapshot.</param>
    /// <param name="selected">Playback records already selected using source precedence.</param>
    /// <param name="now">The reporting instant used for rolling session windows.</param>
    /// <param name="days">The requested rolling window, or null for all available history.</param>
    /// <param name="personId">An optional canonical person to restrict both duration sources.</param>
    /// <returns>Requested-period hours and separately scoped Plex server totals with provenance.</returns>
    public static WatchTimeMetrics Calculate(LibrarySnapshot snapshot, PlayEvent[] selected, DateTimeOffset now,
        int? days = null, string? personId = null)
        => new WatchTimeCalculator(snapshot).Calculate(selected, now, days, personId);
}
