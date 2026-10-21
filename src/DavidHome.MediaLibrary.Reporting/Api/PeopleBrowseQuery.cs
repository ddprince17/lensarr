using System.ComponentModel.DataAnnotations;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Validated controls for browsing the complete authorized people directory.</summary>
public sealed class PeopleBrowseQuery
{
    /// <summary>Display name, email or linked-account text to find.</summary>
    [MaxLength(200)]
    public string? Search { get; init; }
    /// <summary>An optional linked-account platform; this filters people rather than their combined metrics.</summary>
    public ProviderKind? Platform { get; init; }
    /// <summary>All people, people with activity, or people without activity in the requested period.</summary>
    public string Activity { get; init; } = "all";
    /// <summary>Hours, recorded plays, name or most recent activity.</summary>
    public string Sort { get; init; } = "hours";
    /// <summary>The requested reporting window; null means all retained history.</summary>
    public int? Days { get; init; }
    /// <summary>The one-based page to display.</summary>
    [Range(1, int.MaxValue)]
    public int Page { get; init; } = 1;
    /// <summary>The number of cards in one page, up to 100.</summary>
    [Range(1, 100)]
    public int PageSize { get; init; } = 12;
}
