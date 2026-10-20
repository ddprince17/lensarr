namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A provider-reported physical media file; an unknown size remains unavailable.</summary>
/// <param name="Path">The absolute media-server file path or configured database location.</param>
/// <param name="SizeBytes">The provider-reported file size in bytes; null means unavailable.</param>
/// <param name="Edition">The provider-reported edition label, when available.</param>
public record MediaFile(
    string Path,
    long? SizeBytes,
    string? Edition = null);
