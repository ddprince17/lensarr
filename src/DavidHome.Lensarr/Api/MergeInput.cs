using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>The canonical destination for a reviewed person merge.</summary>
/// <param name="TargetPersonId">The reviewed canonical destination for a person merge.</param>
/// <param name="MatchingEmail">The expected email for a duplicate suggestion, revalidated before changing profiles.</param>
/// <param name="MatchingUsername">The expected usernames for a suggestion, revalidated before changing profiles.</param>
public record MergeInput([property: JsonRequired][Required, MaxLength(200)] string TargetPersonId, [MaxLength(254)] string? MatchingEmail = null,
    PersonUsernameMatch? MatchingUsername = null);
