using System.Diagnostics;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Optional duration tracing for reporting work; spans contain no document or provider values.</summary>
public static class ReportingActivity
{
    /// <summary>The activity source used to separate synchronization waits from transactional reporting work.</summary>
    public static ActivitySource Source { get; } = new("DavidHome.Lensarr.Reporting");
}
