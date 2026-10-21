namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A small overview projection of the default cleanup policy, evaluated with all cleanup safeguards.</summary>
public sealed record CleanupSummary
{
    /// <summary>The number of titles currently eligible under the default policy.</summary>
    public int EligibleTitles { get; init; }
    /// <summary>The sum of known eligible-title sizes in bytes.</summary>
    public long EstimatedBytes { get; init; }
}
