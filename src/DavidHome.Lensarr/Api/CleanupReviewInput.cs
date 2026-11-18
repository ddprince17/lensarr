using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Api;

/// <summary>Requests one bounded preparation for the displayed plan and generation.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CleanupReviewInput(
    [property: JsonRequired][param: Range(1, int.MaxValue)] int ExpectedRevision,
    [param: Range(typeof(long), "0", "9223372036854775807")] long? LastSeenGeneration,
    [property: JsonRequired] bool Refresh);
