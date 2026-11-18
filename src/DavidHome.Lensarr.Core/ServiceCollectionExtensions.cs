using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DavidHome.Lensarr.Core;

/// <summary>Dependency-injection registration for the services in this assembly.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers shared catalog/gate/status services and scoped provider-dependent workflows.</summary>
    /// <param name="services">The application&apos;s dependency-injection service collection or service provider.</param>
    /// <returns>The service collection with shared coordination and scoped synchronization, cleanup and reports.</returns>
    public static IServiceCollection AddLensarrCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<NoticeChangeSignal>();
        services.AddScoped<PublicNoticeService>();
        services.AddScoped<PublicNoticeKeepService>();
        services.AddScoped<KeepDecisionService>();
        services.AddScoped<ProtectionRemovalService>();
        services.AddSingleton<OperationGate>();
        services.AddSingleton<CleanupCoordinator>();
        services.AddSingleton<SyncStatus>();
        services.AddSingleton<IProgress<ProviderReadProgress>>(provider => provider.GetRequiredService<SyncStatus>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => provider.GetRequiredService<ReportingRuntime>().SmtpDelivery);
        services.AddScoped<SmtpDispatchLease>();
        services.AddScoped<SmtpDispatchSession>();
        services.AddScoped<ReadinessDeliveryService>();
        services.AddSingleton<IExceptionDiagnostics, ExceptionDiagnostics>();
        services.AddSingleton<SyncHistoryService>();
        services.AddSingleton<CatalogService>();
        services.AddSingleton<AnalyticsService>();
        services.AddSingleton<PersonActivityService>();
        services.AddScoped<SyncService>();
        services.AddScoped<CleanupService>();
        services.AddScoped<CleanupWorkflowService>();
        services.AddScoped<CleanupReviewPreparationService>();
        services.AddScoped<CleanupLifecycleService>();
        services.AddScoped<ReportService>();
        services.AddScoped<NoticeRecipientResolutionService>();
        services.AddScoped<PersonAccountService>();
        services.AddScoped<LibraryAccessService>();
        services.AddScoped<PersonPreferenceService>();
        services.AddScoped<PersonDuplicateService>();
        return services;
    }
}
