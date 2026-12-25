using System.Threading.RateLimiting;
using System.ComponentModel.DataAnnotations;
using Asp.Versioning;
using DavidHome.Lensarr.AI.OpenAI;
using DavidHome.Lensarr.Configuration;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Diagnostics;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Notifications.Email;
using DavidHome.Lensarr.Operations;
using DavidHome.Lensarr.PlexSetup;
using DavidHome.Lensarr.Rendering;
using DavidHome.Lensarr.Security;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);
var reporting = builder.Configuration.GetSection(ReportingOptions.SectionName).Get<ReportingOptions>() ?? new();
Validator.ValidateObject(reporting, new ValidationContext(reporting), validateAllProperties: true);
var dataPath = Path.GetFullPath(reporting.DataPath, builder.Environment.ContentRootPath);
Directory.CreateDirectory(dataPath);
if (!OperatingSystem.IsWindows())
{
    File.SetUnixFileMode(dataPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
}
builder.Configuration["Reporting:DataPath"] = dataPath;
builder.Services.AddOptions<ReportingOptions>().Bind(builder.Configuration.GetSection(ReportingOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
var demo = reporting.DemoMode;
builder.Services.AddSingleton(new ReportingRuntime(demo, reporting.SyncHistoryRetentionDays, reporting.ApplicationUrl, reporting.EmailItemLimit, reporting.PermissionFreshnessHours)
{
    SmtpDelivery = reporting.SmtpDelivery,
    CleanupReviewLeadHours = reporting.CleanupReviewLeadHours
});
builder.Services.AddDataProtection().SetApplicationName("DavidHome.Lensarr")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataPath, "keys")));
builder.Services.AddSingleton<ISecretProtector, SecretProtector>();
builder.Services.AddSingleton<INoticeProtection, NoticeProtection>();
builder.Services.AddSqliteReportingStorage(Path.Combine(dataPath, demo ? "demo.db" : "reporting.db"));
builder.Services.AddLensarrCore();
builder.Services.AddMediaPlatformIntegrations();
builder.Services.AddSingleton<IArtworkFiles>(services => new FileArtworkStore(Path.Combine(dataPath, "artwork"),
    services.GetRequiredService<ILogger<FileArtworkStore>>()));
builder.Services.AddScoped<ArtworkSyncService>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<PlexSetupSessions>();
builder.Services.AddScoped<PlexSetupService>();
builder.Services.AddOpenAiExceptionRules();
builder.Services.AddEmailReports();
builder.Services.AddApplicationIdentity(Path.Combine(dataPath, demo ? "demo-identity.db" : "identity.db"), reporting.SecureCookies);
builder.Services.AddNoticeSessionIsolation();
builder.Services.AddSingleton<StartupState>();
builder.Services.AddSingleton<IReportingInitializationProgress>(services => services.GetRequiredService<StartupState>());
builder.Services.AddSingleton<IStartupPreparation, ApplicationStartupPreparation>();
builder.Services.AddHostedService<ApplicationStartupService>();
builder.Services.AddSingleton<BackgroundOperations>();
builder.Services.AddHostedService(p => p.GetRequiredService<BackgroundOperations>());
builder.Services.AddHostedService<NoticeDeliveryWorker>();
builder.Services.AddHostedService<CleanupOwnershipWorker>();
builder.Services.AddSingleton<CleanupReviewWorker>();
builder.Services.AddHostedService(p => p.GetRequiredService<CleanupReviewWorker>());
builder.Services.AddControllersWithViews().AddJsonOptions(o =>
{
    o.JsonSerializerOptions.RespectNullableAnnotations = true;
    o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase));
}).ConfigureApiBehaviorOptions(o => o.InvalidModelStateResponseFactory = _ =>
    new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(new
    {
        error = "The request has invalid or missing fields."
    }));
builder.Services.AddScoped<IReportRenderer, RazorReportRenderer>();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddApiVersioning(o =>
{
    o.ApiVersionReader = new UrlSegmentApiVersionReader();
    o.ReportApiVersions = true;
}).AddMvc();
builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "X-CSRF-TOKEN";
    o.Cookie.SecurePolicy = reporting.SecureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
});
builder.Services.AddAuthorization(o => o.AddPolicy(ApplicationRoles.Administrator, p => p.RequireRole(ApplicationRoles.Administrator)));
builder.Services.AddPublicNoticeLimits();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 1_048_576);
var app = builder.Build();
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "same-origin";
        context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
        if (PublicNoticeHttp.IsPublic(context))
        {
            PublicNoticeHttp.Headers(context);
        }
        else if (context.Request.Path.StartsWithSegments("/api"))
        {
            // Identity cookie renewal also changes cache headers. Restore only an explicitly
            // private MVC policy on successful, authenticated responses; keep other APIs uncached.
            var cache = context.GetEndpoint()?.Metadata.GetMetadata<ResponseCacheAttribute>();
            context.Response.Headers.CacheControl = cache is { Location: ResponseCacheLocation.Client, NoStore: false } &&
                                                    context.User.Identity?.IsAuthenticated == true &&
                                                    context.Response.StatusCode is StatusCodes.Status200OK or StatusCodes.Status304NotModified
                ? $"private, max-age={cache.Duration}"
                : "no-store";
        }
        else if (!app.Environment.IsDevelopment() && context.Request.Path.StartsWithSegments("/dist") &&
            Path.GetExtension(context.Request.Path.Value) is ".js" or ".css" &&
            context.Response.StatusCode is StatusCodes.Status200OK or StatusCodes.Status304NotModified)
        {
            context.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
        }
        return Task.CompletedTask;
    });
    await next(context);
});
app.UseExceptionHandler();
app.UseRouting();
app.UseMiddleware<StartupAvailabilityMiddleware>();
app.UseNoticeSessionIsolation();
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(context.Request.Method) &&
        !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method))
    {
        await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
    }
    await next(context);
});
app.Map("/notice/{**path}", () => Results.NotFound(new { error = "This private notice link is invalid or has expired." }));
app.MapStaticAssets().ShortCircuit();
new StartupEndpointConventionBuilder(app.MapControllers()).ShortCircuit();
app.Map("/api/{**path}", () => Results.NotFound(new { error = "API route not found." })).ShortCircuit();
app.MapFallbackToFile("dist/index.html", new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache"
}).ShortCircuit();
await app.RunAsync();

