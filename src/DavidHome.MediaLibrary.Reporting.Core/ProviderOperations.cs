using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Recognizes recoverable failures only at an external provider call boundary.</summary>
internal static class ProviderOperations
{
    internal static bool IsExpectedFailure(Exception exception, CancellationToken ct) =>
        exception is ReportingException or HttpRequestException or IOException or JsonException ||
        exception is OperationCanceledException && !ct.IsCancellationRequested;

    internal static async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not ReportingException && IsExpectedFailure(ex, ct))
        {
            throw new ReportingException("Provider operation failed. Check connectivity and provider compatibility.", 502, ex);
        }
    }

    internal static async Task ExecuteAsync(Func<Task> operation, CancellationToken ct)
    {
        try
        {
            await operation().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not ReportingException && IsExpectedFailure(ex, ct))
        {
            throw new ReportingException("Provider operation failed. Check connectivity and provider compatibility.", 502, ex);
        }
    }
}
