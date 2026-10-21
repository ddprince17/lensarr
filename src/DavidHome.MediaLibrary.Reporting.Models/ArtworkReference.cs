namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A provider-supplied image location and optional image-specific revision.</summary>
/// <param name="Url">A provider-relative path or public image URL, never exposed to the browser.</param>
/// <param name="Revision">An image tag or version that changes when the provider replaces the image.</param>
public sealed record ArtworkReference(string Url, string? Revision = null)
{
    /// <summary>Normalizes optional image metadata and removes known provider credential query parameters.</summary>
    /// <param name="url">The optional image location supplied by the provider.</param>
    /// <param name="revision">The optional image-specific revision.</param>
    /// <returns>A credential-free reference, or null when no usable image location is supplied.</returns>
    public static ArtworkReference? From(string? url, string? revision = null)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 4000)
        {
            return null;
        }

        url = url.Trim();
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && absolute.UserInfo.Length > 0)
        {
            return null;
        }

        var parts = url.Split('?', 2);
        var secretNames = new[] { "x-plex-token", "x-emby-token", "apikey", "api_key", "access_token", "token" };
        var query = parts.Length == 2 ? string.Join('&', parts[1].Split('&').Where(part =>
            !secretNames.Contains(Uri.UnescapeDataString(part.Split('=', 2)[0]), StringComparer.OrdinalIgnoreCase))) : "";
        return new(parts[0] + (query.Length > 0 ? "?" + query : ""), string.IsNullOrWhiteSpace(revision) ? null : revision);
    }
}
