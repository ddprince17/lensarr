using DavidHome.MediaLibrary.Reporting.Integrations.Plex;

namespace DavidHome.MediaLibrary.Reporting.PlexSetup;

internal sealed record PlexSetupServer(string Id, string Name, string SecretCiphertext, PlexResourceConnection[] Connections);
