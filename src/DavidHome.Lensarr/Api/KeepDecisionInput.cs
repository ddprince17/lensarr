using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>An administrator&apos;s accept or decline decision on a preservation request.</summary>
/// <param name="Decision">The administrator&apos;s accept or decline decision.</param>
/// <param name="ExpectedVersion">The exact displayed answer version.</param>
/// <param name="ExpectedPlanRevision">The exact displayed current plan revision.</param>
/// <param name="Reason">The explicit explanation required when changing a terminal answer.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record KeepDecisionInput([property: JsonRequired] string Decision, [property: JsonRequired] int ExpectedVersion,
    [property: JsonRequired] int ExpectedPlanRevision, string? Reason = null);
