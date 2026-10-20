namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>The library sections returned within a Plex MediaContainer.</summary>
internal sealed record PlexLibraries(PlexLibrary?[]? Directory = null, int? Size = null);
