using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;
using DavidHome.MediaLibrary.Reporting.Integrations.Plex;
using DavidHome.MediaLibrary.Reporting.Integrations.Seerr;
using DavidHome.MediaLibrary.Reporting.Integrations.Servarr;
using DavidHome.MediaLibrary.Reporting.Integrations.Tautulli;
using DavidHome.MediaLibrary.Reporting.Integrations.Wizarr;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.MediaLibrary.Reporting.Integrations;

/// <summary>Dependency-injection registration for the services in this assembly.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers the typed provider transport and adapters for request and operation scopes.</summary>
    /// <param name="services">The application&apos;s dependency-injection service collection or service provider.</param>
    /// <returns>The service collection with factory-managed HTTP handlers and scoped adapters.</returns>
    public static IServiceCollection AddMediaPlatformIntegrations(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient<IArtworkCache, ArtworkHttpClient>(client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddHttpClient<PlatformHttp>(client => client.Timeout = TimeSpan.FromSeconds(90))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddHttpClient<PlexAccountClient>(client =>
        {
            client.BaseAddress = new Uri("https://plex.tv/api/v2/");
            client.Timeout = TimeSpan.FromSeconds(20);
            client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddHttpClient<PlexUserDirectoryClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddScoped<IPlatformConnector, PlexConnector>();
        services.AddScoped<IPlatformConnector, JellyfinConnector>();
        services.AddScoped<IPlatformConnector, TautulliConnector>();
        services.AddScoped<IPlatformConnector, SeerrConnector>();
        services.AddScoped<IPlatformConnector, WizarrConnector>();
        services.AddScoped<IPlatformConnector>(p => new ServarrConnector(p.GetRequiredService<PlatformHttp>(), ProviderKind.Radarr));
        services.AddScoped<IPlatformConnector>(p => new ServarrConnector(p.GetRequiredService<PlatformHttp>(), ProviderKind.Sonarr));
        return services;
    }
}
