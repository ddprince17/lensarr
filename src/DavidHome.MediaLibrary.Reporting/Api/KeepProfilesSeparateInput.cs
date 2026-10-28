using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>The shared-email match an administrator reviewed as separate people.</summary>
/// <param name="TargetPersonId">The other profile in the reviewed pair.</param>
/// <param name="Email">The shared email shown during review.</param>
public sealed record KeepProfilesSeparateInput([property: JsonRequired][Required, MaxLength(200)] string TargetPersonId,
    [property: JsonRequired][Required, MaxLength(254)] string Email);
