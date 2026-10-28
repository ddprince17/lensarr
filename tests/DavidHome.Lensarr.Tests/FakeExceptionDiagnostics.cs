using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

// Used with NullLogger in tests that exercise workflows rather than diagnostic redaction.
internal sealed class FakeExceptionDiagnostics : IExceptionDiagnostics
{
    internal static FakeExceptionDiagnostics Instance { get; } = new();
    public Exception Sanitize(Exception exception, Connection connection) => exception;
    public string SanitizeText(string text, Connection connection) => text;
    public Task<Exception> SanitizeAsync(Exception exception, CancellationToken ct = default) => Task.FromResult(exception);
}
