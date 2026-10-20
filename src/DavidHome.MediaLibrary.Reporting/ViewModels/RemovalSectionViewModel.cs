using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.ViewModels;

/// <summary>One of the notice's two distinct, entitled title sections.</summary>
/// <param name="Heading">The requested-items or other-items section heading.</param>
/// <param name="Items">The entitled removal entries with reasons and optional request context.</param>
public sealed record RemovalSectionViewModel(string Heading, ReportItem[] Items);
