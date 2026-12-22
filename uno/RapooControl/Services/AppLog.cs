using System.Diagnostics;

namespace RapooControl.Services;

/// <summary>
/// Failures the app survives still leave a trace: Debug output plus a capped <c>app.log</c> next to the
/// window preferences (rotated to <c>app.log.1</c> past 256 KB). Writing the log never throws.
/// </summary>
internal static class AppLog
{
    private const long MaxBytes = 256 * 1024;
    private static readonly Lock Gate = new();

    internal static string FilePath => Path.Combine(AppPaths.DataDirectory, "app.log");

    /// <summary>An expected, recoverable failure: type and message are enough.</summary>
    public static void Warn(string context, Exception ex) => Write($"WARN  {context}: {ex.GetType().Name}: {ex.Message}");

    /// <summary>A failure nothing anticipated; keeps the stack trace.</summary>
    public static void Error(string context, Exception ex) => Write($"ERROR {context}: {ex}");

    private static void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
        Debug.Write(line);
        lock (Gate)
        {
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
