using Microsoft.Extensions.Logging;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class RecordingLogger<T> : ILogger<T>
{
    internal List<string> Messages { get; } = [];
    internal List<Exception?> Exceptions { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Messages.Add(formatter(state, exception));
        Exceptions.Add(exception);
    }
}
