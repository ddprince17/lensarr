using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>A manual title exception or metadata rule with an optional expiry and originating prompt.</summary>
/// <param name="Name">The display name shown to the administrator or recipient.</param>
/// <param name="ItemKey">The stable logical-title identifier, resolved through retained aliases.</param>
/// <param name="Rule">The metadata rule evaluated locally, or null for a manual title exception.</param>
/// <param name="ExpiresAt">The exception or membership expiry, or null when no expiry is supplied.</param>
/// <param name="Prompt">The optional administrator exclusion prompt retained for rule review.</param>
public record ProtectionInput(
    [property: JsonRequired] string Name,
    string? ItemKey,
    MetadataRule? Rule,
    DateTimeOffset? ExpiresAt,
    string? Prompt)
{
    /// <summary>Reviewed individual titles to preserve together instead of a metadata rule.</summary>
    public string[] ItemKeys { get; init; } = [];
}
