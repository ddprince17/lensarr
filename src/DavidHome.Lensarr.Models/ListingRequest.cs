using System.ComponentModel.DataAnnotations;

namespace DavidHome.Lensarr.Models;

/// <summary>Shared bounded listing controls. Changing filters starts a new cursor sequence.</summary>
public sealed record ListingRequest
{
    /// <summary>Free text applied to the listing’s searchable labels.</summary>
    [MaxLength(300)]
    public string? Search { get; init; }
    /// <summary>Optional movie or series filter.</summary>
    public string? Kind { get; init; }
    /// <summary>An optional explicit TV season scope: nonnegative numbering or unknown, intersected with parsed search.</summary>
    [MaxLength(32)]
    public string? Season { get; init; }
    /// <summary>An optional exact viewer within the caller's authorized history.</summary>
    [MaxLength(300)]
    public string? PersonId { get; init; }
    /// <summary>An optional viewer display-name substring applied before history paging.</summary>
    [MaxLength(100)]
    public string? Viewer { get; init; }
    /// <summary>An optional catalog season key, accepted only for a master series history.</summary>
    [MaxLength(300)]
    public string? SeasonScopeKey { get; init; }
    /// <summary>The supported ordering for this listing.</summary>
    public string? Sort { get; init; }
    /// <summary>Optional linked-account provider filter.</summary>
    public ProviderKind? Platform { get; init; }
    /// <summary>All, active or inactive people.</summary>
    public string Activity { get; init; } = "all";
    /// <summary>An optional media-server scope used when explaining combined duration.</summary>
    public string? MediaServerId { get; init; }
    /// <summary>An optional canonical movie or series key restricting person history rows, independently of person summary metrics.</summary>
    [MaxLength(300)]
    public string? TitleKey { get; init; }
    /// <summary>An optional exact catalog source identity restricting person history to its media-server item.</summary>
    [MaxLength(300)]
    public string? SourceItemId { get; init; }
    /// <summary>A rolling reporting window, or null for all retained history.</summary>
    public int? Days { get; init; }
    /// <summary>The opaque boundary returned by the preceding page.</summary>
    [MaxLength(4096)]
    public string? Cursor { get; init; }
    /// <summary>The requested bounded result size.</summary>
    [Range(1, 100)]
    public int PageSize { get; init; } = 24;
    /// <summary>Whether cleanup includes ineligible titles.</summary>
    public bool ShowBlocked { get; init; }
    /// <summary>Retains uncertified TV parents for discovery unless their captured policy is known to fail.</summary>
    public bool IncludeSeriesParents { get; init; }
}
