using System.Diagnostics;
using RapooControl.Device;
using RapooControl.Localization;

namespace RapooControl.Services;

/// <summary>
/// Failures the app survives still leave a trace: Debug output plus a capped <c>app.log</c> next to the
/// window preferences (rotated to <c>app.log.1</c> past 256 KB). The mouse is probed every five seconds, so an
/// identical message is written once per ten minutes with a count of the skipped ones. Writing never throws.
/// </summary>
internal static class AppLog
{
    private const long MaxBytes = 256 * 1024;
    private const int MaxRemembered = 64;
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromMinutes(10);
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, (long Written, int Skipped)> Recent = [];

    internal static string FilePath => Path.Combine(AppPaths.DataDirectory, "app.log");

    public static void Warn(string message) => Write($"WARN  {message}");

    /// <summary>An expected, recoverable failure: the type and message of each cause are enough.</summary>
    public static void Warn(string context, Exception ex)
    {
        var causes = new List<string>();
        for (var cause = ex; cause is not null; cause = cause.InnerException)
        {
            causes.Add($"{cause.GetType().Name}: {cause.Message}");
        }
        Warn($"{context}: {string.Join(" <- ", causes)}");
    }

    /// <summary>A failure nothing anticipated; keeps the stack trace.</summary>
    public static void Error(string context, Exception ex) => Write($"ERROR {context}: {ex}");

    /// <summary>For catch-all handlers: device and file failures are expected, anything else is a bug or an OS surprise.</summary>
    public static void Failure(string context, Exception ex)
    {
        if (ex is DeviceException or LocalizedException or IOException or UnauthorizedAccessException)
        {
            Warn(context, ex);
        }
        else
        {
            Error(context, ex);
        }
    }

    private static void Write(string message)
    {
        lock (Gate)
        {
            var known = Recent.TryGetValue(message, out var last);
            if (known && Stopwatch.GetElapsedTime(last.Written) < RepeatInterval)
            {
                Recent[message] = last with { Skipped = last.Skipped + 1 };
                return;
            }
            if (Recent.Count >= MaxRemembered)
            {
                Recent.Clear();
            }
            Recent[message] = (Stopwatch.GetTimestamp(), 0);

            var repeated = last.Skipped > 0 ? $" (and {last.Skipped} more since the last entry)" : string.Empty;
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{repeated}{Environment.NewLine}";
            Debug.Write(line);
            try
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                var path = FilePath;
                if (new FileInfo(path) is { Exists: true, Length: > MaxBytes })
                {
                    File.Move(path, path + ".1", overwrite: true);
                }
                File.AppendAllText(path, line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"app.log write failed: {ex.Message}");
            }
        }
    }
}
