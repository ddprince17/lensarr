using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>The canonical destination for a reviewed person merge.</summary>
/// <param name="TargetPersonId">The reviewed canonical destination for a person merge.</param>
/// <param name="MatchingEmail">The expected email for a duplicate suggestion, revalidated before changing profiles.</param>
public record MergeInput([property: JsonRequired][Required, MaxLength(200)] string TargetPersonId, [MaxLength(254)] string? MatchingEmail = null);
