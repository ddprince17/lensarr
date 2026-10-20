using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>One address advertised by a Plex account resource.</summary>
public sealed record PlexResourceConnection
{
    /// <summary>The complete HTTP(S) server address advertised by Plex.</summary>
    [JsonRequired]
    public string Uri { get; init; } = "";
    /// <summary>Whether this address belongs to the server's local network.</summary>
    public bool Local { get; init; }
    /// <summary>Whether this address uses a bandwidth-limited Plex relay.</summary>
    public bool Relay { get; init; }
}
