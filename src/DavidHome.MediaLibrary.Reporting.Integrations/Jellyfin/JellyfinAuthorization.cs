using System.Net.Http.Headers;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;

/// <summary>Creates Jellyfin's supported authorization header for an API key or access token.</summary>
internal static class JellyfinAuthorization
{
    /// <summary>Encodes the credential as one quoted MediaBrowser parameter without legacy headers or query strings.</summary>
    /// <param name="token">The decrypted Jellyfin API key or access token.</param>
    /// <returns>The authorization value for one request, without changing shared client headers.</returns>
    internal static AuthenticationHeaderValue Create(string token) =>
        new("MediaBrowser", $"Token=\"{Uri.EscapeDataString(token)}\"");
}
