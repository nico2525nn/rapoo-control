using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using RapooControl.Localization;

namespace RapooControl.Services;

/// <summary>
/// Keyed XAML text: <c>loc:Localize.TextKey="Overview"</c> instead of a literal.
/// The element is registered (weakly) and re-rendered on every language
/// switch, including pages kept in the navigation cache. Attaching a key to
/// an element that cannot show it throws at load instead of leaking silently.
/// </summary>
public static class Localize
{
    private enum Target
    {
        Text,
        Content,
        Header,
        Description,
        Placeholder,
        AutomationName,
        ToolTip,
        OnContent,
        OffContent,
    }

    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<Target, StringKey>> Bindings = new();
    private static readonly List<WeakReference<DependencyObject>> Elements = [];

    static Localize() =>
        LocalizationService.Instance.LanguageChanged += (_, _) => RefreshAll();

    public static readonly DependencyProperty TextKeyProperty = Register("TextKey", Target.Text);
    public static readonly DependencyProperty ContentKeyProperty = Register("ContentKey", Target.Content);
    public static readonly DependencyProperty HeaderKeyProperty = Register("HeaderKey", Target.Header);
    public static readonly DependencyProperty DescriptionKeyProperty = Register("DescriptionKey", Target.Description);
    public static readonly DependencyProperty PlaceholderKeyProperty = Register("PlaceholderKey", Target.Placeholder);
    public static readonly DependencyProperty AutomationNameKeyProperty = Register("AutomationNameKey", Target.AutomationName);
    public static readonly DependencyProperty ToolTipKeyProperty = Register("ToolTipKey", Target.ToolTip);
    public static readonly DependencyProperty OnContentKeyProperty = Register("OnContentKey", Target.OnContent);
    public static readonly DependencyProperty OffContentKeyProperty = Register("OffContentKey", Target.OffContent);

    private static DependencyProperty Register(string name, Target target) =>
        DependencyProperty.RegisterAttached(
            name,
            typeof(StringKey),
            typeof(Localize),
            new PropertyMetadata(StringKey.None, (d, e) => OnKeyChanged(d, target, (StringKey)e.NewValue)));

    public static StringKey GetTextKey(DependencyObject element) => Get(element, TextKeyProperty);
    public static void SetTextKey(DependencyObject element, StringKey value) => element.SetValue(TextKeyProperty, value);
    public static StringKey GetContentKey(DependencyObject element) => Get(element, ContentKeyProperty);
    public static void SetContentKey(DependencyObject element, StringKey value) => element.SetValue(ContentKeyProperty, value);
    public static StringKey GetHeaderKey(DependencyObject element) => Get(element, HeaderKeyProperty);
    public static void SetHeaderKey(DependencyObject element, StringKey value) => element.SetValue(HeaderKeyProperty, value);
    public static StringKey GetDescriptionKey(DependencyObject element) => Get(element, DescriptionKeyProperty);
    public static void SetDescriptionKey(DependencyObject element, StringKey value) => element.SetValue(DescriptionKeyProperty, value);
    public static StringKey GetPlaceholderKey(DependencyObject element) => Get(element, PlaceholderKeyProperty);
    public static void SetPlaceholderKey(DependencyObject element, StringKey value) => element.SetValue(PlaceholderKeyProperty, value);
    public static StringKey GetAutomationNameKey(DependencyObject element) => Get(element, AutomationNameKeyProperty);
    public static void SetAutomationNameKey(DependencyObject element, StringKey value) => element.SetValue(AutomationNameKeyProperty, value);
    public static StringKey GetToolTipKey(DependencyObject element) => Get(element, ToolTipKeyProperty);
    public static void SetToolTipKey(DependencyObject element, StringKey value) => element.SetValue(ToolTipKeyProperty, value);
    public static StringKey GetOnContentKey(DependencyObject element) => Get(element, OnContentKeyProperty);
    public static void SetOnContentKey(DependencyObject element, StringKey value) => element.SetValue(OnContentKeyProperty, value);
    public static StringKey GetOffContentKey(DependencyObject element) => Get(element, OffContentKeyProperty);
    public static void SetOffContentKey(DependencyObject element, StringKey value) => element.SetValue(OffContentKeyProperty, value);

