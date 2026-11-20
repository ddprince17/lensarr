using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Api;

/// <summary>The per-plan notice wait and explicit optional administrator readiness recipient.</summary>
public sealed record NoticePlanInput(
    [property: JsonRequired][Range(0, 365)] int NoticeDays,
    [MaxLength(254)] string? ReadyEmail,
    [property: JsonRequired] bool RequireNotices,
    [property: JsonRequired] bool NotifyByEmail,
    [Range(1, int.MaxValue)] int? ExpectedRevision = null);
