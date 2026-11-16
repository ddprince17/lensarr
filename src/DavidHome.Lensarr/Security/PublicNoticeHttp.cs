using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace DavidHome.Lensarr.Security;

/// <summary>Isolates public read-only notice routes from session authentication and secret-bearing URLs.</summary>
public static class PublicNoticeHttp
{
    /// <summary>Whether the request uses the reserved public notice namespace, after PathBase handling.</summary>
    /// <param name="context">The current request.</param>
    /// <returns>Whether public notice policy applies.</returns>
    public static bool IsPublic(HttpContext context) => context.Request.Path.StartsWithSegments("/notice");

    /// <summary>Applies privacy and resource policies to public shells, data, errors and watch responses.</summary>
    /// <param name="context">The current response.</param>
    public static void Headers(HttpContext context)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers.Pragma = "no-cache";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    }

    /// <summary>Registers bounded public request and watch-connection rates, without trusting forwarded client headers.</summary>
    /// <param name="services">The application registrations.</param>
    /// <returns>The registrations.</returns>
    public static IServiceCollection AddPublicNoticeLimits(this IServiceCollection services)
    {
        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => IsPublic(context)
                ? RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ =>
                    new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
                : RateLimitPartition.GetNoLimiter("authenticated-application"));
            options.AddPolicy("notice-watch", context => RateLimitPartition.GetConcurrencyLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new ConcurrencyLimiterOptions { PermitLimit = 16, QueueLimit = 0 }));
        });
    }

    /// <summary>Runs normal session authentication and authorization only outside the reserved public namespace.</summary>
    /// <param name="application">The routed application pipeline.</param>
    /// <returns>The application pipeline.</returns>
    public static IApplicationBuilder UseNoticeSessionIsolation(this IApplicationBuilder application) =>
        application.UseWhen(context => !IsPublic(context), authenticated =>
        {
            authenticated.UseAuthentication();
            authenticated.UseAuthorization();
        });
}
