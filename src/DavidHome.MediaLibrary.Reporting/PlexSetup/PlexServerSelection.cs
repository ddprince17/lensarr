using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.PlexSetup;

/// <summary>A verified address and library list for the selected Plex server.</summary>
/// <param name="BaseUrl">The first advertised address reachable from the application host.</param>
/// <param name="Libraries">The movie and television libraries available through that address.</param>
public sealed record PlexServerSelection(string BaseUrl, LibraryInfo[] Libraries);
