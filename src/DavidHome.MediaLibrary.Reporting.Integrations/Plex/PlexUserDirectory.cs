namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>Owner, friend and home identities plus verified sharing membership for one Plex server.</summary>
/// <param name="Owner">The authenticated owner, mapped to local account one only for this owned server.</param>
/// <param name="Users">Cloud identities indexed by their stable account identifiers.</param>
/// <param name="ServerUserIds">Account identifiers that Plex reports as sharing this server.</param>
public sealed record PlexUserDirectory(PlexDirectoryUser Owner, IReadOnlyDictionary<string, PlexDirectoryUser> Users, IReadOnlySet<string> ServerUserIds);
