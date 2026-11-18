using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Models;

/// <summary>One explicitly displayed request and its optimistic decision expectations.</summary>
/// <param name="Id">The selected request key.</param>
/// <param name="ExpectedVersion">The displayed decision version.</param>
/// <param name="ExpectedPlanRevision">The displayed canonical plan revision.</param>
/// <param name="ExpectedStatus">The displayed pending status; never decision authority.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KeepDecisionSelection([property: JsonRequired] string Id, [property: JsonRequired] int ExpectedVersion,
    [property: JsonRequired] int ExpectedPlanRevision, [property: JsonRequired] string ExpectedStatus);
