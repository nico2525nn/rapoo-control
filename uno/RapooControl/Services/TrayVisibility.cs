#if WINDOWS
using Microsoft.Win32;

namespace RapooControl.Services;

/// <summary>
/// Windows 11 hides newly registered notification icons by default. Promote the
/// current executable so the battery indicator is visible in the taskbar.
/// </summary>
public static class TrayVisibility
{
    private const string SettingsKey = @"Control Panel\NotifyIconSettings";

    /// <summary>Best effort: a failure is logged and the icon stays available in the overflow.</summary>
    public static void Promote(string executablePath)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(SettingsKey);
            foreach (var name in root?.GetSubKeyNames() ?? [])
            {
                PromoteEntry($@"{SettingsKey}\{name}", executablePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn("promote tray icon", ex);
        }
    }

    /// <summary>The key lists every app that ever had an icon; only our own entry is opened for writing.</summary>
    private static void PromoteEntry(string key, string executablePath)
    {
        using var entry = Registry.CurrentUser.OpenSubKey(key);
        // Only set the default while Windows has no preference: 0 means the user hid the icon.
        if (entry?.GetValue("ExecutablePath") is string path &&
            string.Equals(path, executablePath, StringComparison.OrdinalIgnoreCase) &&
            entry.GetValue("IsPromoted") is null)
        {
            using var writable = Registry.CurrentUser.OpenSubKey(key, writable: true);
            writable?.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
        }
    }
}
#endif
