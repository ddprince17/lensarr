namespace DavidHome.Lensarr.Models;

/// <summary>Indexed overview totals and bounded title and person projections.</summary>
public sealed record DashboardMetrics
{
    /// <summary>Current logical movie count.</summary>
    public int Movies { get; init; }
    /// <summary>Current logical series count.</summary>
    public int Series { get; init; }
    /// <summary>Qualified non-native sessions for current titles.</summary>
    public int Plays { get; init; }
    /// <summary>Selected native history records for current titles.</summary>
    public int NativeHistoryPlays { get; init; }
    /// <summary>Distinct canonical viewers with qualifying title evidence.</summary>
    public int UniqueViewers { get; init; }
    /// <summary>Known bytes counted once per verified physical asset.</summary>
    public long EstimatedBytes { get; init; }
    /// <summary>Current-title sessions with a reported active duration.</summary>
    public int MeasuredSessions { get; init; }
    /// <summary>Selected playback records for current titles.</summary>
    public int Sessions { get; init; }
    /// <summary>Combined duration with independent server totals retained as comparisons.</summary>
    public WatchTimeMetrics WatchTime { get; init; } = new();
    /// <summary>Enabled media-server contributions.</summary>
    public PersonActivitySource[] Sources { get; init; } = [];
    /// <summary>At most six popular titles.</summary>
    public TitleMetrics[] TopTitles { get; init; } = [];
    /// <summary>At most five administrator-visible viewers ordered by watch time.</summary>
    public PersonMetrics[] TopPeople { get; init; } = [];
    /// <summary>The caller's linked canonical profile, when available.</summary>
    public PersonMetrics? Personal { get; init; }
    /// <summary>At most ninety UTC calendar-day summaries, including empty days.</summary>
    public DashboardTimelinePoint[] Timeline { get; init; } = [];
    /// <summary>Administrator-only default cleanup eligibility.</summary>
    public CleanupSummary? CleanupSummary { get; init; }
    /// <summary>Administrator-only count of isolated companion-provider accounts.</summary>
    public int UnmatchedAccounts { get; init; }
    /// <summary>The configured qualification threshold.</summary>
    public int MinimumPlaySeconds { get; init; }
    /// <summary>Enabled connections requiring attention.</summary>
    public string[] Warnings { get; init; } = [];
    /// <summary>Connection metadata used by the credential-safe HTTP projection.</summary>
    public Connection[] Connections { get; init; } = [];
}
