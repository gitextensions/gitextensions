using Avalonia;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using GitUI.Theming;

namespace GitUI.Compat;

/// <summary>
///  An AvaloniaEdit control that adapts syntax colors to the active Git Extensions theme.
/// </summary>
public class ThemeAwareTextEditor : TextEditor
{
    public ThemeAwareTextEditor()
        : this(new TextArea())
    {
    }

    protected ThemeAwareTextEditor(TextArea textArea)
        : base(textArea)
    {
        ActualThemeVariantChanged += (_, _) => TextArea.TextView.Redraw();
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    protected override IVisualLineTransformer CreateColorizer(IHighlightingDefinition highlightingDefinition)
        => new ThemeBasedHighlighting(highlightingDefinition);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BackgroundProperty && TextArea is { } textArea)
        {
            textArea.TextView.Redraw();
        }
    }
}
