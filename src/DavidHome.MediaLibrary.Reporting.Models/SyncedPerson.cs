namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A bounded preview of a canonical person represented by imported provider accounts.</summary>
/// <param name="PersonId">The canonical person identifier.</param>
/// <param name="Name">The provider display name, without separate email or credential fields.</param>
/// <param name="IsNew">Whether this import created the canonical person.</param>
public sealed record SyncedPerson(string PersonId, string Name, bool IsNew);
