using System.Text.Json;
using System.Text.Json.Nodes;

namespace RapooControl.Services;

/// <summary>Window and tray preferences. Auto-start is always read back from the operating system.</summary>
public sealed class DesktopPreferences(string directory)
{
    private readonly string _path = Path.Combine(directory, "uno-prefs.json");
    private bool _smoke;

    public static DesktopPreferences Current { get; } = new(AppPaths.DataDirectory);

    public bool CloseToTray { get; private set; }

    public bool StartHidden { get; private set; }

    public bool AutoStart { get; private set; }

    /// <summary>Raised after a preference was changed or reloaded.</summary>
    public event EventHandler? Changed;

    public void Load()
    {
        if (!_smoke)
        {
            Read();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>In-memory defaults for the release smoke check; neither the file nor the OS entry is touched.</summary>
    internal void UseSmokeDefaults() => (_smoke, CloseToTray, StartHidden, AutoStart) = (true, false, false, false);

    public bool SetCloseToTray(bool enabled) => Update(() =>
    {
        CloseToTray = enabled;
        return true;
    });

    public bool SetAutoStart(bool enabled) => Update(() => AutoStartService.SetEnabled(enabled, StartHidden));

    public bool SetStartHidden(bool enabled) => AutoStartService.SupportsStartHidden && Update(() =>
    {
        if (AutoStart && !AutoStartService.SetEnabled(true, enabled))
        {
            return false;
        }
        StartHidden = enabled;
        return true;
    });

    /// <summary>Applies a change, saves, and reads everything back, so a failed change never lingers in memory.</summary>
    private bool Update(Func<bool> change)
    {
        if (_smoke)
        {
            return false;
        }
        bool saved;
        try
        {
            saved = change();
            if (saved)
            {
                AtomicFile.WriteAllText(_path, new JsonObject { ["closeToTray"] = CloseToTray, ["startHidden"] = StartHidden }.ToJsonString());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn($"save {_path}", ex);
            saved = false;
        }
        Load();
        return saved;
    }

    private void Read()
    {
        var (closeToTray, startHidden) = (false, false);
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(_path));
            closeToTray = root?["closeToTray"]?.GetValue<bool>() == true;
            startHidden = root?["startHidden"]?.GetValue<bool>() == true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // First run: keep the defaults.
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            AppLog.Warn($"read {_path}; using defaults", ex);
        }
        var autoStart = false;
        try
        {
            autoStart = AutoStartService.IsEnabled();
            startHidden = autoStart ? AutoStartService.IsStartHidden() : startHidden;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn("read the sign-in entry", ex);
        }
        (CloseToTray, StartHidden, AutoStart) = (closeToTray, startHidden, autoStart);
    }
}
