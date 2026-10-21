namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A bounded person detail report using the same source precedence as the directory.</summary>
/// <param name="Person">The authorized profile and combined period metrics.</param>
/// <param name="Activity">One selected playback history page.</param>
/// <param name="Sources">The source contributions and separately scoped references.</param>
/// <param name="RequestCounts">Retained requests grouped by request connection.</param>
public sealed record CursorPersonActivityReport(PersonMetrics Person, CursorPage<PersonWatchActivity> Activity,
    PersonActivitySource[] Sources, IReadOnlyDictionary<string, int> RequestCounts);
