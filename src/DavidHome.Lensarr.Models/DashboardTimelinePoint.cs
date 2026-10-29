namespace DavidHome.Lensarr.Models;

/// <summary>One UTC calendar day's selected playback evidence for current titles.</summary>
public sealed record DashboardTimelinePoint
{
    /// <summary>The UTC date in yyyy-MM-dd format.</summary>
    public string Date { get; init; } = "";
    /// <summary>Sessions meeting the configured active-duration threshold.</summary>
    public int Plays { get; init; }
    /// <summary>Native history records retained after provider precedence.</summary>
    public int Native { get; init; }
    /// <summary>Known measured hours, or zero when unavailable.</summary>
    public double Hours { get; init; }
    /// <summary>Opted-in estimated hours.</summary>
    public double EstimatedHours { get; init; }
    /// <summary>Records contributing duration estimates.</summary>
    public int EstimatedPlays { get; init; }
}
