using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Api;

/// <summary>The exact final review and typed acknowledgement consumed by one execution request.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CleanupExecutionInput(
    [property: JsonRequired][Required] string ReviewId,
    [property: JsonRequired] string Confirmation);
