using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>The canonical person to assign to a provider account after review.</summary>
/// <param name="PersonId">The canonical person identifier, resolved through reviewed merge links.</param>
/// <param name="PreviousPersonId">The optional expected current canonical person for stale-link rejection.</param>
public record LinkInput([property: JsonRequired] string PersonId, string? PreviousPersonId = null);
