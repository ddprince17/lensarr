namespace DavidHome.Lensarr.Models;

/// <summary>Canonical metadata needed for one indexed permission read, without catalog items or playback history.</summary>
/// <param name="Person">Person in the typed library-access contract.</param>
/// <param name="Accounts">Accounts in the typed library-access contract.</param>
/// <param name="Evidence">Evidence in the typed library-access contract.</param>
/// <param name="Connections">Connections in the typed library-access contract.</param>
/// <param name="Catalogs">Catalogs in the typed library-access contract.</param>
public sealed record LibraryAccessContext(Person Person, ExternalUser[] Accounts, AccountLibraryAccess[] Evidence, Connection[] Connections, LibraryCatalog[] Catalogs);
