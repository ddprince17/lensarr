using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>A short-lived Plex account authorization challenge, retained only on the server.</summary>
public sealed record PlexPin
{
    /// <summary>The identifier used to check authorization status.</summary>
    [JsonRequired]
    public long Id { get; init; }
    /// <summary>The strong authorization code passed to the Plex sign-in page.</summary>
    [JsonRequired]
    public string Code { get; init; } = "";
    /// <summary>The expiration reported by Plex when available.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
    /// <summary>The authorized account token; never return it through the application API.</summary>
    public string? AuthToken { get; init; }
}
