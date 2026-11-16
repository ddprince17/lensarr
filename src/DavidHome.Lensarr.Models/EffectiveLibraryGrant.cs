namespace DavidHome.Lensarr.Models;

/// <summary>A derived current grant; expiry is availability, never permanent privacy revocation.</summary>
/// <param name="LibraryId">The connection-qualified catalog key.</param>
/// <param name="ValidUntil">The exclusive freshness deadline, or null for an explicit manual grant.</param>
public record EffectiveLibraryGrant(string LibraryId, DateTimeOffset? ValidUntil);
