namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>The Plex identity endpoint's server identifier and optional version.</summary>
internal sealed record PlexIdentity(string MachineIdentifier, string? Version = null);
