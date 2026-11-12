namespace DavidHome.Lensarr.Operations;

/// <summary>Rejects unavailable operations before authentication, controller activation or side effects.</summary>
/// <param name="next">The authenticated application pipeline.</param>
public sealed class StartupAvailabilityMiddleware(RequestDelegate next)
{
    /// <summary>Admits only endpoints whose preparation dependency has completed.</summary>
    /// <param name="context">The matched request, without authenticated database access yet.</param>
    /// <param name="startup">Database-free readiness state.</param>
    /// <returns>A bounded unavailable response or the normal endpoint pipeline.</returns>
    public async Task InvokeAsync(HttpContext context, StartupState startup)
    {
        var snapshot = startup.Snapshot;
        var identityOnly = context.GetEndpoint()?.Metadata.GetMetadata<IdentityStartupAccessAttribute>() is not null;
        if (!(identityOnly ? snapshot.IdentityReady : snapshot.Ready))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "5";
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsJsonAsync(new
            {
                error = snapshot.ErrorCode is null ? "Lensarr is preparing. Try again shortly." : "Preparation could not finish. Check the server logs.",
                code = snapshot.ErrorCode ?? "initializing",
                startup = snapshot
            }, context.RequestAborted);
            return;
        }
        await next(context);
    }
}
