namespace DavidHome.Lensarr.Models;

/// <summary>A library identifier, display name and provider-reported type.</summary>
/// <param name="Id">The stable application document identifier.</param>
/// <param name="Name">The display name shown to the administrator or recipient.</param>
/// <param name="Type">The provider-reported library type or stored document type.</param>
/// <param name="Uuid">The provider's stable section UUID, when reported.</param>
public record LibraryInfo(
    string Id,
    string Name,
    string Type,
    string? Uuid = null);
