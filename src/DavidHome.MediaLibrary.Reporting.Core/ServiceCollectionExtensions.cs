using DavidHome.MediaLibrary.Reporting.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Dependency-injection registration for the services in this assembly.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers shared catalog/gate/status services and scoped provider-dependent workflows.</summary>
    /// <param name="services">The application&apos;s dependency-injection service collection or service provider.</param>
    /// <returns>The service collection with shared coordination and scoped synchronization, cleanup and reports.</returns>
    public static IServiceCollection AddMediaLibraryReportingCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<OperationGate>();
        services.AddSingleton<SyncStatus>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IExceptionDiagnostics, ExceptionDiagnostics>();
        services.AddSingleton<SyncHistoryService>();
        services.AddSingleton<CatalogService>();
        services.AddSingleton<AnalyticsService>();
        services.AddSingleton<PersonActivityService>();
        services.AddScoped<SyncService>();
        services.AddScoped<CleanupService>();
        services.AddScoped<ReportService>();
        services.AddScoped<PersonAccountService>();
        services.AddScoped<PersonDuplicateService>();
        return services;
    }
}
