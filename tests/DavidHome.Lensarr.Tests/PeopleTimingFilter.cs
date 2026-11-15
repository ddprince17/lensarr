using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DavidHome.Lensarr.Tests;

/// <summary>Test-only timing around controller work and MVC response serialization.</summary>
internal sealed class PeopleTimingFilter : IAsyncActionFilter, IAsyncResultFilter
{
    internal ConcurrentQueue<(string Path, double ActionMs, double SerializationMs)> Samples { get; } = new();

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var watch = Stopwatch.StartNew();
        await next();
        context.HttpContext.Items[this] = watch.Elapsed.TotalMilliseconds;
    }

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        var watch = Stopwatch.StartNew();
        await next();
        if (context.HttpContext.Request.Path.StartsWithSegments("/api/v1/people"))
        {
            Samples.Enqueue((context.HttpContext.Request.Path + context.HttpContext.Request.QueryString,
                context.HttpContext.Items[this] is double action ? action : 0, watch.Elapsed.TotalMilliseconds));
        }
    }
}
