using Asp.Versioning;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Exposes isolated notice reads and separately proof-authorized pending keep requests without ambient identity cookies.</summary>
/// <param name="keeps">Separately scoped explicit pending keep requests.</param>
/// <param name="notices">Canonical capability authorization and bounded item reads.</param>
/// <param name="changes">Local commit wakeups, used only to improve revocation feedback.</param>
/// <param name="clock">The authoritative deadline clock.</param>
/// <param name="environment">The built public shell location.</param>
/// <param name="logger">Records expected connection cancellation without secret values.</param>
[ApiController]
[ApiVersionNeutral]
[AllowAnonymous]
[Route("notice")]
public sealed class PublicNoticesController(PublicNoticeService notices, PublicNoticeKeepService keeps, NoticeChangeSignal changes, TimeProvider clock,
    IWebHostEnvironment environment, ILogger<PublicNoticesController> logger) : ControllerBase
{
    /// <summary>Returns the separate public shell; no link is created or validated by this shell request.</summary>
    /// <returns>The self-contained public application shell.</returns>
    [HttpGet("")]
    public IActionResult Shell()
    {
        if (!Request.Path.Value!.EndsWith('/'))
        {
            return Redirect(Request.PathBase.Add("/notice/").Value!);
        }
        var file = environment.WebRootFileProvider.GetFileInfo("dist/notice.html");
        return file.Exists && file.PhysicalPath is not null ? PhysicalFile(file.PhysicalPath, "text/html; charset=utf-8") :
            StatusCode(503, new { error = "The notice page is temporarily unavailable." });
    }

    /// <summary>Reads one canonical-authorized frozen page. No recipient or plan query parameter is accepted as authority.</summary>
    /// <param name="search">One global word-prefix search across this frozen notice.</param>
    /// <param name="filter">One of all, related or other; a view hint, never authorization.</param>
    /// <param name="cursor">The protected continuation, bound to this token and search.</param>
    /// <param name="pageSize">The bounded page size, default ten.</param>
    /// <param name="ct">Cancellation requested by the client.</param>
    /// <returns>The authorized page or a generic invalid/expired response.</returns>
    [HttpGet("items")]
    public async Task<IActionResult> Items([FromQuery] string? search, [FromQuery] string? cursor, [FromQuery] int pageSize = 10, CancellationToken ct = default, [FromQuery] string? filter = null)
    {
        var started = Stopwatch.GetTimestamp();
        var page = await notices.PageAsync(Bearer(), search, cursor, pageSize, ct, NoticeFilters.Parse(filter), KeepProof());
        var read = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        started = Stopwatch.GetTimestamp();
        var json = JsonSerializer.SerializeToUtf8Bytes(page, ModelJson.Options);
        var serialization = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        Response.Headers["Server-Timing"] = "read;dur=" + read.ToString("F2", CultureInfo.InvariantCulture) +
            ", serialize;dur=" + serialization.ToString("F2", CultureInfo.InvariantCulture);
        return File(json, "application/json; charset=utf-8");
    }

    /// <summary>Clears an opened page on invalidation; every data read separately performs authoritative authorization.</summary>
    /// <param name="ct">The client connection lifetime.</param>
    /// <returns>An SSE UX connection without any private item content or secret values.</returns>
    [HttpGet("watch")]
    [EnableRateLimiting("notice-watch")]
    public async Task<IActionResult> Watch(CancellationToken ct)
    {
        var token = Bearer();
        var version = changes.Version;
        var access = await notices.AccessAsync(token, ct);
        if (access is null)
        {
            return NotFound(new { error = "This private notice link is invalid or has expired." });
        }
        Response.ContentType = "text/event-stream";
        Response.Headers["X-Accel-Buffering"] = "no";
        await Response.StartAsync(ct);
        try
        {
            await Response.WriteAsync("event: ready\ndata: {}\n\n", ct);
            await Response.Body.FlushAsync(ct);
            while (!ct.IsCancellationRequested)
            {
                // Periodic canonical reads also cover other instances, reconnects and a stale Waiting phase.
                access = await notices.AccessAsync(token, ct);
                if (access is null)
                {
                    await Response.WriteAsync("event: revoked\ndata: {}\n\n", ct);
                    await Response.Body.FlushAsync(ct);
                    break;
                }
                var current = changes.Version;
                await Response.WriteAsync(current != version ? "event: refresh\ndata: {}\n\n" : ": check\n\n", ct);
                await Response.Body.FlushAsync(ct);
                version = current;
                var untilDeadline = access.CapturedDeadline is { } deadline ? deadline - clock.GetUtcNow() : TimeSpan.FromSeconds(1);
                var delay = untilDeadline <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) :
                    untilDeadline < TimeSpan.FromSeconds(1) ? untilDeadline : TimeSpan.FromSeconds(1);
                await Task.WhenAny(changes.ChangedAsync(version), Task.Delay(delay, clock, ct));
            }
        }
        catch (OperationCanceledException exception) when (ct.IsCancellationRequested)
        {
            logger.LogDebug(ExceptionDiagnostics.WithoutMessages(exception), "Public notice watch closed. Trace {TraceId}.", HttpContext.TraceIdentifier);
        }
        return new EmptyResult();
    }

    /// <summary>Reads only this scoped recipient's existing request; this GET never creates one.</summary>
    [HttpGet("keep-requests/{position:int}")]
    public async Task<IActionResult> KeepState(int position, CancellationToken ct) =>
        Ok(await keeps.StateAsync(Bearer(), KeepProof(), position, ct));

    /// <summary>Creates one explicitly confirmed pending request with a separate purpose-bound proof.</summary>
    [HttpPost("keep-requests")]
    [Consumes("application/json")]
    [RequestSizeLimit(8192)]
    [EnableRateLimiting("notice-keep")]
    public async Task<IActionResult> RequestKeep([FromBody] DavidHome.Lensarr.Api.PublicKeepInput input, CancellationToken ct)
    {
        await RequireKeepOriginAsync(ct);
        return Ok(await keeps.CreateAsync(Bearer(), KeepProof(), input.Position, input.Reason, ct));
    }

    /// <summary>Creates only the explicitly reviewed frozen subset, atomically and with the same independent write proof.</summary>
    [HttpPost("keep-requests/bulk")]
    [Consumes("application/json")]
    [RequestSizeLimit(8192)]
    [EnableRateLimiting("notice-keep")]
    public async Task<IActionResult> RequestKeeps([FromBody] DavidHome.Lensarr.Api.PublicKeepBulkInput input, CancellationToken ct)
    {
        await RequireKeepOriginAsync(ct);
        return Ok(await keeps.CreateBulkAsync(Bearer(), KeepProof(), input.Positions, input.Reason, ct));
    }

    private async Task RequireKeepOriginAsync(CancellationToken ct)
    {
        var origin = Request.Headers.Origin;
        var site = Request.Headers["Sec-Fetch-Site"];
        if (origin.Count != 1 || !Uri.TryCreate(origin[0], UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 ||
            uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            site.Count > 1 || site.Count == 1 && site[0] != "same-origin")
        {
            throw new ReportingException("Open the original private notice link and submit your request from that page.", 403);
        }
        var access = await notices.AccessAsync(Bearer(), ct);
        if (access is null || access.Grant.KeepProofHash.Length != 64)
        {
            throw new ReportingException("This keep-request link is invalid, unavailable or has expired.", 404);
        }
        if (!string.Equals(uri.GetLeftPart(UriPartial.Authority), access.Grant.KeepOrigin, StringComparison.OrdinalIgnoreCase))
        {
            throw new ReportingException("Open the original private notice link and submit your request from that page.", 403);
        }
    }

    private string KeepProof()
    {
        var values = Request.Headers["X-Notice-Keep-Proof"];
        return values.Count == 1 && values[0] is { Length: 43 } proof ? proof : "";
    }

    private string Bearer()
    {
        var values = Request.Headers.Authorization;
        if (values.Count != 1 || values[0] is not { } value || !value.StartsWith("Bearer ", StringComparison.Ordinal) || value.Length != 50)
        {
            return "";
        }
        return value[7..];
    }
}
