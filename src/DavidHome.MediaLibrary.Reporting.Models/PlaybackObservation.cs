namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A sampled session position and pause state; it is not a complete historical event.</summary>
/// <param name="SessionId">The provider-scoped live session identifier.</param>
/// <param name="ExternalItemId">The media-server item identifier, scoped by the associated server connection.</param>
/// <param name="ExternalUserId">The provider account identifier, scoped by its source connection.</param>
/// <param name="PositionSeconds">The sampled playback position, excluding negative values.</param>
/// <param name="Paused">Whether playback was paused at the sample time.</param>
/// <param name="ProgressPercent">Reported completion percentage when supported by the source.</param>
public record PlaybackObservation(
    string SessionId,
    string ExternalItemId,
    string ExternalUserId,
    double PositionSeconds,
    bool Paused,
    double? ProgressPercent);
