using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Starts Plex authorization for a specific new or existing connection.</summary>
/// <param name="ConnectionId">The stable identifier of the connection being configured.</param>
public sealed record PlexSetupInput([property: JsonRequired] string ConnectionId);
