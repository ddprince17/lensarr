using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;

/// <summary>Complete native activity evidence or a known unavailable optional capability.</summary>
internal sealed record JellyfinActivityHistory(List<PlayEvent> Events, bool Imported, string Warning);
