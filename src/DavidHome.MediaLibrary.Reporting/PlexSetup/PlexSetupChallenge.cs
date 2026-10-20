namespace DavidHome.MediaLibrary.Reporting.PlexSetup;

/// <summary>A credential-free invitation to complete authorization on Plex's website.</summary>
/// <param name="Id">The opaque, administrator-scoped setup identifier.</param>
/// <param name="AuthorizationUrl">The Plex-hosted sign-in URL.</param>
/// <param name="ExpiresAt">The time after which a new sign-in is required.</param>
public sealed record PlexSetupChallenge(string Id, string AuthorizationUrl, DateTimeOffset ExpiresAt);
