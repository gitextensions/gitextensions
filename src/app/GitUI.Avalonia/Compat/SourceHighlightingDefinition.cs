using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using GitExtUtils.GitUI.Theming;
using GitUI.Theming;
using Legacy = ICSharpCode.TextEditor.Document;

namespace GitUI.Compat;

/// <summary>
///  Exposes the original XSHD scanner through AvaloniaEdit's syntax and colorizer services.
/// </summary>
internal sealed class SourceHighlightingDefinition(Legacy.DefaultHighlightingStrategy strategy) : IHighlightingDefinition
{
    public string Name => strategy.Name;

    public HighlightingRuleSet MainRuleSet { get; } = new() { Name = strategy.Name };

    public IEnumerable<HighlightingColor> NamedHighlightingColors =>
        strategy.EnvironmentColors.Select(pair => ToHighlightingColor(pair.Value, pair.Key));

    public IDictionary<string, string> Properties => strategy.Properties;

    public static IHighlightingDefinition? FindHighlighter(string syntax)
        => FromStrategy(Legacy.HighlightingManager.Manager.FindHighlighter(syntax));

    public static IHighlightingDefinition? FindHighlighterForFile(string filename)
        => FromStrategy(Legacy.HighlightingManager.Manager.FindHighlighterForFile(filename));

    public HighlightingColor GetNamedColor(string name) => ToHighlightingColor(strategy.GetColorFor(name), name);

    public HighlightingRuleSet? GetNamedRuleSet(string name) => name == MainRuleSet.Name ? MainRuleSet : null;

    public IHighlighter CreateHighlighter(TextDocument document) => new SourceHighlighter(document, strategy);

    internal static HighlightingColor ToHighlightingColor(Legacy.HighlightColor original, string? name = null)
    {
        ThemeSettings settings = ThemeModule.Settings;
        Legacy.HighlightColor color = settings.UseSystemVisualStyle ? original : original.Transform();
        return new HighlightingColor
        {
            Name = name,

            // Span delimiters inherit Color even when the definition supplies no explicit foreground.
            Foreground = Brush(color.Color),
            Background = color.HasBackground ? Brush(color.BackgroundColor) : null,

            // FontContainer selects a complete font style for each word, including regular.
            FontWeight = color.Bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = color.Italic ? FontStyle.Italic : FontStyle.Normal
        };

        // System.Drawing on the portable target does not see the application's system palette.
        SimpleHighlightingBrush Brush(System.Drawing.Color value)
            => new(AvaloniaThemeResources.ToMediaColor(value.IsSystemColor
                ? AvaloniaThemeResources.ResolveSystemColor(settings, value.ToKnownColor())
                : value));
    }

    private static IHighlightingDefinition? FromStrategy(Legacy.IHighlightingStrategy source)
    {
        // AvaloniaEdit uses null for plain text. Keep the registered F# rules available to its native services.
        if (source == Legacy.HighlightingManager.Manager.DefaultHighlighting)
        {
            return null;
        }

        return source.Name == "F#"
            ? HighlightingManager.Instance.GetDefinition(source.Name)
            : new SourceHighlightingDefinition((Legacy.DefaultHighlightingStrategy)source);
    }
}
