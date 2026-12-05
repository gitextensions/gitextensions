using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using GitExtensions.Extensibility.Translations;
using GitUI.UserControls.Settings;

namespace GitUI.Compat;

// Existing XLF files use WinForms .Text keys. Partition the host fields once so Avalonia
// Content/Header/TextBlock text and attached tooltips are mapped here, while every other
// field uses the shared walker.
internal static class AvaloniaTranslationUtils
{
    private static readonly ConditionalWeakTable<TextBlock, TextBlockSource> TextBlockSources = new();

    internal static void RemoveTextBlockMnemonicMarkers(object host)
    {
        foreach ((_, object item) in TranslationUtils.GetObjFields(host, "$this"))
        {
            TextBlock? textBlock = item switch
            {
                TextBlock fieldTextBlock => fieldTextBlock,
                ContentControl { Content: TextBlock contentTextBlock } => contentTextBlock,
                _ => null,
            };
            if (textBlock is AccessText || textBlock?.Text is not string text)
            {
                continue;
            }

            RememberTextBlockSource(textBlock, text);
            if (item is Control control && !TranslationCompat.GetConvertMnemonics(control))
            {
                continue;
            }

            textBlock.Text = RemoveAvaloniaMnemonics(text);
        }
    }

    public static void AddTranslationItemsFromFields(string category, object host, ITranslation translation)
    {
        if (host.GetType().IsDefined(typeof(UntranslatedAttribute), inherit: true))
        {
            return;
        }

        List<(string Name, object Item)> sharedItems = [];
        foreach ((string name, object item) in TranslationUtils.GetObjFields(host, "$this"))
        {
            // Nested translated controls can intentionally publish their fields under an owning form's
            // category. Their root is not that form's $this entry and must not overwrite its title key.
            if (name == "$this" && item.GetType().Name != category)
            {
                continue;
            }

            if (name.StartsWith("_NO_TRANSLATE_", StringComparison.Ordinal))
            {
                continue;
            }

            if (name != "$this" && item is Window)
            {
                continue;
            }

            bool hostHasWinFormsText = name == "$this"
                && item is not Window
                && item.GetType().GetProperty("Text")?.PropertyType == typeof(string);
            string? text = null;
            bool convertMnemonics = false;
            bool isAvaloniaText = !hostHasWinFormsText
                && TryGetAvaloniaText(item, out text, out convertMnemonics);
            if (isAvaloniaText
                && item is Control controlWithText
                && !TranslationCompat.GetConvertMnemonics(controlWithText))
            {
                convertMnemonics = false;
            }

            bool hasText = isAvaloniaText
                && (item is not Control textControl || TranslationCompat.GetTranslateText(textControl));
            bool suppressSharedText = item is Control sharedTextControl
                && !TranslationCompat.GetTranslateText(sharedTextControl);
            string? toolTip = item is Control control
                && TranslationCompat.GetTranslateToolTip(control)
                ? GetToolTipText(control)
                : null;
            if (item is TextBox { PlaceholderText: string placeholderText }
                && TranslationCompat.GetTranslateWatermark((TextBox)item)
                && placeholderText.Any(char.IsLetter))
            {
                translation.AddTranslationItem(category, name, "Watermark", placeholderText);
            }

            if (!isAvaloniaText && toolTip is null && !suppressSharedText)
            {
                sharedItems.Add((name, item));
                continue;
            }

            if (hasText && text?.Any(char.IsLetter) is true)
            {
                string neutralText = convertMnemonics ? ToWinFormsMnemonics(text) : text;
                translation.AddTranslationItem(category, name, "Text", neutralText);
            }

            if (toolTip?.Any(char.IsLetter) is true)
            {
                translation.AddTranslationItem(category, name, GetToolTipPropertyName((Control)item), toolTip);
            }
        }

        TranslationUtils.AddTranslationItemsFromList(category, translation, sharedItems);
    }

    public static void TranslateItemsFromFields(string category, object host, ITranslation translation)
    {
        if (host.GetType().IsDefined(typeof(UntranslatedAttribute), inherit: true))
        {
            return;
        }

        TranslateItemsFromList(category, translation, TranslationUtils.GetObjFields(host, "$this"));
    }

