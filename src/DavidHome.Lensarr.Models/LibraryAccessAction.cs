namespace DavidHome.Lensarr.Models;

/// <summary>An explicit bulk replacement for the obsolete confirmation checkbox.</summary>
public enum LibraryAccessAction
{
    /// <summary>Clear the manual override and use verified synced permissions.</summary>
    UseSyncedAccess,
    /// <summary>Save an explicit empty manual selection.</summary>
    NoLibraries
}
