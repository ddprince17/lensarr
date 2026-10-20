using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>A Plex account resource with ownership, server credentials and advertised addresses.</summary>
public sealed record PlexResource
{
    /// <summary>The friendly server name reported by Plex.</summary>
    [JsonRequired]
    public string Name { get; init; } = "";
    /// <summary>The server's stable machine identifier.</summary>
    [JsonRequired]
    public string ClientIdentifier { get; init; } = "";
    /// <summary>The comma-separated capabilities, including server for media servers.</summary>
    [JsonRequired]
    public string Provides { get; init; } = "";
    /// <summary>Whether the signing-in account owns this server.</summary>
    [JsonRequired]
    public bool Owned { get; init; }
    /// <summary>The resource-specific credential; never return it through the application API.</summary>
    public string? AccessToken { get; init; }
    /// <summary>The advertised local, remote and relay addresses.</summary>
    [JsonRequired]
    public PlexResourceConnection[] Connections { get; init; } = [];
}
