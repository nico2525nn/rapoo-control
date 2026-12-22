using System.Text.Json;
using System.Text.RegularExpressions;
using RapooControl.Device;
using RapooControl.Localization;
using RapooControl.Services;
using RapooControl.Views;

namespace RapooControl.Tests;

/// <summary>
/// Guards the keyed localization: both catalogs cover every key with matching
/// placeholders, no user-visible literal bypasses the catalogs, and language
/// choice persistence / re-rendering behave.
/// </summary>
[TestFixture]
public sealed partial class LocalizationTests
{
    private static readonly Regex Japanese = JapanesePattern();
    private static readonly Regex Placeholder = PlaceholderPattern();

    [GeneratedRegex(@"[\u3040-\u30ff\u4e00-\u9faf]")]
    private static partial Regex JapanesePattern();

    [GeneratedRegex(@"\{(\d+)(?:,[^}:]+)?(?::[^}]+)?\}")]
    private static partial Regex PlaceholderPattern();

    private static IEnumerable<StringKey> Keys =>
        Enum.GetValues<StringKey>().Where(key => key != StringKey.None);

    private static HashSet<int> Placeholders(string template) =>
        Placeholder.Matches(template)
            .Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .ToHashSet();

    [Test]
    public void Catalogs_CoverEveryKeyWithMatchingPlaceholders()
    {
        Assert.Multiple(() =>
        {
            foreach (var key in Keys)
            {
                Assert.That(StringCatalog.En.ContainsKey(key), Is.True, $"en missing {key}");
                Assert.That(StringCatalog.Ja.ContainsKey(key), Is.True, $"ja missing {key}");
                Assert.That(StringCatalog.En[key], Is.Not.Empty, $"en empty {key}");
                Assert.That(StringCatalog.Ja[key], Is.Not.Empty, $"ja empty {key}");
                Assert.That(Placeholders(StringCatalog.Ja[key]), Is.EquivalentTo(Placeholders(StringCatalog.En[key])),
                    $"placeholder mismatch {key}");
                Assert.That(Japanese.IsMatch(StringCatalog.En[key]), Is.False, $"en contains Japanese: {key}");
            }
            Assert.That(StringCatalog.En.Keys, Is.EquivalentTo(Keys), "en has extra keys");
            Assert.That(StringCatalog.Ja.Keys, Is.EquivalentTo(Keys), "ja has extra keys");
        });
    }

    [Test]
    public void EveryKey_FormatsInBothLanguages()
    {
        foreach (var language in new[] { AppLanguage.English, AppLanguage.Japanese })
        {
            var loc = NewService(language);
            foreach (var key in Keys)
            {
                var count = Placeholders(StringCatalog.For(language)[key]).DefaultIfEmpty(-1).Max() + 1;
                var rendered = loc.Format(key, Enumerable.Repeat<object?>(1, count).ToArray());
                Assert.That(rendered, Is.Not.Empty, $"{language} {key}");
                if (language == AppLanguage.English)
                {
                    Assert.That(Japanese.IsMatch(rendered), Is.False, $"en rendered Japanese: {key}");
                }
            }
        }
    }

    [Test]
    public void Format_RejectsWrongArgumentCountAndMissingKey()
    {
        var loc = NewService(AppLanguage.English);
        Assert.Multiple(() =>
        {
            Assert.That(() => loc.Format(StringKey.StageLabel), Throws.ArgumentException);
            Assert.That(() => loc.Format(StringKey.Overview, 1), Throws.ArgumentException);
            Assert.That(() => loc.Get(StringKey.None), Throws.InvalidOperationException);
        });
    }

