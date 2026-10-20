using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Tautulli;

/// <summary>The monitored Plex server identity reported by Tautulli.</summary>
internal sealed record TautulliServerInfo(
    [property: JsonPropertyName("pms_identifier")] string PmsIdentifier,
    [property: JsonPropertyName("pms_version")] string? PmsVersion = null);
