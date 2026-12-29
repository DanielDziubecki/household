using System.Collections.Concurrent;
using Household.Web.Data;
using Household.Web.Pages;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Household.Tests;

/// <summary>Collects everything one host logs, at every level.</summary>
internal sealed class CaptureLogs : ILoggerProvider
{
    private readonly ConcurrentQueue<Entry> _entries = new();

    public IEnumerable<string> Messages => _entries.Select(entry => entry.Message);

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);
    public void Dispose() { }

    /// <summary>Exactly one failed-reading warning, with the status name and nothing else about the reading.</summary>
    public void AssertOneFailedReading(SourceStatus status) => Assert.Equal($"Reading failed: {status}.", Assert.Single(ReadingWarnings()));

    public void AssertNoFailedReading() => Assert.Empty(ReadingWarnings());

    private IEnumerable<string> ReadingWarnings() => _entries
        .Where(entry => entry.Level >= LogLevel.Warning && entry.Category == typeof(IndexModel).FullName).Select(entry => entry.Message);

    private sealed record Entry(LogLevel Level, string Category, string Message);

    private sealed class Logger(CaptureLogs logs, string category) : ILogger
    {
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            logs._entries.Enqueue(new(logLevel, category, formatter(state, exception) + exception));
    }
}
