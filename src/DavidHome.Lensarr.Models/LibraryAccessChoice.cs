namespace DavidHome.Lensarr.Models;

/// <summary>A known library choice, with connection provenance and a structured availability reason.</summary>
/// <param name="Id">Id in the typed library-access contract.</param>
/// <param name="ConnectionId">ConnectionId in the typed library-access contract.</param>
/// <param name="ConnectionName">ConnectionName in the typed library-access contract.</param>
/// <param name="Provider">Provider in the typed library-access contract.</param>
/// <param name="Name">Name in the typed library-access contract.</param>
/// <param name="Selectable">Selectable in the typed library-access contract.</param>
/// <param name="DisabledReason">DisabledReason in the typed library-access contract.</param>
public sealed record LibraryAccessChoice(string Id, string ConnectionId, string ConnectionName, ProviderKind Provider, string Name, bool Selectable = true, LibraryAccessReason? DisabledReason = null);
