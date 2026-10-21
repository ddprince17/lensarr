using System.Threading.RateLimiting;
using System.ComponentModel.DataAnnotations;
using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.AI.OpenAI;
using DavidHome.MediaLibrary.Reporting.Configuration;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Notifications.Email;
using DavidHome.MediaLibrary.Reporting.Operations;
using DavidHome.MediaLibrary.Reporting.PlexSetup;
using DavidHome.MediaLibrary.Reporting.Rendering;
using DavidHome.MediaLibrary.Reporting.Security;
using DavidHome.MediaLibrary.Reporting.Storage.Sqlite;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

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
builder.Services.AddSingleton(new ReportingRuntime(demo, reporting.SyncHistoryRetentionDays, reporting.ApplicationUrl));
builder.Services.AddDataProtection().SetApplicationName("DavidHome.MediaLibrary.Reporting")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataPath, "keys")));
builder.Services.AddSingleton<ISecretProtector, SecretProtector>();
builder.Services.AddSqliteReportingStorage(Path.Combine(dataPath, demo ? "demo.db" : "reporting.db"));
builder.Services.AddMediaLibraryReportingCore();
builder.Services.AddMediaPlatformIntegrations();
builder.Services.AddSingleton<IArtworkFiles>(new FileArtworkStore(Path.Combine(dataPath, "artwork")));
builder.Services.AddScoped<ArtworkSyncService>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<PlexSetupSessions>();
builder.Services.AddScoped<PlexSetupService>();
builder.Services.AddOpenAiExceptionRules();
builder.Services.AddEmailReports();
builder.Services.AddSingleton<IPasswordHasher<LocalAccount>, PasswordHasher<LocalAccount>>();
builder.Services.Configure<PasswordHasherOptions>(o => o.IterationCount = 310000);
builder.Services.AddSingleton<AccountService>();
builder.Services.AddSingleton<BackgroundOperations>();
builder.Services.AddHostedService(p => p.GetRequiredService<BackgroundOperations>());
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
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = reporting.SecureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(12);
    o.SlidingExpiration = false;
    o.Events.OnValidatePrincipal = c => c.HttpContext.RequestServices.GetRequiredService<AccountService>().ValidateCookieAsync(c);
});
builder.Services.AddAuthorization(o => o.AddPolicy("admin", p => p.RequireRole("admin")));
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 1_048_576);
var app = builder.Build();
await app.Services.GetRequiredService<IReportingStore>().InitializeAsync();
if (demo)
{
    await DemoData.InitializeAsync(app.Services);
    await DemoSyncHistory.InitializeAsync(app.Services);
}
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<SyncHistoryService>().RecoverAsync(CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<CleanupService>().RecoverAsync(CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<ReportService>().RecoverAsync(CancellationToken.None);
}
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "same-origin";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.Headers.CacheControl = "no-store";
    }
    else if (!app.Environment.IsDevelopment() && context.Request.Path.StartsWithSegments("/dist") &&
        Path.GetExtension(context.Request.Path.Value) is ".js" or ".css")
    {
        // Webpack hashes bundle filenames; apply their cache policy after static asset headers.
        context.Response.OnStarting(() =>
        {
            if (context.Response.StatusCode is StatusCodes.Status200OK or StatusCodes.Status304NotModified)
            {
                context.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
            }
            return Task.CompletedTask;
        });
    }
    try
    {
        await next(context);
    }
    catch (AntiforgeryValidationException)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "Security token expired. Refresh the page and try again."
        });
    }
    catch (ReportingException ex)
    {
        context.Response.StatusCode = ex.StatusCode;
        await context.Response.WriteAsJsonAsync(new
        {
            error = ex.Message
        });
    }
    catch (BadHttpRequestException ex)
    {
        context.Response.StatusCode = ex.StatusCode;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "The request has invalid or missing fields."
        });
    }
    catch (Exception ex) when (!context.Response.HasStarted && ex is not OperationCanceledException)
    {
        // The HTTP boundary reports a safe 500; inner workflows must not hide unexpected failures.
        app.Logger.LogError("Request failed ({ExceptionType}), trace {TraceId}. {StackTrace}",
            ex.GetType().Name, context.TraceIdentifier, ex.StackTrace);
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "The operation failed. Check configuration and connection health.",
            traceId = context.TraceIdentifier
        });
    }
});
app.UseAuthentication();
app.UseAuthorization();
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
app.MapStaticAssets();
app.MapControllers();
app.Map("/api/{**path}", () => Results.NotFound(new { error = "API route not found." }));
app.MapFallbackToFile("dist/index.html", new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache"
});
await app.RunAsync();

