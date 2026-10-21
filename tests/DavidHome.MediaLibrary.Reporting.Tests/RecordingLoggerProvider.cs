using Microsoft.Extensions.Logging;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class RecordingLoggerProvider : ILoggerProvider
{
    internal RecordingLogger<object> Log { get; } = new();
    public ILogger CreateLogger(string categoryName) => Log;
    public void Dispose()
    {
    }
}