    private static StringKey Get(DependencyObject element, DependencyProperty property) =>
        (StringKey)element.GetValue(property);

    private static void OnKeyChanged(DependencyObject element, Target target, StringKey key)
    {
        var bindings = Bindings.GetValue(element, _ => new Dictionary<Target, StringKey>());
        if (key == StringKey.None)
        {
            bindings.Remove(target);
        }
        else
        {
            if (bindings.Count == 0)
            {
                Register(element);
            }
            bindings[target] = key;
        }
        Apply(element, target, key);
    }

    private static void Register(DependencyObject element)
    {
        if (Elements.Count > 512)
        {
            Elements.RemoveAll(reference => !reference.TryGetTarget(out _));
        }
        Elements.Add(new WeakReference<DependencyObject>(element));
    }

    private static void RefreshAll()
    {
        for (var i = Elements.Count - 1; i >= 0; i--)
        {
            if (!Elements[i].TryGetTarget(out var element))
            {
                Elements.RemoveAt(i);
                continue;
            }
            if (!Bindings.TryGetValue(element, out var bindings))
            {
                continue;
            }
            foreach (var (target, key) in bindings)
            {
                Apply(element, target, key);
            }
        }
    }

    private static void Apply(DependencyObject element, Target target, StringKey key)
    {
        var loc = LocalizationService.Instance;
#if WINDOWS
        if (element is FrameworkElement framework)
        {
            framework.Language = loc.Language.CultureName();
        }
#endif
        var text = key == StringKey.None ? string.Empty : loc.Get(key);
        var applied = target switch
        {
            Target.Text => ApplyText(element, text),
            Target.Content => ApplyContent(element, text),
            Target.Header => ApplyHeader(element, text),
            Target.Description => ApplyDescription(element, text),
            Target.Placeholder => ApplyPlaceholder(element, text),
            Target.AutomationName => ApplyAutomationName(element, text),
            Target.ToolTip => ApplyToolTip(element, key, text),
            Target.OnContent => ApplyOnContent(element, text),
            Target.OffContent => ApplyOffContent(element, text),
            _ => false,
        };
        if (!applied)
        {
            throw new InvalidOperationException(
                $"Localize.{target}Key cannot be applied to {element.GetType().Name}.");
        }
    }

    private static bool ApplyText(DependencyObject element, string text)
    {
        if (element is not TextBlock textBlock) { return false; }
        textBlock.Text = text;
        return true;
    }

    private static bool ApplyContent(DependencyObject element, string text)
    {
        if (element is not ContentControl content) { return false; }
        content.Content = text;
        return true;
    }

    private static bool ApplyHeader(DependencyObject element, string text)
    {
        switch (element)
        {
            case Controls.SettingsCard card: card.Header = text; return true;
            case TextBox textBox: textBox.Header = text; return true;
            case ComboBox comboBox: comboBox.Header = text; return true;
            case ToggleSwitch toggle: toggle.Header = text; return true;
            case NumberBox numberBox: numberBox.Header = text; return true;
            default: return false;
        }
    }

    private static bool ApplyDescription(DependencyObject element, string text)
    {
        if (element is not Controls.SettingsCard card) { return false; }
        card.Description = text;
        return true;
    }

    private static bool ApplyPlaceholder(DependencyObject element, string text)
    {
        switch (element)
        {
            case TextBox textBox: textBox.PlaceholderText = text; return true;
            case ComboBox comboBox: comboBox.PlaceholderText = text; return true;
            default: return false;
        }
    }

    private static bool ApplyAutomationName(DependencyObject element, string text)
    {
        AutomationProperties.SetName(element, text);
        return true;
    }

    private static bool ApplyToolTip(DependencyObject element, StringKey key, string text)
    {
        ToolTipService.SetToolTip(element, key == StringKey.None ? null : text);
        return true;
    }

    private static bool ApplyOnContent(DependencyObject element, string text)
    {
        if (element is not ToggleSwitch toggle) { return false; }
        toggle.OnContent = text;
        return true;
    }

    private static bool ApplyOffContent(DependencyObject element, string text)
    {
        if (element is not ToggleSwitch toggle) { return false; }
        toggle.OffContent = text;
        return true;
    }
}
