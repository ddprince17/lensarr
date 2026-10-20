using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Selects an owned server from an authorized Plex setup session.</summary>
/// <param name="ServerId">The stable identifier offered in the setup status response.</param>
public sealed record PlexServerInput([property: JsonRequired] string ServerId);
