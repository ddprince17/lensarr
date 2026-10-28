using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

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
        services.AddSingleton<IDocumentListing>(_ => new SqliteDocumentListing(path));
        services.AddSingleton<IReportingQueries>(_ => new SqliteReportingQueries(path));
        services.AddSingleton<IPersonDuplicateQueries>(_ => new SqlitePersonDuplicateQueries(path));
        services.AddSingleton<ISyncHistoryStore>(_ => new SqliteSyncHistoryStore(path));
        return services.AddSingleton<IReportingStore>(_ => new SqliteReportingStore(path, _.GetService<ILogger<SqliteReportingStore>>()));
    }
}
