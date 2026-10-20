namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A local image identity without any upstream URL or credential.</summary>
/// <param name="Key">The stable cache key scoped to a source item or imported account.</param>
/// <param name="Hash">The image content hash used for browser cache invalidation.</param>
public sealed record CachedImage(string Key, string Hash);
