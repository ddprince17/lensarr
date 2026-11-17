using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Api;

/// <summary>Explicit confirmation of one exact reviewed failed-notice snapshot.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NoticeFailedRetryInput
{
    /// <summary>The exact displayed plan revision.</summary>
    [JsonRequired]
    public int ExpectedRevision { get; init; }
    /// <summary>The exact displayed opaque review fingerprint.</summary>
    [JsonRequired, StringLength(64, MinimumLength = 64)]
    public string Fingerprint { get; init; } = "";
    /// <summary>The explicit failed-only action confirmation.</summary>
    [JsonRequired]
    public string Confirmation { get; init; } = "";
    /// <summary>The optional explicit failed-review continuation.</summary>
    [MaxLength(300)]
    public string? AfterId { get; init; }
}
