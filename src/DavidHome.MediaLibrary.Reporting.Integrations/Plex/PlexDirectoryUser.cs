namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>An authenticated Plex cloud directory identity without any access credential.</summary>
/// <param name="Id">The stable Plex cloud account identifier.</param>
/// <param name="Name">A provider-reported display name, or a recognizable identifier fallback.</param>
/// <param name="Email">The account email visible to the owner, when Plex supplies one.</param>
/// <param name="IsManaged">Whether this is a managed profile without a separate sign-in.</param>
/// <param name="Thumb">The optional provider-reported avatar location.</param>
public sealed record PlexDirectoryUser(string Id, string Name, string? Email, bool IsManaged, string? Thumb = null);
