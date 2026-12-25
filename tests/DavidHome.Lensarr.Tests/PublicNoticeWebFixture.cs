using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Asp.Versioning;
using DavidHome.Lensarr.AI.OpenAI;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Diagnostics;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Operations;
using DavidHome.Lensarr.Rendering;
using DavidHome.Lensarr.Security;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Tests;

internal sealed class PublicNoticeWebFixture : IAsyncDisposable
{
    private WebApplication application = null!;
    private readonly int _emailItemLimit;
    private readonly bool _configuredUrl;
    private readonly bool _trustedProxy;
    internal TestFixture Data { get; }
    internal HttpClient Admin { get; private set; } = null!;
    internal CookieContainer Cookies { get; } = new();
    internal string BaseUrl { get; private set; } = "";
    internal string IdentityPath => Path.Combine(Path.GetDirectoryName(Data.DatabasePath)!, "notice-identity.db");
    internal string Root { get; }
    internal StartupState Startup { get; }
    internal INoticeProtection Protection => application.Services.GetRequiredService<INoticeProtection>();
    internal IServiceProvider Services => application.Services;
    internal bool RunNoticeDelivery { get; init; }
    internal IReportRenderer? RendererOverride { get; init; }

    internal PublicNoticeWebFixture(TimeProvider? clock = null, int emailItemLimit = 10, bool configuredUrl = true, bool trustedProxy = false)
    {
        _emailItemLimit = emailItemLimit;
        _configuredUrl = configuredUrl;
        _trustedProxy = trustedProxy;
        Data = new TestFixture(clock, emailItemLimit: emailItemLimit);
        Startup = new StartupState(clock ?? TimeProvider.System);
        Root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(Root, "DavidHome.Lensarr.sln")))
        {
            Root = Directory.GetParent(Root)?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }

    internal async Task StartAsync(string prefix = "")
    {
        await Data.InitializeAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(RazorReportRenderer).Assembly.GetName().Name,
            ContentRootPath = Path.Combine(Root, "src", "DavidHome.Lensarr"),
            EnvironmentName = Environments.Production
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection().SetApplicationName("DavidHome.Lensarr")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(Path.GetDirectoryName(Data.DatabasePath)!, "notice-keys")));
        builder.Services.AddSingleton<ISecretProtector, SecretProtector>();
        builder.Services.AddSingleton<INoticeProtection, NoticeProtection>();
        builder.Services.AddSqliteReportingStorage(Data.DatabasePath);
        builder.Services.AddSingleton<IReportingStore>(Data.Store);
        builder.Services.AddLensarrCore();
        builder.Services.AddOpenAiExceptionRules();
        builder.Services.AddSingleton(Data.NoticeChanges);
        builder.Services.AddSingleton(Data.Clock);
        builder.Services.AddSingleton(_ => new ReportingRuntime(false, ApplicationUrl: _configuredUrl ? BaseUrl.TrimEnd('/') : null, EmailItemLimit: _emailItemLimit));
        builder.Services.AddMediaPlatformIntegrations();
        builder.Services.AddSingleton<IReportSender>(Data.Sender);
        builder.Services.AddScoped<IReportRenderer, RazorReportRenderer>();
        if (RendererOverride is not null)
        {
            builder.Services.AddSingleton(RendererOverride);
        }
        builder.Services.AddApplicationIdentity(IdentityPath, false);
        builder.Services.AddNoticeSessionIsolation();
        builder.Services.AddSingleton(Startup);
        builder.Services.AddSingleton<BackgroundOperations>();
        builder.Services.AddSingleton<CleanupReviewWorker>();
        if (RunNoticeDelivery)
        {
            builder.Services.AddHostedService<NoticeDeliveryWorker>();
        }
        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(PublicNoticesController).Assembly).AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        });
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<ApiExceptionHandler>();
        builder.Services.AddApiVersioning(options => options.ApiVersionReader = new UrlSegmentApiVersionReader()).AddMvc();
        builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
        builder.Services.AddAuthorization(options => options.AddPolicy(ApplicationRoles.Administrator, policy => policy.RequireRole(ApplicationRoles.Administrator)));
        builder.Services.AddPublicNoticeLimits();
        builder.Services.AddRateLimiter(options => options.AddPolicy("login", context =>
            System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("isolated-test-login")));
        application = builder.Build();
        if (_trustedProxy)
        {
            application.UseForwardedHeaders(new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedProto
            });
        }
        if (prefix.Length > 0)
        {
            application.UsePathBase(prefix);
        }
        application.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                if (PublicNoticeHttp.IsPublic(context))
                {
                    PublicNoticeHttp.Headers(context);
                }
                return Task.CompletedTask;
            });
            await next(context);
        });
        application.UseExceptionHandler();
        application.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(Path.Combine(Root, "src", "DavidHome.Lensarr", "wwwroot"))
        });
        application.UseRouting();
        application.UseMiddleware<StartupAvailabilityMiddleware>();
        application.UseNoticeSessionIsolation();
        application.UseRateLimiter();
        application.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api") && !Microsoft.AspNetCore.Http.HttpMethods.IsGet(context.Request.Method))
            {
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
            }
            await next(context);
        });
        application.MapControllers();
        application.MapGet("/", async context =>
            await context.Response.SendFileAsync(Path.Combine(Root, "src", "DavidHome.Lensarr", "wwwroot", "dist", "index.html")));
        application.Map("/notice/{**path}", () => Microsoft.AspNetCore.Http.Results.NotFound());
        await application.Services.InitializeApplicationIdentityAsync();
        Startup.Begin("identity", 1);
        Startup.CompleteStep();
        Startup.Finish("ready");
        await application.StartAsync();
        BaseUrl = application.Urls.Single().TrimEnd('/') + prefix + "/";
        Admin = new HttpClient(new HttpClientHandler { CookieContainer = Cookies }) { BaseAddress = new Uri(BaseUrl) };
        using var response = await PostAsync("api/v1/auth/setup", new { username = "notice-admin", password = "notice-test-password-123" });
        response.EnsureSuccessStatusCode();
    }

    internal async Task<HttpResponseMessage> PostAsync(string route, object body)
    {
        var session = await Admin.GetFromJsonAsync<JsonElement>("api/v1/auth/session");
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        return await Admin.SendAsync(request);
    }

    internal async Task<(CleanupBatch Batch, string Token)> QueueAsync(int items = 15, int days = 2)
    {
        var batch = await PublicNoticeTestPlan.CreateAsync(Data, items, days);
        using var response = await PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        response.EnsureSuccessStatusCode();
        var delivery = (await Data.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.BatchId == batch.Id && row.PersonId == "first");
        return (batch, Protection.ReadMail(delivery.NoticeContentCiphertext).Token ?? throw new AssertFailedException("Expected an overflow email."));
    }

    internal HttpClient PublicClient() => new(new HttpClientHandler { UseCookies = false }) { BaseAddress = new Uri(BaseUrl) };

    internal static HttpRequestMessage Read(string route, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Authorization = new("Bearer", token);
        return request;
    }

    public async ValueTask DisposeAsync()
    {
        Admin?.Dispose();
        if (application is not null)
        {
            await application.StopAsync(TimeSpan.FromSeconds(5));
            await application.DisposeAsync();
        }
        await Data.DisposeAsync();
    }
}
