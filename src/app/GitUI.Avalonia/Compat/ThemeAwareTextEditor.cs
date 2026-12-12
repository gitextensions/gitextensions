using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using GitUI.Theming;
using MediaColor = Avalonia.Media.Color;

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
        UpdateLinkForeground();
        ActualThemeVariantChanged += (_, _) =>
        {
            UpdateLinkForeground();
            TextArea.TextView.Redraw();
        };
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

    private void UpdateLinkForeground()
    {
        TextArea.TextView.LinkTextForegroundBrush = new SolidColorBrush(
            ActualThemeVariant == ThemeVariant.Dark
                ? MediaColor.Parse("#4DA3FF")
                : MediaColor.Parse("#0563C1"));
    }
}
