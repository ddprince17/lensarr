namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A transactional document replacement or deletion; null JSON requests deletion.</summary>
/// <param name="Type">The provider-reported library type or stored document type.</param>
/// <param name="Id">The stable application document identifier.</param>
/// <param name="Json">Serialized replacement document content; null means delete the identified document.</param>
public record StoredChange(
    string Type,
    string Id,
    string? Json);
