using DavidHome.MediaLibrary.Reporting.Integrations.Plex;

namespace DavidHome.MediaLibrary.Reporting.PlexSetup;

/// <summary>A credential-free server choice offered after account authorization.</summary>
/// <param name="Id">The server's stable Plex machine identifier.</param>
/// <param name="Name">The friendly name reported by Plex.</param>
/// <param name="Connections">The advertised addresses, ordered with direct local connections first.</param>
public sealed record PlexServerChoice(string Id, string Name, PlexResourceConnection[] Connections);
