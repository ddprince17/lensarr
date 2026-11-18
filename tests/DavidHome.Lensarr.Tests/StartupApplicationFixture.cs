using System.Net;
using System.Security.Claims;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Diagnostics;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Operations;
using DavidHome.Lensarr.Security;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DavidHome.Lensarr.Tests;

internal sealed class StartupApplicationFixture : IAsyncDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "lensarr-startup-" + Guid.NewGuid().ToString("N"));
    private WebApplication app = null!;
    public StartupPreparationControl Control { get; } = new();
    public FakeSender Sender { get; } = new();
    public FakeConnector Plex { get; } = new(ProviderKind.Plex);
    public bool DemoMode { get; set; }
    public Action<WebApplication>? ConfigureApplication { get; set; }
    public Action<IServiceCollection>? ConfigureServices { get; set; }
    public string EnvironmentName { get; set; } = "Development";
    public bool RunBackgroundOperations { get; set; } = true;
    public HttpClient Client { get; private set; } = null!;
    public IServiceProvider Services => app.Services;
    public StartupState State => Services.GetRequiredService<StartupState>();
    public StartupProbeStore Store => Services.GetRequiredService<StartupProbeStore>();
    public BackgroundOperations Worker => Services.GetRequiredService<BackgroundOperations>();
    public string DatabasePath => Path.Combine(directory, "reporting.db");

    public async Task SeedAsync(Func<SqliteReportingStore, Task> seed)
    {
        using var store = new SqliteReportingStore(DatabasePath);
        await store.InitializeAsync();
        await seed(store);
    }

    public async Task StartAsync()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "DavidHome.Lensarr.sln")))
        {
            root = Directory.GetParent(root)!.FullName;
        }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(StartupController).Assembly.GetName().Name,
            ContentRootPath = Path.Combine(root, "src", "DavidHome.Lensarr"),
            EnvironmentName = EnvironmentName
        });
        builder.WebHost.UseStaticWebAssets();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSqliteReportingStorage(DatabasePath);
        builder.Services.AddLensarrCore();
        builder.Services.AddSingleton<ISecretProtector, PlainSecrets>();
        builder.Services.AddSingleton<INoticeProtection, NoticeProtection>();
        builder.Services.AddSingleton(new ReportingRuntime(DemoMode));
        builder.Services.AddSingleton<IPlatformConnector>(Plex);
        builder.Services.AddSingleton<IReportSender>(Sender);
        builder.Services.AddSingleton<IReportRenderer, FakeReportRenderer>();
        builder.Services.AddApplicationIdentity(Path.Combine(directory, "identity.db"), secureCookies: false);
        builder.Services.AddSingleton<StartupState>();
        builder.Services.AddSingleton<IReportingInitializationProgress>(services => services.GetRequiredService<StartupState>());
        builder.Services.RemoveAll<IReportingStore>();
        builder.Services.AddSingleton(services => new StartupProbeStore(new SqliteReportingStore(DatabasePath, progress: services.GetRequiredService<StartupState>())));
        builder.Services.AddSingleton<IReportingStore>(services => services.GetRequiredService<StartupProbeStore>());
        builder.Services.AddSingleton<IStartupPreparation>(services => new ControlledStartupPreparation(
            new ApplicationStartupPreparation(services, services.GetRequiredService<ReportingRuntime>()), Control));
        builder.Services.AddSingleton<ApplicationStartupService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<ApplicationStartupService>());
        builder.Services.AddSingleton<BackgroundOperations>();
        if (RunBackgroundOperations)
        {
            builder.Services.AddHostedService(services => services.GetRequiredService<BackgroundOperations>());
            builder.Services.AddHostedService<NoticeDeliveryWorker>();
        }
        builder.Services.AddControllersWithViews().AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase));
        }).AddApplicationPart(typeof(StartupController).Assembly);
        builder.Services.AddApiVersioning(options => options.ApiVersionReader = new Asp.Versioning.UrlSegmentApiVersionReader()).AddMvc();
        builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
        builder.Services.AddAuthorization(options => options.AddPolicy("admin", policy => policy.RequireRole("admin")));
        builder.Services.AddRateLimiter(options => options.AddConcurrencyLimiter("login", policy => policy.PermitLimit = 10));
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<ApiExceptionHandler>();
        ConfigureServices?.Invoke(builder.Services);
        app = builder.Build();
        app.UseExceptionHandler();
        app.UseRouting();
        ConfigureApplication?.Invoke(app);
        app.UseMiddleware<StartupAvailabilityMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api") && !new[] { "GET", "HEAD", "OPTIONS" }.Contains(context.Request.Method))
            {
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
            }
            await next(context);
        });
        app.MapStaticAssets().ShortCircuit();
        new StartupEndpointConventionBuilder(app.MapControllers()).ShortCircuit();
        app.MapPost("/_startup-test/release/{phase}", (string phase) =>
        {
            if (phase == "all")
            {
                Control.ReleaseAll();
            }
            else
            {
                Control.Release(phase);
            }
            return Microsoft.AspNetCore.Http.Results.Ok();
        }).ShortCircuit();
        app.MapFallbackToFile("dist/index.html").ShortCircuit();
        await app.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
        var address = Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        Client = new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(address),
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    public void SendExistingCookie()
    {
        var options = Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "old-signed-in-user"), new Claim(ClaimTypes.Name, "Old user")
        ], IdentityConstants.ApplicationScheme));
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties
        {
            IssuedUtc = DateTimeOffset.UtcNow,
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1)
        }, IdentityConstants.ApplicationScheme);
        Client.DefaultRequestHeaders.Add("Cookie", options.Cookie.Name + "=" + options.TicketDataFormat.Protect(ticket));
    }

    public async ValueTask DisposeAsync()
    {
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
        Client?.Dispose();
        Control.Dispose();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
