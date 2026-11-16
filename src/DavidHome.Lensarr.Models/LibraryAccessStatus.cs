namespace DavidHome.Lensarr.Models;

/// <summary>Whether complete current provider evidence establishes usable library access.</summary>
public enum LibraryAccessStatus
{
    /// <summary>Evidence is unavailable, incomplete, restricted or stale.</summary>
    Unknown,
    /// <summary>Complete evidence grants the listed libraries.</summary>
    Verified,
    /// <summary>Complete evidence explicitly grants no libraries.</summary>
    Denied,
    /// <summary>This provider supplies identity/history/request data, not library permission evidence.</summary>
    NotApplicable,
}
