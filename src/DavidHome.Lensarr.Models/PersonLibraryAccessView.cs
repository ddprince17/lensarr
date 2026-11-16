namespace DavidHome.Lensarr.Models;

/// <summary>The bounded editable permission view and opaque concurrency revision.</summary>
/// <param name="Revision">Revision in the typed library-access contract.</param>
/// <param name="Mode">Mode in the typed library-access contract.</param>
/// <param name="Status">Status in the typed library-access contract.</param>
/// <param name="LibraryIds">LibraryIds in the typed library-access contract.</param>
/// <param name="LegacyAllLibraries">LegacyAllLibraries in the typed library-access contract.</param>
/// <param name="Libraries">Libraries in the typed library-access contract.</param>
/// <param name="Sources">Sources in the typed library-access contract.</param>
/// <param name="ReviewRequired">ReviewRequired in the typed library-access contract.</param>
/// <param name="SelectionEditable">SelectionEditable in the typed library-access contract.</param>
/// <param name="SelectedCount">SelectedCount in the typed library-access contract.</param>
public sealed record PersonLibraryAccessView(string Revision, LibraryAccessMode Mode, LibraryAccessStatus Status, string[] LibraryIds, bool LegacyAllLibraries, LibraryAccessChoice[] Libraries, LibraryAccessSource[] Sources, bool ReviewRequired, bool SelectionEditable, int SelectedCount);