    internal static void TranslateItemsFromList(string category, ITranslation translation, IEnumerable<(string Name, object Item)> items)
    {
        List<(string Name, object Item)> sharedItems = [];
        foreach ((string name, object item) in items)
        {
            // If a user control is being translated through its host control (e.g. FilterToolBar is hosted on FormBrowse,
            // and its translations are recorded under 'FormBrowse' node) then the host's "$this.Text" will be applied to
            // the user control's "Text" property as well.
            // Which is obviously incorrect, so skip any "$this" for types other than the host's type.
            if (name == "$this" && item.GetType().Name != category)
            {
                continue;
            }

            if (name.StartsWith("_NO_TRANSLATE_", StringComparison.Ordinal))
            {
                continue;
            }

            if (name != "$this" && item is Window)
            {
                continue;
            }

            bool hostHasWinFormsText = name == "$this"
                && item is not Window
                && item.GetType().GetProperty("Text")?.PropertyType == typeof(string);
            string? text = null;
            bool convertMnemonics = false;
            bool isAvaloniaText = !hostHasWinFormsText
                && TryGetAvaloniaText(item, out text, out convertMnemonics);
            if (isAvaloniaText
                && item is Control controlWithText
                && !TranslationCompat.GetConvertMnemonics(controlWithText))
            {
                convertMnemonics = false;
            }

            bool hasText = isAvaloniaText
                && (item is not Control textControl || TranslationCompat.GetTranslateText(textControl));
            bool suppressSharedText = item is Control sharedTextControl
                && !TranslationCompat.GetTranslateText(sharedTextControl);
            string? toolTip = item is Control control
                && TranslationCompat.GetTranslateToolTip(control)
                ? GetToolTipText(control)
                : null;
            if (item is TextBox { PlaceholderText: string placeholderText })
            {
                if (TranslationCompat.GetTranslateWatermark((TextBox)item))
                {
                    string? translatedPlaceholder = translation.TranslateItem(
                        category,
                        name,
                        "Watermark",
                        () => placeholderText);
                    if (!string.IsNullOrEmpty(translatedPlaceholder))
                    {
                        ((TextBox)item).PlaceholderText = translatedPlaceholder;
                    }
                }
            }

            if (!isAvaloniaText && toolTip is null && !suppressSharedText)
            {
                sharedItems.Add((name, item));
                continue;
            }

            if (hasText && text is not null)
            {
                string neutralText = convertMnemonics ? ToWinFormsMnemonics(text) : text;
                string? translatedText = translation.TranslateItem(category, name, "Text", () => neutralText);
                if (!string.IsNullOrEmpty(translatedText))
                {
                    SetAvaloniaText(
                        item,
                        convertMnemonics ? ToAvaloniaMnemonics(translatedText) : translatedText,
                        removeMnemonicMarkers: convertMnemonics);
                }
                else if (item is TextBlock or ContentControl { Content: TextBlock })
                {
                    // English XLF targets are intentionally empty, so the source AXAML is
                    // also the display fallback and still needs its access marker removed.
                    SetAvaloniaText(
                        item,
                        convertMnemonics ? ToAvaloniaMnemonics(neutralText) : text,
                        removeMnemonicMarkers: convertMnemonics);
                }
            }

            if (toolTip is not null)
            {
                string? translatedToolTip = translation.TranslateItem(
                    category,
                    name,
                    GetToolTipPropertyName((Control)item),
                    () => toolTip);
                if (!string.IsNullOrEmpty(translatedToolTip))
                {
                    Control target = (Control)item;
                    if (target is SettingsCheckBox settingsCheckBox)
                    {
                        settingsCheckBox.ToolTipText = translatedToolTip;
                    }
                    else if (ToolTip.GetTip(target) is ToolTip namedToolTip)
                    {
                        namedToolTip.Content = translatedToolTip;
                    }
                    else
                    {
                        ToolTip.SetTip(target, translatedToolTip);
                    }
                }
            }
        }

        TranslationUtils.TranslateItemsFromList(category, translation, sharedItems);
    }

