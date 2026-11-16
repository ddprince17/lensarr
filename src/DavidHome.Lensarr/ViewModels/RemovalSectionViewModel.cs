using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.ViewModels;

/// <summary>One of the notice's two distinct, entitled title sections.</summary>
/// <param name="Heading">The request-related or other planned-items section heading.</param>
/// <param name="Items">The entitled removal entries with reasons and optional request context.</param>
/// <param name="Description">Optional presentation-only explanation of the section's evidence scope.</param>
/// <param name="Total">The full section count for an explicitly capped email, otherwise null.</param>
/// <param name="FullListUrl">The private section-filtered link only when this section is truncated.</param>
/// <param name="EmptyMessage">Truthful guidance when this presentation contains no section entries.</param>
public sealed record RemovalSectionViewModel(string Heading, ReportItem[] Items, string? Description = null, string EmptyMessage = "No items in this section.", int? Total = null, string? FullListUrl = null);