    [Test]
    public void Source_HasNoUnkeyedUserVisibleText()
    {
        var root = Path.Combine(RepoRoot(), "uno", "RapooControl");
        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal) ||
                           path.EndsWith(".xaml", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                           !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToArray();
        var japaneseCatalog = Path.Combine(root, "Localization", "Strings.Ja.cs");
        var allowedLiterals = new HashSet<string> { "Rapoo Control", "English", "日本語", "—" };
        var literalAttribute = new Regex(
            """(?<=\s)(?:Text|Content|Header|Description|PlaceholderText|OnContent|OffContent|AutomationProperties\.Name|ToolTipService\.ToolTip)="([^"{][^"]*)" """.Trim());
        var referenced = new HashSet<StringKey>();

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var relative = Path.GetRelativePath(root, file);
            if (file != japaneseCatalog)
            {
                foreach (var line in text.Split('\n'))
                {
                    if (Japanese.IsMatch(line) && !line.Contains("Content=\"日本語\""))
                    {
                        Assert.Fail($"Japanese literal outside the ja catalog: {relative}: {line.Trim()}");
                    }
                }
            }
            Assert.That(text, Does.Not.Contain("loc-skip"), relative);
            Assert.That(text, Does.Not.Contain("ApplyDialog"), relative);
            Assert.That(text, Does.Not.Contain("LabelJa"), relative);
            Assert.That(text, Does.Not.Contain("NameJa"), relative);
            Assert.That(text, Does.Not.Contain("NameEn"), relative);
            if (file.EndsWith(".xaml", StringComparison.Ordinal))
            {
                foreach (Match match in literalAttribute.Matches(text))
                {
                    Assert.That(allowedLiterals.Contains(match.Groups[1].Value), Is.True,
                        $"Unkeyed XAML literal in {relative}: {match.Value}");
                }
            }
            if (relative.StartsWith($"Localization{Path.DirectorySeparatorChar}String", StringComparison.Ordinal))
            {
                continue;
            }
            foreach (var key in Keys)
            {
                if (text.Contains($"StringKey.{key}") ||
                    Regex.IsMatch(text, $@"Localize\.\w+Key=""{key}"""))
                {
                    referenced.Add(key);
                }
            }
        }
        Assert.That(referenced, Is.EquivalentTo(Keys), "catalog keys with no reference (dead strings)");
    }

    [Test]
    public void DeviceErrors_AllMapToCatalogKeys()
    {
        foreach (var error in Enum.GetValues<DeviceError>())
        {
            Assert.That(Keys.Contains(LocalizationService.DeviceErrorKey(error, isLinux: true)), Is.True, $"{error} linux");
            Assert.That(Keys.Contains(LocalizationService.DeviceErrorKey(error, isLinux: false)), Is.True, $"{error}");
        }
        Assert.That(LocalizationService.DeviceErrorKey(DeviceError.Permission, isLinux: true),
            Is.Not.EqualTo(LocalizationService.DeviceErrorKey(DeviceError.Permission, isLinux: false)));
        Assert.Multiple(() =>
        {
            foreach (var slot in Protocol.Buttons)
            {
                Assert.That(Keys.Contains(slot.NameKey), Is.True, $"slot {slot.Id}");
            }
            foreach (var action in Protocol.Actions)
            {
                Assert.That(Keys.Contains(action.LabelKey), Is.True, $"action {action.Type}");
            }
            Assert.That(Protocol.Buttons.Select(slot => slot.NameKey), Is.Unique);
            Assert.That(Protocol.Actions.Select(action => action.LabelKey), Is.Unique);
        });
    }

    [Test]
    public void ActionLabels_PreserveDetailInBothLanguages()
    {
        var english = NewService(AppLanguage.English);
        var japanese = NewService(AppLanguage.Japanese);
        Assert.Multiple(() =>
        {
            Assert.That(english.ActionLabel(new ButtonAction(0x05, 0x00, 0x02, 0x00)), Is.EqualTo("Onboard macro #3"));
            Assert.That(japanese.ActionLabel(new ButtonAction(0x05, 0x00, 0x02, 0x00)), Is.EqualTo("オンボードマクロ #3"));
            Assert.That(english.ActionLabel(new ButtonAction(0x06, 0x01, 0x02, 0x03)), Is.EqualTo("Custom (06 01 02 03)"));
            Assert.That(japanese.ActionLabel(new ButtonAction(0x06, 0x01, 0x02, 0x03)), Is.EqualTo("カスタム (06 01 02 03)"));
            Assert.That(english.ActionLabel(ButtonAction.Of("left_click")), Is.EqualTo("Mouse · Left Click"));
            Assert.That(japanese.ActionLabel(ButtonAction.Of("left_click")), Is.EqualTo("マウス · 左クリック"));
            Assert.That(english.ActionLabel(ButtonAction.Of("disabled")), Is.EqualTo("Disabled"));
            Assert.That(english.ActionLabel(new ButtonAction(0, 0, 0, 0)), Is.EqualTo("Disabled"), "an all-zero slot");
            Assert.That(english.ActionLabel(ButtonAction.Keyboard(KeyModifiers.None, 0)), Is.EqualTo("No key"));
            Assert.That(japanese.ActionLabel(ButtonAction.Keyboard(KeyModifiers.None, 0)), Is.EqualTo("キー入力なし"));
            Assert.That(english.ActionLabel(ButtonAction.Keyboard(KeyModifiers.Ctrl | KeyModifiers.Shift, 0x15)),
                Is.EqualTo("Ctrl + Shift + R"));
        });
    }

    [Test]
    public void ErrorText_NeverLeaksUntranslatedSentences()
    {
        var english = NewService(AppLanguage.English);
        Assert.Multiple(() =>
        {
            Assert.That(english.ErrorText(new InvalidOperationException("日本語の例外")),
                Is.EqualTo("Something went wrong. Try again."));
            Assert.That(english.ErrorText(new DeviceException(DeviceError.Io, "status 00")),
                Is.EqualTo("Device communication error (status 00)"));
            Assert.That(english.ErrorText(new LocalizedException(StringKey.SingleInstanceNotResponding)),
                Does.StartWith("Another Rapoo Control instance"));
        });
    }

    [Test]
    public void Feedback_RerendersOnLanguageSwitch()
    {
        var loc = NewService(AppLanguage.English);
        var feedback = new PageFeedback(loc);
        feedback.Show(StringKey.Applied);
        Assert.That(feedback.Message, Is.EqualTo("Applied."));
        loc.SetLanguage(AppLanguage.Japanese);
        Assert.That(feedback.Message, Is.EqualTo("適用しました。"));
        feedback.ShowError(new DeviceException(DeviceError.Busy));
        Assert.That(feedback.Message, Does.Contain("別のアプリ"));
        loc.SetLanguage(AppLanguage.English);
        Assert.That(feedback.Message, Does.Contain("Another program"));
        feedback.Clear();
        Assert.That(feedback.HasMessage, Is.False);
    }

    [Test]
    public void Persistence_SavedChoiceWinsAndSurvivesRestart()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "winui-prefs.json");
            File.WriteAllText(path, """{ "language": "ja", "other": 42 }""");
            var loc = new LocalizationService(path);
            loc.Initialize(persist: true, environment: AppLanguage.English, system: AppLanguage.English);
            Assert.That(loc.Language, Is.EqualTo(AppLanguage.Japanese), "saved wins over RAPOO_LANG");

            Assert.That(loc.SetLanguage(AppLanguage.English), Is.True);
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            Assert.That(document.RootElement.GetProperty("language").GetString(), Is.EqualTo("en"));
            Assert.That(document.RootElement.GetProperty("other").GetInt32(), Is.EqualTo(42),
                "other preference keys are preserved");

            var restarted = new LocalizationService(path);
            restarted.Initialize(persist: true, environment: AppLanguage.Japanese, system: AppLanguage.Japanese);
            Assert.That(restarted.Language, Is.EqualTo(AppLanguage.English));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void Persistence_EnvironmentSeedsFreshProfileThenSystem()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "winui-prefs.json");
            var seeded = new LocalizationService(path);
            seeded.Initialize(persist: true, environment: AppLanguage.Japanese, system: AppLanguage.English);
            Assert.That(seeded.Language, Is.EqualTo(AppLanguage.Japanese));

            var system = new LocalizationService(path);
            system.Initialize(persist: true, environment: null, system: AppLanguage.Japanese);
            Assert.That(system.Language, Is.EqualTo(AppLanguage.Japanese));

            File.WriteAllText(path, "[]");
            var array = new LocalizationService(path);
            array.Initialize(persist: true, environment: AppLanguage.English, system: AppLanguage.Japanese);
            Assert.That(array.Language, Is.EqualTo(AppLanguage.English), "valid JSON of the wrong shape falls back too");

            File.WriteAllText(path, "not json");
            var malformed = new LocalizationService(path);
            malformed.Initialize(persist: true, environment: AppLanguage.English, system: AppLanguage.Japanese);
            Assert.That(malformed.Language, Is.EqualTo(AppLanguage.English), "malformed prefs fall back");
            Assert.That(malformed.SetLanguage(AppLanguage.Japanese), Is.True, "malformed prefs are repaired");
            Assert.That(File.ReadAllText(path), Does.Contain("\"ja\""));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void Persistence_FailureKeepsOldLanguageAndSmokeDoesNotWrite()
    {
        var directory = NewTempDirectory();
        try
        {
            // A directory where the prefs file belongs makes the atomic move fail.
            var blocked = Path.Combine(directory, "blocked.json");
            Directory.CreateDirectory(blocked);
            var loc = new LocalizationService(blocked);
            loc.Initialize(persist: true, environment: AppLanguage.English, system: AppLanguage.English);
            Assert.That(loc.SetLanguage(AppLanguage.Japanese), Is.False);
            Assert.That(loc.Language, Is.EqualTo(AppLanguage.English), "no silent revert on restart");

            var smokePath = Path.Combine(directory, "smoke.json");
            File.WriteAllText(smokePath, """{ "language": "ja" }""");
            var smoke = new LocalizationService(smokePath);
            smoke.Initialize(persist: false, environment: AppLanguage.English, system: AppLanguage.Japanese);
            Assert.That(smoke.Language, Is.EqualTo(AppLanguage.English), "smoke ignores the saved choice");
            Assert.That(smoke.SetLanguage(AppLanguage.Japanese), Is.True);
            Assert.That(smoke.Language, Is.EqualTo(AppLanguage.Japanese));
            Assert.That(File.ReadAllText(smokePath), Does.Contain("\"ja\""));
            Assert.That(File.ReadAllText(smokePath), Does.Not.Contain("en"), "smoke check must not save the language");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static LocalizationService NewService(AppLanguage language)
    {
        var loc = new LocalizationService(Path.Combine(Path.GetTempPath(), $"rapoo-loc-{Guid.NewGuid():N}.json"));
        loc.Initialize(persist: false, environment: language, system: language);
        return loc;
    }

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"rapoo-loc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string RepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "uno", "RapooControl", "Localization", "StringKey.cs")))
                {
                    return directory.FullName;
                }
            }
        }
        Assert.Fail("Could not locate the repository root for the source scan.");
        return string.Empty;
    }
}
