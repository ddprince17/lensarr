using DavidHome.Lensarr.Integrations.Plex;

namespace DavidHome.Lensarr.PlexSetup;

internal sealed record PlexSetupServer(string Id, string Name, string SecretCiphertext, PlexResourceConnection[] Connections);
