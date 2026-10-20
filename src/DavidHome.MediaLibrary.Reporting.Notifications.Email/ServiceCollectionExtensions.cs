using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.MediaLibrary.Reporting.Notifications.Email;

/// <summary>Dependency-injection registration for the services in this assembly.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers the TLS SMTP report sender with application-owned secret protection.</summary>
    /// <param name="services">The application&apos;s dependency-injection service collection or service provider.</param>
    /// <returns>Registers the TLS SMTP report sender with application-owned secret protection.</returns>
    public static IServiceCollection AddEmailReports(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<IReportSender, SmtpReportSender>();
    }
}
