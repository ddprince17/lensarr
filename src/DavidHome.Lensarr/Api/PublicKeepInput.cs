using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Api;

/// <summary>Only a frozen public ordinal and the recipient's reason; identity and scope come from the grant.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublicKeepInput
{
    /// <summary>The frozen ordinal supplied by the private notice page.</summary>
    [JsonRequired]
    public int Position { get; init; }
    /// <summary>The bounded recipient-entered explanation.</summary>
    [JsonRequired]
    public string Reason { get; init; } = "";
}
