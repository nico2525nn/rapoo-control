namespace RapooControl.Localization;

/// <summary>The languages the UI can be shown in. The persisted form is the two-letter code.</summary>
public enum AppLanguage
{
    English,
    Japanese,
}

public static class AppLanguageExtensions
{
    public static string Code(this AppLanguage language) => language == AppLanguage.Japanese ? "ja" : "en";

    public static string CultureName(this AppLanguage language) => language == AppLanguage.Japanese ? "ja-JP" : "en-US";

    public static bool TryParse(string? value, out AppLanguage language)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is "ja" or "jp" || normalized.StartsWith("ja-", StringComparison.Ordinal))
        {
            language = AppLanguage.Japanese;
            return true;
        }
        if (normalized == "en" || normalized.StartsWith("en-", StringComparison.Ordinal))
        {
            language = AppLanguage.English;
            return true;
        }
        language = AppLanguage.English;
        return false;
    }
}

/// <summary>
/// The string catalogs. A key missing from either language is a programming
/// error, not a fallback: lookups throw, and the tests assert both catalogs
/// cover every <see cref="StringKey"/> with matching placeholders.
/// </summary>
internal static partial class StringCatalog
{
    internal static IReadOnlyDictionary<StringKey, string> For(AppLanguage language) =>
        language == AppLanguage.Japanese ? Ja : En;

    internal static string Get(AppLanguage language, StringKey key)
    {
        if (key == StringKey.None || !For(language).TryGetValue(key, out var text))
        {
            throw new InvalidOperationException($"Missing {language.Code()} string for {key}.");
        }
        return text;
    }
}

/// <summary>
/// A user-visible message captured as a key plus arguments, so it can be
/// rendered again in another language after a switch. Arguments may
/// themselves be <see cref="LocalizedText"/> values.
/// </summary>
public readonly record struct LocalizedText(StringKey Key, object?[] Arguments, string? Detail = null)
{
    public LocalizedText(StringKey key, params object?[] arguments)
        : this(key, arguments, null)
    {
    }
}

/// <summary>An exception whose user-visible text is a catalog key, never a baked-in sentence.</summary>
public sealed class LocalizedException(StringKey key, Exception? innerException = null, params object?[] arguments)
    : Exception($"Localized error: {key}", innerException)
{
    public StringKey Key { get; } = key;

    public object?[] Arguments { get; } = arguments;
}
