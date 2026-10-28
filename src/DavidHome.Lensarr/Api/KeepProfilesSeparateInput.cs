using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>The suggestion an administrator dismissed as separate people.</summary>
/// <param name="TargetPersonId">The other profile in the reviewed pair.</param>
/// <param name="Email">The shared email shown during review.</param>
/// <param name="Username">The usernames shown during review, for name-based suggestions.</param>
public sealed record KeepProfilesSeparateInput([property: JsonRequired][Required, MaxLength(200)] string TargetPersonId,
    [MaxLength(254)] string? Email = null, PersonUsernameMatch? Username = null);
