using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;

namespace GitUI.Theming;

// AvaloniaEdit hosts the original scanner alongside its own XSHD v2 definitions.
public class ThemeBasedHighlighting : HighlightingColorizer
{
    private readonly SourceHighlightingDefinition? _original;
    private SystemBrushesCache _brushes = new();
    private ThemeSettings _settings = ThemeModule.Settings;

    public ThemeBasedHighlighting(IHighlightingDefinition original)
        : base(original)
    {
        _original = original as SourceHighlightingDefinition;
    }

    protected override IHighlighter CreateHighlighter(TextView textView, TextDocument document)
        => _original?.CreateHighlighter(document) ?? base.CreateHighlighter(textView, document);

    protected override void ApplyColorToElement(VisualLineElement element, HighlightingColor color)
    {
        base.ApplyColorToElement(element, color);
        if (_original is not null)
        {
            // The source scanner has already adapted the token with its original background and system color identity.
            return;
        }

        ThemeSettings settings = ThemeModule.Settings;
        if (!ReferenceEquals(_settings, settings))
        {
            _brushes.Dispose();
            _brushes = new SystemBrushesCache();
            _settings = settings;
        }

        if (!settings.UseSystemVisualStyle)
        {
            color.TransformRun(element, _brushes);
        }
    }
}
