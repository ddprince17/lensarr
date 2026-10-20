namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A media item currently in use, used to prevent deletion during playback.</summary>
/// <param name="ConnectionId">The source connection identifier that scopes upstream identities.</param>
/// <param name="ExternalItemId">The media-server item identifier, scoped by the associated server connection.</param>
/// <param name="ExternalUserId">The provider account identifier, scoped by its source connection.</param>
public record ActivePlayback(
    string ConnectionId,
    string ExternalItemId,
    string? ExternalUserId);
