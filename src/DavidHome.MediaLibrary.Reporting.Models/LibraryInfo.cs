namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A library identifier, display name and provider-reported type.</summary>
/// <param name="Id">The stable application document identifier.</param>
/// <param name="Name">The display name shown to the administrator or recipient.</param>
/// <param name="Type">The provider-reported library type or stored document type.</param>
public record LibraryInfo(
    string Id,
    string Name,
    string Type);
