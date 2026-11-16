namespace DavidHome.Lensarr.Models;

/// <summary>One immutable authorized planned-item snapshot, indexed independently of catalog history.</summary>
public sealed record PublicNoticeItem : Entity
{
    /// <summary>The token hash identifying this recipient's grant.</summary>
    public string GrantId { get; init; } = "";
    /// <summary>The deterministic order across both report sections.</summary>
    public int Position { get; init; }
    /// <summary>Whether the item matched the captured recipient's requests.</summary>
    public bool Requested { get; init; }
    /// <summary>The exact item disclosed at queue time.</summary>
    public required ReportItem Item { get; init; }
    /// <summary>The frozen scope needed to recheck the displayed copy and alias, never serialized by the public API.</summary>
    public required CleanupTarget Target { get; init; }
}
