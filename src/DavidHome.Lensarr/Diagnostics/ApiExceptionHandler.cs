using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Diagnostics;

namespace DavidHome.Lensarr.Diagnostics;

/// <summary>Logs request failures once and preserves the API's safe JSON error contract.</summary>
/// <param name="logger">Categorized exception logging with a request trace identifier.</param>
/// <param name="diagnostics">Removes configured credentials from exception details before logging.</param>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger, IExceptionDiagnostics diagnostics) : IExceptionHandler
{
    private readonly ILogger<ApiExceptionHandler> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));

    /// <inheritdoc />
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, message) = exception switch
        {
            AntiforgeryValidationException => (StatusCodes.Status400BadRequest, "Security token expired. Refresh the page and try again."),
            ReportingException error => (error.StatusCode, error.Message),
            BadHttpRequestException error => (error.StatusCode, "The request has invalid or missing fields."),
            _ => (StatusCodes.Status500InternalServerError, "The operation failed. Check configuration and connection health.")
        };
        var diagnostic = await _diagnostics.SanitizeAsync(exception, cancellationToken);
        _logger.Log(status >= 500 ? LogLevel.Error : LogLevel.Warning, diagnostic,
            "Request {Method} failed with HTTP {StatusCode}. Trace {TraceId}.", httpContext.Request.Method, status, httpContext.TraceIdentifier);
        httpContext.Response.StatusCode = status;
        if (exception is ReportingException { NoticePreparation: { } preparation })
        {
            await httpContext.Response.WriteAsJsonAsync(new
            {
                error = message,
                traceId = httpContext.TraceIdentifier,
                noticePreparation = new
                {
                    kind = JsonNamingPolicy.CamelCase.ConvertName(preparation.Kind.ToString()),
                    reason = JsonNamingPolicy.CamelCase.ConvertName(preparation.Reason.ToString()),
                    personId = preparation.PersonId,
                    action = JsonNamingPolicy.CamelCase.ConvertName(preparation.Action.ToString())
                }
            }, cancellationToken);
        }
        else if (exception is ReportingException { CleanupPlans: { } plans })
        {
            await httpContext.Response.WriteAsJsonAsync(new { error = message, traceId = httpContext.TraceIdentifier, cleanupPlans = plans }, cancellationToken);
        }
        else if (exception is ReportingException { KeepDecision: { } selection })
        {
            await httpContext.Response.WriteAsJsonAsync(new
            {
                error = message,
                traceId = httpContext.TraceIdentifier,
                keepDecision = new { reason = selection.Reason, affectedIds = selection.AffectedIds }
            }, cancellationToken);
        }
        else
        {
            await httpContext.Response.WriteAsJsonAsync(new { error = message, traceId = httpContext.TraceIdentifier }, cancellationToken);
        }
        return true;
    }
}
