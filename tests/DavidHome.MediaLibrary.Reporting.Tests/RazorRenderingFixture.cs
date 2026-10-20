using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Rendering;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class RazorRenderingFixture : IAsyncDisposable
{
    private readonly WebApplication application;
    private readonly AsyncServiceScope scope;
    private readonly string contentRoot = Path.Combine(Path.GetTempPath(), "library-razor-tests-" + Guid.NewGuid().ToString("N"));
    public IReportRenderer Renderer { get; }

    public RazorRenderingFixture()
    {
        Directory.CreateDirectory(contentRoot);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(RazorReportRenderer).Assembly.GetName().Name,
            ContentRootPath = contentRoot,
            EnvironmentName = Environments.Production
        });
        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(RazorReportRenderer).Assembly);
        builder.Services.AddScoped<IReportRenderer, RazorReportRenderer>();
        application = builder.Build();
        scope = application.Services.CreateAsyncScope();
        Renderer = scope.ServiceProvider.GetRequiredService<IReportRenderer>();
    }

    public async ValueTask DisposeAsync()
    {
        await scope.DisposeAsync();
        await application.DisposeAsync();
        Directory.Delete(contentRoot, recursive: true);
    }
}
