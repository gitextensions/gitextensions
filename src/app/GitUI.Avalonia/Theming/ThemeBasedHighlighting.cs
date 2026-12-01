using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using GitExtUtils.GitUI.Theming;

namespace GitUI.Theming;

// AvaloniaEdit delegates tokenization and named rules to its native highlighter.
public class ThemeBasedHighlighting : HighlightingColorizer
{
    private SystemBrushesCache _brushes = new();
    private ThemeSettings _settings = ThemeModule.Settings;

    public ThemeBasedHighlighting(IHighlightingDefinition original)
        : base(original)
    {
    }

    protected override void ApplyColorToElement(VisualLineElement element, HighlightingColor color)
    {
        base.ApplyColorToElement(element, color);
        ThemeSettings settings = ThemeModule.Settings;
        if (!ReferenceEquals(_settings, settings))
        {
            _brushes.Dispose();
            _brushes = new SystemBrushesCache();
            _settings = settings;
        }

        if (!settings.UseSystemVisualStyle)
        {
            color.Transform(element, _brushes);
        }
    }
}
