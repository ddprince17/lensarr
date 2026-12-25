namespace DavidHome.Lensarr.Integrations.Jellyfin;

/// <summary>A Jellyfin library with a required source identity and optional display metadata.</summary>
internal sealed record JellyfinVirtualFolder(string ItemId, string? Name = null, string? CollectionType = null, string[]? Locations = null);
