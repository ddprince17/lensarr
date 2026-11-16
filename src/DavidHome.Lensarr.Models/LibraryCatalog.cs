namespace DavidHome.Lensarr.Models;

/// <summary>The verified locally searchable library inventory, including libraries with no imported media.</summary>
public record LibraryCatalog : Entity
{
    /// <summary>The stable upstream server identity, preventing grants crossing a server replacement.</summary>
    public string ServerIdentity { get; set; } = "";
    /// <summary>Known libraries from the existing provider probe.</summary>
    public LibraryInfo[] Libraries { get; set; } = [];
}