    private static string? GetToolTipText(Control control)
        => control is SettingsCheckBox settingsCheckBox ? settingsCheckBox.ToolTipText : ToolTip.GetTip(control) switch
        {
            string text => text,
            ToolTip { Content: string text } => text,
            _ => null,
        };

    private static bool TryGetAvaloniaText(object item, out string? text, out bool convertMnemonics)
    {
        convertMnemonics = true;
        switch (item)
        {
            // Grid-column owners retain the original HeaderText path; ListView columns use Text.
            case WinFormsControls.DataGridViewTextBoxColumn or WinFormsControls.DataGridViewCheckBoxColumn:
                text = null;
                return true;
            case Window window:
                text = window.Title;
                convertMnemonics = false;
                return true;
            case MenuItem menuItem:
                text = menuItem.Header as string;
                return true;
            case TabItem tabItem:
                text = tabItem.Header as string;
                convertMnemonics = false;
                return true;
            case HeaderedContentControl headeredContentControl:
                text = headeredContentControl.Header as string;
                return true;
            case HeaderedSelectingItemsControl headeredSelectingItemsControl:
                text = headeredSelectingItemsControl.Header as string;
                return true;
            case HeaderedItemsControl headeredItemsControl:
                text = headeredItemsControl.Header as string;
                return true;
            case SettingsCheckBox settingsCheckBox:
                text = settingsCheckBox.Text;
                return true;
            case ContentControl { Content: TextBlock contentTextBlock }:
                text = GetTextBlockSource(contentTextBlock);
                return true;
            case ContentControl contentControl:
                text = contentControl.Content as string;
                return true;
            case TextBlock textBlock:
                text = GetTextBlockSource(textBlock);
                return true;
            default:
                text = null;
                return false;
        }
    }

    private static void SetAvaloniaText(object item, string text, bool removeMnemonicMarkers)
    {
        switch (item)
        {
            case Window window:
                window.Title = text;
                break;
            case MenuItem menuItem:
                menuItem.Header = text;
                break;
            case HeaderedContentControl headeredContentControl:
                headeredContentControl.Header = text;
                break;
            case HeaderedSelectingItemsControl headeredSelectingItemsControl:
                headeredSelectingItemsControl.Header = text;
                break;
            case HeaderedItemsControl headeredItemsControl:
                headeredItemsControl.Header = text;
                break;
            case SettingsCheckBox settingsCheckBox:
                settingsCheckBox.Text = text;
                break;
            case ContentControl { Content: AccessText accessText }:
                accessText.Text = text;
                break;
            case ContentControl { Content: TextBlock contentTextBlock }:
                contentTextBlock.Text = removeMnemonicMarkers ? RemoveAvaloniaMnemonics(text) : text;
                break;
            case ContentControl contentControl:
                contentControl.Content = text;
                break;
            case AccessText accessText:
                accessText.Text = text;
                break;
            case TextBlock textBlock:
                // TextBlock has no access-key presenter. Keep the marker in AXAML so the
                // existing WinForms XLF key round-trips, but do not render it to the user.
                textBlock.Text = removeMnemonicMarkers ? RemoveAvaloniaMnemonics(text) : text;
                break;
        }
    }

    internal static string ToAvaloniaMnemonics(string text)
    {
        const string escapedAmpersand = "\u0001";
        return text
            .Replace("_", "__", StringComparison.Ordinal)
            .Replace("&&", escapedAmpersand, StringComparison.Ordinal)
            .Replace('&', '_')
            .Replace(escapedAmpersand, "&", StringComparison.Ordinal);
    }

