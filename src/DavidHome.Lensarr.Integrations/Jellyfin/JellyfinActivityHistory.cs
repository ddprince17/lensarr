using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Jellyfin;

/// <summary>Complete native activity evidence or a known unavailable optional capability.</summary>
internal sealed record JellyfinActivityHistory(List<PlayEvent> Events, bool Imported, string Warning);
