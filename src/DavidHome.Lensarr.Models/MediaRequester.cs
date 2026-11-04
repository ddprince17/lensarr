namespace DavidHome.Lensarr.Models;

/// <summary>One retained request event, with connection-scoped identity and explicit TV season provenance.</summary>
public sealed record MediaRequester
{
    /// <summary>The opaque local request key; repeated requests remain distinct.</summary>
    public required string Id { get; init; }
    /// <summary>The source connection key, matching a source in the report.</summary>
    public required string ConnectionId { get; init; }
    /// <summary>The existing canonical People destination, only when a usable account mapping exists.</summary>
    public string? PersonId { get; init; }
    /// <summary>The existing profile name or retained provider display name; null means unavailable.</summary>
    public string? Name { get; init; }
    /// <summary>Whether the identity is linked, named but unmapped, or unavailable.</summary>
    public RequesterIdentity Identity { get; init; }
    /// <summary>The provider-reported request creation time, when retained.</summary>
    public DateTimeOffset? RequestedAt { get; init; }
    /// <summary>The most recent observation of this request, when retained.</summary>
    public DateTimeOffset? LastObservedAt { get; init; }
    /// <summary>A known Seerr request status label; unknown values are never represented as approval.</summary>
    public required string Status { get; init; }
    /// <summary>Explicit requested season numbers; empty means the TV season scope is unavailable.</summary>
    public int[] Seasons { get; init; } = [];
    /// <summary>Whether Seerr marked this as a 4K request; no local edition match is implied.</summary>
    public bool Is4K { get; init; }
}
