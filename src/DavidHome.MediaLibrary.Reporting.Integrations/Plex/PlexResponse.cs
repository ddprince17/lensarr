namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>The Plex MediaContainer envelope for a declared endpoint response.</summary>
internal sealed record PlexResponse<TContainer>(TContainer MediaContainer);
