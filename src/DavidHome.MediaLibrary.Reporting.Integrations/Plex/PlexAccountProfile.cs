using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>The authenticated Plex owner's account profile, excluding credentials and unrelated account settings.</summary>
public sealed record PlexAccountProfile
{
    /// <summary>The Plex cloud account identifier, which differs from the server's owner identifier.</summary>
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long Id { get; init; }
    /// <summary>The account's username, if supplied.</summary>
    public string? Username { get; init; }
    /// <summary>The account's preferred title, if supplied.</summary>
    public string? Title { get; init; }
    /// <summary>The account's friendly name, if supplied.</summary>
    public string? FriendlyName { get; init; }
    /// <summary>The email address visible to the authenticated account.</summary>
    public string? Email { get; init; }
    /// <summary>The provider-reported account image, when available.</summary>
    public string? Thumb { get; init; }
}
