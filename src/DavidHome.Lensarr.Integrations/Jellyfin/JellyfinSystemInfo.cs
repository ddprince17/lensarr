namespace DavidHome.Lensarr.Integrations.Jellyfin;

/// <summary>The Jellyfin server identity and optional version returned by System/Info.</summary>
internal sealed record JellyfinSystemInfo(string Id, string? Version = null);
