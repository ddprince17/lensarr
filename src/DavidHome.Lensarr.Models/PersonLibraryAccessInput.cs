namespace DavidHome.Lensarr.Models;

/// <summary>An explicit revision-checked notice library choice.</summary>
/// <param name="Mode">Mode in the typed library-access contract.</param>
/// <param name="LibraryIds">LibraryIds in the typed library-access contract.</param>
/// <param name="Revision">Revision in the typed library-access contract.</param>
public sealed record PersonLibraryAccessInput(LibraryAccessMode Mode, string[] LibraryIds, string Revision);
