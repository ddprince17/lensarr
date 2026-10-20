namespace DavidHome.MediaLibrary.Reporting.PlexSetup;

/// <summary>The credential-free progress of a Plex setup session.</summary>
/// <param name="State">Waiting while sign-in is pending, or ready after owned servers are discovered.</param>
/// <param name="ExpiresAt">The deadline for completing connection setup.</param>
/// <param name="Servers">The owned media servers available to select.</param>
public sealed record PlexSetupStatus(string State, DateTimeOffset ExpiresAt, PlexServerChoice[] Servers);
