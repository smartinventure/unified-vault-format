using Microsoft.Extensions.Logging;

namespace UvfLib.Tests.Uvf;

/// <summary>Keeps every log entry as the text a log file would show, exception included.</summary>
internal sealed class RecordingLogger : ILogger
{
    public List<string> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Entries.Add($"{formatter(state, exception)} {exception}".Trim());
}
