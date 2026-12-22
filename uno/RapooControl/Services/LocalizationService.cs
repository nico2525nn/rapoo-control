using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RapooControl.Device;
using RapooControl.Localization;

namespace RapooControl.Services;

/// <summary>
/// Owns the UI language. Every user-visible string is addressed by a
/// <see cref="StringKey"/> and rendered from the per-language catalogs, so a
/// wording change can never silently fall back to another language: a missing
/// key throws here and fails the catalog tests.
///
/// The saved choice wins over RAPOO_LANG, which seeds fresh profiles, which
/// wins over the OS UI language. The choice is persisted in winui-prefs.json
/// (other keys in that file are preserved) and published as RAPOO_LANG.
/// </summary>
public sealed partial class LocalizationService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static LocalizationService Instance { get; } = new(
        Path.Combine(AppPaths.DataDirectory, "winui-prefs.json"));

#if WINDOWS
    // Unpackaged WinUI can resolve its automatic UI font to Meiryo UI, which
    // changes the Japanese metrics. Keep the WinUI text font and let DirectWrite
    // fall back to Yu Gothic UI for Japanese glyphs, matching the shipped app.
    private static readonly FontFamily WindowsUiFont = new("Segoe UI Variable Text, Yu Gothic UI");
#endif

    private readonly string _prefsPath;
    private bool _persist = true;

    internal LocalizationService(string prefsPath) => _prefsPath = prefsPath;

    public event EventHandler? LanguageChanged;

    public AppLanguage Language { get; private set; } = AppLanguage.English;

    public bool IsJapanese => Language == AppLanguage.Japanese;

    public CultureInfo Culture => CultureInfo.GetCultureInfo(Language.CultureName());

    /// <summary>
    /// Picks the initial language: saved choice, then RAPOO_LANG, then the OS.
    /// With <paramref name="persist"/> false (the release smoke check) the
    /// saved choice is ignored and later switches stay in memory, so the
    /// check is deterministic and never touches the user's saved choice.
    /// </summary>
    public void Initialize(bool persist = true) => Initialize(
        persist,
        AppLanguageExtensions.TryParse(Environment.GetEnvironmentVariable("RAPOO_LANG"), out var environment)
            ? environment
            : null,
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja"
            ? AppLanguage.Japanese
            : AppLanguage.English);

    internal void Initialize(bool persist, AppLanguage? environment, AppLanguage system)
    {
        _persist = persist;
        var language = environment ?? system;
        if (persist && TryReadSavedLanguage(out var saved))
        {
            language = saved;
        }
        ApplyLanguage(language);
    }

    /// <summary>
    /// Persists first, then switches: if the choice cannot be saved the UI
    /// stays in the old language instead of silently reverting on restart.
    /// Returns false when saving failed.
    /// </summary>
    public bool SetLanguage(AppLanguage language)
    {
        if (_persist && !TrySaveLanguage(language))
        {
            return false;
        }
        if (language != Language)
        {
            ApplyLanguage(language);
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
        return true;
    }

    private void ApplyLanguage(AppLanguage language)
    {
        Language = language;
        Environment.SetEnvironmentVariable("RAPOO_LANG", language.Code());
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
    }

    private bool TryReadSavedLanguage(out AppLanguage language)
    {
        language = AppLanguage.English;
        try
        {
            if (!File.Exists(_prefsPath))
            {
                return false;
            }
            using var document = JsonDocument.Parse(File.ReadAllText(_prefsPath));
            return document.RootElement.TryGetProperty("language", out var value) &&
                   value.ValueKind == JsonValueKind.String &&
                   AppLanguageExtensions.TryParse(value.GetString(), out language);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warn($"read {_prefsPath}; using the system language", ex);
            return false;
        }
    }

    private bool TrySaveLanguage(AppLanguage language)
    {
        try
        {
            var directory = Path.GetDirectoryName(_prefsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            var root = new JsonObject();
            try
            {
                if (File.Exists(_prefsPath) && JsonNode.Parse(File.ReadAllText(_prefsPath)) is JsonObject existing)
                {
                    root = existing;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                AppLog.Warn($"read {_prefsPath}; replacing it", ex); // a malformed file is replaced with a valid one below
            }
            root["language"] = language.Code();
            var temporary = _prefsPath + ".tmp";
            File.WriteAllText(temporary, root.ToJsonString(JsonOptions));
            File.Move(temporary, _prefsPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn($"save {_prefsPath}", ex);
            return false;
        }
    }

    /// <summary>The catalog text for <paramref name="key"/> in the current language.</summary>
    public string Get(StringKey key) => Format(key);

    /// <summary>
    /// Formats a catalog string. The argument count must match the catalog
    /// placeholders exactly; a mismatch is a programming error and throws
    /// instead of rendering a half-substituted sentence.
    /// </summary>
    public string Format(StringKey key, params object?[] arguments)
    {
        var template = StringCatalog.Get(Language, key);
        var expected = PlaceholderCount(template);
        if (arguments.Length != expected)
        {
            throw new ArgumentException(
                $"{key} expects {expected} argument(s) but got {arguments.Length}.", nameof(arguments));
        }
        if (expected == 0)
        {
            return template;
        }
        var resolved = arguments
            .Select(argument => argument is LocalizedText text ? Render(text) : argument)
            .ToArray();
        return string.Format(Culture, template, resolved);
    }

    public string Render(LocalizedText text)
    {
        var rendered = Format(text.Key, text.Arguments);
        return string.IsNullOrEmpty(text.Detail) ? rendered : $"{rendered} ({text.Detail})";
    }

    /// <summary>
    /// Converts an exception to a renderable message. Device and localized
    /// exceptions keep their key; anything else becomes a generic message so
    /// an OS or framework sentence can never leak into the UI untranslated.
    /// </summary>
    public LocalizedText ToLocalizedText(Exception exception) => exception switch
    {
        DeviceException device => new LocalizedText(
            DeviceErrorKey(device.Error, OperatingSystem.IsLinux()), [], device.Detail),
        LocalizedException localized => new LocalizedText(localized.Key, localized.Arguments),
        _ => new LocalizedText(StringKey.GenericError),
    };

    public string ErrorText(Exception exception) => Render(ToLocalizedText(exception));

    internal static StringKey DeviceErrorKey(DeviceError error, bool isLinux) => error switch
    {
        DeviceError.NotFound => StringKey.ErrorNotFound,
        DeviceError.Asleep => StringKey.ErrorAsleep,
        DeviceError.Busy => StringKey.ErrorBusy,
        DeviceError.Permission => isLinux ? StringKey.ErrorPermissionLinux : StringKey.ErrorPermission,
        DeviceError.Ambiguous => StringKey.ErrorAmbiguous,
        DeviceError.DeviceChanged => StringKey.ErrorDeviceChanged,
        DeviceError.ResultUnknown => StringKey.ErrorResultUnknown,
        DeviceError.Partial => StringKey.ErrorPartial,
        DeviceError.Locked => StringKey.ErrorLocked,
        DeviceError.Updating => StringKey.ErrorUpdating,
        DeviceError.MissingLeftClick => StringKey.ErrorMissingLeftClick,
        DeviceError.VerifyFailed => StringKey.ErrorVerifyFailed,
        DeviceError.Invalid => StringKey.ErrorInvalid,
        DeviceError.Io => StringKey.ErrorIo,
        DeviceError.Unsupported => StringKey.ErrorUnsupported,
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, null),
    };

    public string DeviceErrorText(DeviceError error) =>
        Get(DeviceErrorKey(error, OperatingSystem.IsLinux()));

    public string ButtonName(ButtonSlot slot) => Get(slot.NameKey);

    public string ActionLabel(ButtonAction action) => action.Type switch
    {
        "keyboard" => action.Modifiers == KeyModifiers.None && action.Key == 0
            ? Get(StringKey.NoKey)
            : Protocol.KeyCombo(action.Modifiers, action.Key),
        "unknown" when action.B0 == 0x05 => Format(StringKey.OnboardMacro, action.B2 + 1),
        "unknown" => Format(
            StringKey.CustomAction,
            $"{action.B0:X2}", $"{action.B1:X2}", $"{action.B2:X2}", $"{action.B3:X2}"),
        _ => Get(action.Fixed!.LabelKey),
    };

    [GeneratedRegex(@"\{(\d+)(?:,[^}:]+)?(?::[^}]+)?\}")]
    private static partial Regex PlaceholderPattern();

    private static int PlaceholderCount(string template)
    {
        var count = 0;
        foreach (Match match in PlaceholderPattern().Matches(template))
        {
            count = Math.Max(count, int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) + 1);
        }
        return count;
    }

    /// <summary>
    /// Sets the page language (font fallback) and, on Windows, the UI font for
    /// a realized tree. Text itself comes from <see cref="Localize"/> keys and
    /// view-model properties; this only handles typography.
    /// </summary>
    public void ApplyTypography(DependencyObject? root) =>
        ApplyTypography(root, new HashSet<DependencyObject>());

    private void ApplyTypography(DependencyObject? root, HashSet<DependencyObject> visited)
    {
        if (root is null || !visited.Add(root))
        {
            return;
        }
#if WINDOWS
        if (root is FrameworkElement element)
        {
            element.Language = Language.CultureName();
        }
        switch (root)
        {
            case TextBlock text when text.FontFamily.Source is "XamlAutoFontFamily" or "Meiryo UI":
                text.FontFamily = WindowsUiFont;
                break;
            case Control control when control.FontFamily.Source is "XamlAutoFontFamily" or "Meiryo UI":
                control.FontFamily = WindowsUiFont;
                break;
        }
#endif
        if (root is ContentControl { Content: DependencyObject content })
        {
            ApplyTypography(content, visited);
        }
        if (root is ItemsControl items)
        {
            foreach (var item in items.Items.OfType<DependencyObject>())
            {
                ApplyTypography(item, visited);
            }
        }
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            ApplyTypography(VisualTreeHelper.GetChild(root, i), visited);
        }
    }
}
