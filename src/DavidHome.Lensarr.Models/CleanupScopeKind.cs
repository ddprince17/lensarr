namespace DavidHome.Lensarr.Models;

/// <summary>The explicitly selected catalog scope; finite children never imply a whole series.</summary>
public enum CleanupScopeKind
{
    /// <summary>A complete movie or television series.</summary>
    WholeTitle,
    /// <summary>Every verified episode in one frozen season.</summary>
    Season,
    /// <summary>One verified logical episode and its selected source copies.</summary>
    Episode
}
