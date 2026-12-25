using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace GitUI.Compat;

internal sealed class DirectoryComboBox : ComboBox
{
    private readonly DirectorySuggestions _suggestions;

    public DirectoryComboBox()
    {
        // Keep the recent-repository ComboBox list separate from filesystem SuggestAppend.
        _suggestions = new DirectorySuggestions(this, text => SetCurrentValue(TextProperty, text), () => IsDropDownOpen);
        LogicalChildren.Add(_suggestions.Popup);
        DropDownOpened += (_, _) => _suggestions.CloseDirectorySuggestions();

        // Avalonia selects the whole path before layout, while the editor still has no scroll extent.
        Loaded += (_, _) =>
        {
            TextBox? editor = this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(control => control.Name == "PART_EditableTextBox");
            if (editor?.Text is { Length: > 0 } path && editor.SelectedText == path)
            {
                ScrollViewer? scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
                if (scroll is not null)
                {
                    scroll.Offset = new Avalonia.Vector(scroll.Extent.Width, 0);
                }
            }
        };
    }

    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        _suggestions.SetEditor(null);
        base.OnApplyTemplate(e);
        _suggestions.SetEditor(e.NameScope.Find<TextBox>("PART_EditableTextBox"));
    }

    internal void SuggestDirectories() => _suggestions.SuggestDirectories();
}
