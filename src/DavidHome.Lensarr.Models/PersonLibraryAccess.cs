namespace DavidHome.Lensarr.Models;

/// <summary>An explicit administrator override, separate from imported account permissions.</summary>
public record PersonLibraryAccess
{
    /// <summary>Whether to use current provider grants or an explicit stable selection.</summary>
    public LibraryAccessMode Mode { get; set; }
    /// <summary>Known connection-qualified library identifiers selected in manual mode.</summary>
    public string[] LibraryIds { get; set; } = [];
    /// <summary>Whether a retained legacy denial still needs an explicit administrator access choice.</summary>
    public bool ReviewRequired { get; set; }
    /// <summary>Retained explicit legacy all-library intent; new typed selections never invent this flag.</summary>
    public bool LegacyAllLibraries { get; set; }
}
