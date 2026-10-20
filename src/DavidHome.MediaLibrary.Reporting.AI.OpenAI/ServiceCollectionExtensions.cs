using DavidHome.MediaLibrary.Reporting.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.MediaLibrary.Reporting.AI.OpenAI;

/// <summary>Dependency-injection registration for the services in this assembly.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers the optional constrained OpenAI interpreter as a typed HTTP client.</summary>
    /// <param name="services">The application&apos;s dependency-injection service collection or service provider.</param>
    /// <returns>The service collection with the transient typed interpreter and managed HTTP handlers.</returns>
    public static IServiceCollection AddOpenAiExceptionRules(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient<IExceptionTitleSelector, OpenAiTitleSelector>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(90);
            client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
        })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddHttpClient<IExceptionRuleInterpreter, OpenAiRuleInterpreter>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(90);
            client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
        })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        return services;
    }
}
