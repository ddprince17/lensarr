namespace DavidHome.Lensarr.Models;

/// <summary>A provider-reported physical media file; an unknown size remains unavailable.</summary>
/// <param name="Path">The absolute media-server file path or configured database location.</param>
/// <param name="SizeBytes">The provider-reported file size in bytes; null means unavailable.</param>
/// <param name="Edition">The provider-reported edition label, when available.</param>
/// <param name="MediaId">The exact media-version or media-source identity reported by the provider.</param>
/// <param name="PartId">The exact Plex part identity, when supplied.</param>
public record MediaFile(
    string Path,
    long? SizeBytes,
    string? Edition = null,
    string? MediaId = null,
    string? PartId = null);