    internal static string RemoveAvaloniaMnemonics(string text)
    {
        const string escapedUnderscore = "\u0001";
        return text
            .Replace("__", escapedUnderscore, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(escapedUnderscore, "_", StringComparison.Ordinal);
    }

    internal static string ToWinFormsMnemonics(string text)
    {
        const string escapedUnderscore = "\u0001";
        return text
            .Replace("&", "&&", StringComparison.Ordinal)
            .Replace("__", escapedUnderscore, StringComparison.Ordinal)
            .Replace('_', '&')
            .Replace(escapedUnderscore, "_", StringComparison.Ordinal);
    }

    private static string? GetTextBlockSource(TextBlock textBlock)
    {
        if (TextBlockSources.TryGetValue(textBlock, out TextBlockSource? source))
        {
            return source.Text;
        }

        string? text = textBlock.Text;
        if (text is not null)
        {
            RememberTextBlockSource(textBlock, text);
        }

        return text;
    }

    private static void RememberTextBlockSource(TextBlock textBlock, string text)
        => TextBlockSources.GetValue(textBlock, _ => new TextBlockSource(text));

    private sealed record TextBlockSource(string Text);

    private static string GetToolTipPropertyName(Control control)
        => TranslationCompat.GetToolTipPropertyName(control)
            ?? (control is SettingsCheckBox || TranslationCompat.GetUseToolTipText(control) ? "ToolTipText" : "toolTip");
}

/// <summary>
/// Marks controls that require a WinForms-shaped translation exception, including alternate
/// tooltip keys and text that must not be interpreted as an access-key mnemonic.
/// </summary>
public sealed class TranslationCompat : AvaloniaObject
{
    public static readonly AttachedProperty<bool> TranslateTextProperty =
        AvaloniaProperty.RegisterAttached<TranslationCompat, Control, bool>("TranslateText", defaultValue: true);

    public static readonly AttachedProperty<bool> TranslateToolTipProperty =
        AvaloniaProperty.RegisterAttached<TranslationCompat, Control, bool>("TranslateToolTip", defaultValue: true);

    public static readonly AttachedProperty<bool> ConvertMnemonicsProperty =
        AvaloniaProperty.RegisterAttached<TranslationCompat, Control, bool>("ConvertMnemonics", defaultValue: true);

    public static readonly AttachedProperty<bool> TranslateWatermarkProperty =
        AvaloniaProperty.RegisterAttached<TranslationCompat, TextBox, bool>("TranslateWatermark", defaultValue: true);

    public static readonly AttachedProperty<bool> UseToolTipTextProperty =
        AvaloniaProperty.RegisterAttached<TranslationCompat, Control, bool>("UseToolTipText");

    public static readonly AttachedProperty<string?> ToolTipPropertyNameProperty =
        AvaloniaProperty.RegisterAttached<TranslationCompat, Control, string?>("ToolTipPropertyName");

    public static bool GetTranslateText(Control control)
        => control.GetValue(TranslateTextProperty);

    public static void SetTranslateText(Control control, bool value)
        => control.SetValue(TranslateTextProperty, value);

    public static bool GetTranslateToolTip(Control control)
        => control.GetValue(TranslateToolTipProperty);

    public static void SetTranslateToolTip(Control control, bool value)
        => control.SetValue(TranslateToolTipProperty, value);

    public static bool GetConvertMnemonics(Control control)
        => control.GetValue(ConvertMnemonicsProperty);

    public static void SetConvertMnemonics(Control control, bool value)
        => control.SetValue(ConvertMnemonicsProperty, value);

    public static bool GetTranslateWatermark(TextBox textBox)
        => textBox.GetValue(TranslateWatermarkProperty);

    public static void SetTranslateWatermark(TextBox textBox, bool value)
        => textBox.SetValue(TranslateWatermarkProperty, value);

    public static bool GetUseToolTipText(Control control)
        => control.GetValue(UseToolTipTextProperty);

    public static void SetUseToolTipText(Control control, bool value)
        => control.SetValue(UseToolTipTextProperty, value);

    public static string? GetToolTipPropertyName(Control control)
        => control.GetValue(ToolTipPropertyNameProperty);

    public static void SetToolTipPropertyName(Control control, string? value)
        => control.SetValue(ToolTipPropertyNameProperty, value);
}

/// <summary>
///  Marks an Avalonia class whose WinForms counterpart does not participate in XLF translation.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class UntranslatedAttribute : Attribute;
