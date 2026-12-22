#if WINDOWS
using Microsoft.Win32;
#endif

namespace RapooControl.Services;

/// <summary>
/// Start at sign-in. The operating-system entry is the only source of truth: the Windows Run key, or
/// the user's XDG autostart file on Linux.
/// </summary>
public static class AutoStartService
{
    public static bool SupportsTray => OperatingSystem.IsWindows();

    public static bool SupportsStartHidden => OperatingSystem.IsWindows();

#if WINDOWS
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "RapooControlUno";

    private static string? Command
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) as string;
        }
    }

    /// <summary>Enabled only while the entry still points at an existing executable.</summary>
    public static bool IsEnabled() => Command is ['"', .. var rest] && rest.IndexOf('"') is > 0 and var end && File.Exists(rest[..end]);

    public static bool IsStartHidden() => Command?.EndsWith(" --hidden", StringComparison.Ordinal) == true;

    public static bool SetEnabled(bool enabled, bool startHidden)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        var command = $"\"{Environment.ProcessPath}\" --app=uno" + (startHidden ? " --hidden" : string.Empty);
        key.SetValue(ValueName, command);
        return Command == command;
    }
#elif LINUX
    private static string EntryPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg && Path.IsPathRooted(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", "rapoo-control.desktop");

    public static bool IsEnabled() => File.Exists(EntryPath);

    public static bool IsStartHidden() => false;

    /// <summary>
    /// The slim bundle needs DOTNET_ROOT when the runtime is not in /usr/share/dotnet, so the value that
    /// launched the app is written into the entry.
    /// </summary>
    public static bool SetEnabled(bool enabled, bool startHidden)
    {
        if (!enabled)
        {
            if (File.Exists(EntryPath)) // Delete throws when even the folder is missing
            {
                File.Delete(EntryPath);
            }
            return true;
        }
        if (Environment.ProcessPath is not { } executable || executable.Contains('%'))
        {
            return false; // GLib cannot launch a path that contains a field code.
        }
        var command = $"{QuoteDesktopExec(executable)} --app=uno";
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root && Path.IsPathRooted(root))
        {
            command = $"env DOTNET_ROOT={QuoteDesktopExec(root)} {command}";
        }
        AtomicFile.WriteAllText(EntryPath, $"[Desktop Entry]\nType=Application\nName=Rapoo Control\nExec={command}\nTerminal=false\n");
        return true;
    }
#else
    public static bool IsEnabled() => false;

    public static bool IsStartHidden() => false;

    public static bool SetEnabled(bool enabled, bool startHidden) => !enabled;
#endif

    /// <summary>
    /// Escapes a path for a desktop-entry Exec value: first for the Exec command line, then for the
    /// desktop-entry string parser. Both layers are needed.
    /// </summary>
    internal static string QuoteDesktopExec(string executable)
    {
        var commandLine = "\"" + executable
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal)
            .Replace("$", "\\$", StringComparison.Ordinal)
            .Replace("%", "%%", StringComparison.Ordinal) + "\"";
        return commandLine
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
    }
}
