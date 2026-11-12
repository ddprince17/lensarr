namespace DavidHome.Lensarr.Operations;

/// <summary>A credential-free, in-memory view of application preparation.</summary>
public sealed record StartupSnapshot
{
    /// <summary>Pending, running, ready, failed or cancelled.</summary>
    public required string Status { get; init; }
    /// <summary>The application-defined preparation phase.</summary>
    public required string Phase { get; init; }
    /// <summary>A fixed, public description of the current phase.</summary>
    public required string Message { get; init; }
    /// <summary>Whether local sign-in storage and roles are ready.</summary>
    public bool IdentityReady { get; init; }
    /// <summary>Whether reporting and ordered recovery have committed successfully.</summary>
    public bool Ready { get; init; }
    /// <summary>The number of completed preparation steps.</summary>
    public int CompletedSteps { get; init; }
    /// <summary>The number of steps in this startup job.</summary>
    public int TotalSteps { get; init; }
    /// <summary>Monotonic elapsed preparation time, in milliseconds.</summary>
    public long ElapsedMilliseconds { get; init; }
    /// <summary>Monotonic elapsed time in the current phase, in milliseconds.</summary>
    public long PhaseElapsedMilliseconds { get; init; }
    /// <summary>A stable public failure or cancellation code, without exception text.</summary>
    public string? ErrorCode { get; init; }
}
