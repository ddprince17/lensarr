using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

// Used with NullLogger in tests that exercise workflows rather than diagnostic redaction.
internal sealed class FakeExceptionDiagnostics : IExceptionDiagnostics
{
    internal static FakeExceptionDiagnostics Instance { get; } = new();
    public Exception Sanitize(Exception exception, Connection connection) => exception;
    public Task<Exception> SanitizeAsync(Exception exception, CancellationToken ct = default) => Task.FromResult(exception);
}
