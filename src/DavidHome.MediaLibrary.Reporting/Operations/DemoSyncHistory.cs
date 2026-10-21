using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Operations;

/// <summary>Seeds clearly identified diagnostic examples only in the isolated demonstration database.</summary>
public static class DemoSyncHistory
{
    /// <summary>Creates bounded, simulated import examples when the demo has no recent history.</summary>
    /// <param name="services">The application service provider for the isolated demo.</param>
    /// <returns>A task that completes after the diagnostic examples are written.</returns>
    public static async Task InitializeAsync(IServiceProvider services)
    {
        var store = services.GetRequiredService<IReportingStore>();
        var queries = services.GetRequiredService<ISyncHistoryStore>();
        var runtime = services.GetRequiredService<ReportingRuntime>();
        var now = DateTimeOffset.UtcNow;
        if (!runtime.DemoMode || (await queries.ReadPageAsync(null, null, 1, 1, now.AddDays(-runtime.SyncHistoryRetentionDays), default)).Total > 0)
        {
            return;
        }
        var items = await store.ReadAllAsync<SourceItem>();
        var users = await store.ReadAllAsync<ExternalUser>();
        var events = await store.ReadAllAsync<PlayEvent>();
        var requests = await store.ReadAllAsync<MediaRequest>();
        foreach (var connection in await store.ReadAllAsync<Connection>())
        {
            var sourceItems = items.Where(item => item.ConnectionId == connection.Id).ToArray();
            var accounts = users.Where(user => user.ConnectionId == connection.Id).ToArray();
            await store.WriteAsync(new SyncRun
            {
                ConnectionId = connection.Id,
                ConnectionName = connection.Name,
                Kind = connection.Kind,
                BatchId = "demo-batch",
                QueuedAt = now.AddSeconds(-30),
                StartedAt = now.AddSeconds(-25),
                FinishedAt = now.AddSeconds(-5),
                Status = SyncRunStatus.Succeeded,
                Stage = SyncRunStage.Completed,
                Trigger = "scheduled",
                RequestedBy = "scheduler",
                Counts = new SyncImportCounts
                {
                    Movies = sourceItems.Count(item => item.Kind == MediaKind.Movie),
                    Series = sourceItems.Count(item => item.Kind == MediaKind.Series),
                    Episodes = sourceItems.Count(item => item.Kind == MediaKind.Episode),
                    People = accounts.Select(user => user.PersonId).Distinct().Count(),
                    PlaybackRecords = events.Count(evt => evt.ConnectionId == connection.Id),
                    Requests = requests.Count(request => request.ConnectionId == connection.Id),
                    CommunitySnapshots = connection.Kind == ProviderKind.Wizarr ? 1 : 0
                },
                Titles =
                [
                    .. sourceItems.Where(item => item.Kind is MediaKind.Movie or MediaKind.Series).Take(100)
                        .Select(item => new SyncedTitle(item.Id, item.Title, item.Kind, false))
                ],
                People = [.. accounts.DistinctBy(user => user.PersonId).Take(100).Select(user => new SyncedPerson(user.PersonId!, user.Name, false))],
                Warnings = ["Simulated demo import. No external provider was contacted."]
            });
        }
        await store.WriteAsync(new SyncRun
        {
            ConnectionId = "demo-seerr",
            ConnectionName = "Seerr",
            Kind = ProviderKind.Seerr,
            BatchId = "demo-earlier-batch",
            QueuedAt = now.AddHours(-1),
            StartedAt = now.AddHours(-1),
            FinishedAt = now.AddHours(-1).AddSeconds(2),
            Status = SyncRunStatus.Failed,
            Stage = SyncRunStage.Reading,
            ErrorCode = "authentication",
            Error = "Example: the provider rejected an earlier API credential.",
            TechnicalDetails = "DavidHome.MediaLibrary.Reporting.Models.ProviderHttpException\nThe provider returned HTTP 401.\nHTTP status: 401 (Unauthorized)\nSimulated diagnostic example; no external request was sent.",
            Remediation = ["Verify the Seerr API key in Settings, then retry the connection."],
            Warnings = ["Simulated diagnostic example; the latest Seerr import succeeded."]
        });
    }
}
