using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>An explicit bounded pending selection; terminal corrections remain individual commands.</summary>
/// <param name="Decision">The shared accepted or declined answer.</param>
/// <param name="Items">The selected request keys and displayed optimistic expectations.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KeepBulkDecisionInput([property: JsonRequired] string Decision,
    [property: JsonRequired] KeepDecisionSelection[] Items);
