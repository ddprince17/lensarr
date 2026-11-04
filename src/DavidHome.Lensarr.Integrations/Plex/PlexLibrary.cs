using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Integrations.Plex;

/// <summary>A Plex library section with an identity represented as text or an integer.</summary>
internal sealed record PlexLibrary(
    [property: JsonConverter(typeof(ProviderIdentifierConverter))] string Key,
    string? Title = null,
    string? Type = null, string? Uuid = null);
