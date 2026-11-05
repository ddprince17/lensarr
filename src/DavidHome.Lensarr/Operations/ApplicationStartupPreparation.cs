using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Security;

namespace DavidHome.Lensarr.Operations;

/// <summary>Prepares local storage and recovers interrupted work without dispatching side effects.</summary>
/// <param name="services">The application-owned service provider.</param>
/// <param name="runtime">Whether isolated demo preparation is needed.</param>
public sealed class ApplicationStartupPreparation(IServiceProvider services, ReportingRuntime runtime) : IStartupPreparation
{
    /// <inheritdoc />
    public IReadOnlyList<StartupStep> Steps =>
    [
        new("identity", ct => services.InitializeApplicationIdentityAsync(ct)),
        new("reporting", ct => services.GetRequiredService<IReportingStore>().InitializeAsync(ct)),
        .. runtime.DemoMode ? new StartupStep[] { new("demo", SeedAsync) } : [],
        new("sync-recovery", ct => services.GetRequiredService<SyncHistoryService>().RecoverAsync(ct)),
        new("cleanup-recovery", ct => RecoverAsync<CleanupService>((service, token) => service.RecoverAsync(token), ct)),
        new("report-recovery", ct => RecoverAsync<ReportService>((service, token) => service.RecoverAsync(token), ct)),
        new("notification-recovery", ct => RecoverAsync<CleanupLifecycleService>((service, token) => service.RecoverAsync(token), ct))
    ];

    private async Task SeedAsync(CancellationToken ct)
    {
        await DemoData.InitializeAsync(services, ct);
        await DemoSyncHistory.InitializeAsync(services, ct);
    }

    private async Task RecoverAsync<T>(Func<T, CancellationToken, Task> action, CancellationToken ct) where T : notnull
    {
        await using var scope = services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<T>(), ct);
    }
}
