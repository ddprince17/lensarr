using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Api;

/// <summary>Only exact frozen ordinals and an optional common reason; identity and scope remain server-derived.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublicKeepBulkInput
{
    /// <summary>Between one and one hundred explicitly reviewed positions.</summary>
    [JsonRequired, MinLength(1), MaxLength(100)]
    public int[] Positions { get; init; } = [];
    /// <summary>An optional bounded common explanation.</summary>
    public string? Reason { get; init; }
}
