using System;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;

namespace TiaMcp.Infrastructure
{
    /// <summary>
    /// Writes log lines to stderr and to a file. Never to stdout: stdout belongs to the MCP protocol.
    /// </summary>
    public static class Log
    {
        private static readonly object Gate = new object();
        private static TextWriter? _file;
        private static TextWriter _stderr = Console.Error;

        public static string? FilePath { get; private set; }

        public static void Init(string filePath, TextWriter stderr)
        {
            _stderr = stderr;
            try
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                var stream = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _file = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                FilePath = filePath;
            }
            catch (Exception ex)
            {
                _stderr.WriteLine($"[tia-mcp] cannot open log file '{filePath}': {ex.Message}. Logging to stderr only.");
            }
        }

        public static void Info(string message) => Write("INFO", message, null);
        public static void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);
        public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);
        public static void Debug(string message) => Write("DEBUG", message, null);

        public static void Write(string level, string message, Exception? ex)
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
            if (ex != null)
                line += Environment.NewLine + ex;
            lock (Gate)
            {
                try { _stderr.WriteLine(line); _stderr.Flush(); } catch { /* never throw from logging */ }
                try { _file?.WriteLine(line); } catch { /* never throw from logging */ }
            }
        }
    }

    /// <summary>Routes Microsoft.Extensions.Logging (MCP SDK, host) into <see cref="Log"/>.</summary>
    public sealed class LogProvider : ILoggerProvider
    {
        private readonly LogLevel _minimum;

        public LogProvider(LogLevel minimum) { _minimum = minimum; }

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _minimum);

        public void Dispose() { }

        private sealed class Logger : ILogger
        {
            private readonly string _category;
            private readonly LogLevel _minimum;

            public Logger(string category, LogLevel minimum)
            {
                _category = category;
                _minimum = minimum;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= _minimum && logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                    return;
                var level = logLevel switch
                {
                    LogLevel.Trace => "TRACE",
                    LogLevel.Debug => "DEBUG",
                    LogLevel.Information => "INFO",
                    LogLevel.Warning => "WARN",
                    LogLevel.Error => "ERROR",
                    _ => "CRIT",
                };
                Infrastructure.Log.Write(level, $"{_category}: {formatter(state, exception)}", exception);
            }
        }
    }
}
