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

    public bool AutoStart => !_smoke && AutoStartService.IsEnabled();

    /// <summary>Raised after a preference was changed or reloaded.</summary>
    public event EventHandler? Changed;

    public void Load()
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(_path));
            CloseToTray = root?["closeToTray"]?.GetValue<bool>() == true;
            StartHidden = root?["startHidden"]?.GetValue<bool>() == true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // First run: keep the defaults.
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            AppLog.Warn($"read {_path}; using defaults", ex);
        }
        StartHidden = AutoStart ? AutoStartService.IsStartHidden() : StartHidden;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>In-memory defaults for the release smoke check; never saved.</summary>
    internal void UseSmokeDefaults() => (_smoke, CloseToTray, StartHidden) = (true, false, false);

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

    /// <summary>Applies a change and saves; on any failure the file and the OS entry are read back.</summary>
    private bool Update(Func<bool> change)
    {
        bool saved;
        try
        {
            saved = change();
            if (saved)
            {
                File.WriteAllText(_path + ".tmp", new JsonObject { ["closeToTray"] = CloseToTray, ["startHidden"] = StartHidden }.ToJsonString());
                File.Move(_path + ".tmp", _path, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn($"save {_path}", ex);
            saved = false;
        }
        if (!saved)
        {
            Load();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return saved;
    }
}
