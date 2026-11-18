using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Registers SQLite persistence with an application-owned lifecycle.</summary>
public static class SqliteServiceCollectionExtensions
{
    /// <summary>Registers a singleton SQLite store whose writes are serialized and disposal is owned by DI.</summary>
    /// <param name="services">The application&apos;s dependency-injection service collection or service provider.</param>
    /// <param name="path">The database location or provider-relative request route.</param>
    /// <returns>Registers a singleton SQLite store whose writes are serialized and disposal is owned by DI.</returns>
    public static IServiceCollection AddSqliteReportingStorage(this IServiceCollection services, string path)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        services.AddSingleton<ILibraryAccessQueries>(_ => new SqliteLibraryAccessQueries(path));
        services.AddSingleton<IPublicNoticeQueries>(_ => new SqlitePublicNoticeQueries(path));
        services.AddSingleton<ICleanupPlanOwnership>(_ => new SqliteCleanupPlanOwnership(path, _.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IKeepRequestStore>(provider => new SqliteKeepRequestStore(path, provider.GetRequiredService<TimeProvider>(), provider.GetService<DavidHome.Lensarr.Core.NoticeChangeSignal>()));
        services.AddSingleton<ITvBrowseQueries>(_ => new SqliteTvBrowseQueries(path));
        services.AddSingleton<ITvDiscoveryQueries>(_ => new SqliteTvDiscoveryQueries(path));
        services.AddSingleton<IArtworkOnDemand>(provider => new SqliteArtworkOnDemand(path, provider.GetRequiredService<IArtworkCache>()));
        services.AddSingleton<ITvScopeQueries>(_ => new SqliteTvScopeQueries(path));
        services.AddSingleton<ITvHierarchyQueries>(_ => new SqliteTvHierarchyQueries(path));
        services.AddSingleton<IDocumentListing>(_ => new SqliteDocumentListing(path));
        services.AddSingleton<INoticeOutbox>(provider => new SqliteNoticeOutbox(path, provider.GetRequiredService<TimeProvider>(), provider.GetService<DavidHome.Lensarr.Core.NoticeChangeSignal>()));
        services.AddSingleton<INoticeRecipientResolutions>(provider => new SqliteNoticeRecipientResolutions(path,
            provider.GetRequiredService<TimeProvider>(), provider.GetService<DavidHome.Lensarr.Core.NoticeChangeSignal>()));
        services.AddSingleton<INoticeDeliveryQueries>(_ => new SqliteNoticeDeliveryQueries(path));
        services.AddSingleton<IReadinessOutbox>(_ => new SqliteReadinessOutbox(path));
        services.AddSingleton<ICleanupReviewStore>(_ => new SqliteCleanupReviewStore(path, _.GetRequiredService<TimeProvider>(), _.GetService<DavidHome.Lensarr.Core.NoticeChangeSignal>()));
        services.AddSingleton(_ => new SqliteReportingQueries(path));
        services.AddSingleton<IReportingQueries>(provider => provider.GetRequiredService<SqliteReportingQueries>());
        services.AddSingleton<IPlaybackScopeQueries>(provider => provider.GetRequiredService<SqliteReportingQueries>());
        services.AddSingleton<IPersonDuplicateQueries>(_ => new SqlitePersonDuplicateQueries(path));
        services.AddSingleton<IMediaRequesterQueries>(_ => new SqliteMediaRequesterQueries(path));
        services.AddSingleton<ISyncHistoryStore>(_ => new SqliteSyncHistoryStore(path));
        return services.AddSingleton<IReportingStore>(_ => new SqliteReportingStore(path, _.GetService<ILogger<SqliteReportingStore>>(), _.GetService<IReportingInitializationProgress>(), _.GetService<DavidHome.Lensarr.Core.NoticeChangeSignal>(), _.GetService<DavidHome.Lensarr.Core.ReportingRuntime>()?.CleanupReviewLeadHours ?? 4));
    }
}
