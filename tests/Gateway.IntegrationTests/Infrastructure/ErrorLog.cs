using Microsoft.Extensions.Logging;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// Appends the gateway's error logs (with exceptions) to <c>TestResults/gateway-errors.log</c>, which CI keeps with
/// the test results, so an unexpected 500 in a CI run can be diagnosed afterwards.
/// </summary>
public sealed class ErrorLogProvider : ILoggerProvider
{
    private static readonly Lock Gate = new();
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "TestResults", "gateway-errors.log");

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new ErrorLogger(categoryName);

    /// <inheritdoc />
    public void Dispose()
    {
    }

    /// <summary>
    /// Writes one entry.
    /// </summary>
    /// <param name="text">Entry.</param>
    private static void Append(string text)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, text);
        }
    }

    /// <summary>
    /// Logger for one category; records errors only.
    /// </summary>
    /// <param name="category">Category.</param>
    private sealed class ErrorLogger(string category) : ILogger
    {
        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            Append($"{DateTimeOffset.UtcNow:O} {logLevel} {category}: {formatter(state, exception)}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
    }
}
