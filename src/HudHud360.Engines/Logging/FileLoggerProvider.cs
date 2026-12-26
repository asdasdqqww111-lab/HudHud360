using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;

namespace HudHud360.Engines.Logging;

/// <summary>Minimal local file logger (one file per day, no network). Logs\app-yyyyMMdd.log under the platform root.</summary>
public sealed class FileLoggerProvider(string folder, LogLevel minLevel = LogLevel.Information, string filePrefix = "app") : ILoggerProvider
{
    public LogLevel MinLevel { get; } = minLevel;
    private readonly object _lock = new();
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();

    public ILogger CreateLogger(string categoryName) => _loggers.GetOrAdd(categoryName, c => new FileLogger(this, c));

    internal void Write(LogLevel level, string category, string message, Exception? ex)
    {
        if (level < MinLevel) return;
        var line = new StringBuilder().Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(" [").Append(level).Append("] ")
            .Append(category).Append(": ").Append(message);
        if (ex is not null) line.AppendLine().Append(ex);
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"{filePrefix}-{DateTime.Now:yyyyMMdd}.log"), line.AppendLine().ToString(), Encoding.UTF8);
            }
            catch (IOException io)
            {
                // Logging must never crash the application; fall back to the debugger output.
                global::System.Diagnostics.Debug.WriteLine($"HudHud360 log write failed: {io.Message}\n{line}");
            }
        }
    }

    public void Dispose() => _loggers.Clear();

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= owner.MinLevel;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Write(logLevel, category, formatter(state, exception), exception);
    }
}
