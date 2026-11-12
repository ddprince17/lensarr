namespace DavidHome.Lensarr.Models;

/// <summary>Supported read/action sections for one exact scope, with no implicit root fallback.</summary>
public sealed record TvScopeCapabilities
{
    /// <summary>Whether the caller may read named scoped viewers.</summary>
    public bool Viewers { get; init; }
    /// <summary>Whether the caller may read scoped physical files.</summary>
    public bool Files { get; init; }
    /// <summary>Whether authorized per-person history is available.</summary>
    public bool History { get; init; }
    /// <summary>Whether retained explicit related requests can be queried for this scope.</summary>
    public bool RelatedRequests { get; init; }
    /// <summary>Whether exact-scope preservation is supported.</summary>
    public bool Preserve { get; init; }
    /// <summary>Whether exact-scope keep requests are supported.</summary>
    public bool Keep { get; init; }
}
