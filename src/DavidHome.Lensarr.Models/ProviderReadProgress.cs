namespace DavidHome.Lensarr.Models;

/// <summary>Completed provider page processing, without paths, identities or response payloads.</summary>
/// <param name="ConnectionId">The active configured connection identifier.</param>
/// <param name="Phase">A real provider phase transition, when applicable.</param>
/// <param name="CatalogRows">Additional catalog entries processed.</param>
/// <param name="CounterRows">Additional user-data entries processed.</param>
/// <param name="Pages">Additional pages fully processed.</param>
public sealed record ProviderReadProgress(string ConnectionId, SyncPhase? Phase = null, int CatalogRows = 0, int CounterRows = 0, int Pages = 0);
