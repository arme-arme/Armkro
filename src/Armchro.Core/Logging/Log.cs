using System.Text;

namespace Armchro.Core.Logging;

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error,
}

/// <summary>
/// Minimal, dependency-free file logger. One file per day, 14 days retention.
/// Never log full browsing URLs here: logs are for diagnosing the browser, not for recording activity.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _directory;

    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    public static string? Directory => _directory;

    public static void Initialize(string directory)
    {
        System.IO.Directory.CreateDirectory(directory);
        _directory = directory;
        try
        {
            foreach (var file in new DirectoryInfo(directory).GetFiles("armchro-*.log"))
            {
                if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-14))
                {
                    file.Delete();
                }
            }
        }
        catch
        {
            // Retention cleanup is best effort.
        }
    }

    public static void Debug(string message) => Write(LogLevel.Debug, message, null);

    public static void Info(string message) => Write(LogLevel.Info, message, null);

    public static void Warn(string message, Exception? ex = null) => Write(LogLevel.Warning, message, ex);

    public static void Error(string message, Exception? ex = null) => Write(LogLevel.Error, message, ex);

    private static void Write(LogLevel level, string message, Exception? ex)
    {
        if (level < MinimumLevel)
        {
            return;
        }

        var sb = new StringBuilder(128);
        sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
          .Append(" [").Append(level.ToString().ToUpperInvariant()).Append("] [T")
          .Append(Environment.CurrentManagedThreadId).Append("] ")
          .Append(message);
        if (ex != null)
        {
            sb.AppendLine().Append(ex);
        }

        sb.AppendLine();
        var line = sb.ToString();
        System.Diagnostics.Debug.Write(line);

        if (_directory is null)
        {
            return;
        }

        lock (Gate)
        {
            try
            {
                File.AppendAllText(Path.Combine(_directory, $"armchro-{DateTime.Now:yyyyMMdd}.log"), line);
            }
            catch
            {
                // Logging must never crash the browser.
            }
        }
    }
}
