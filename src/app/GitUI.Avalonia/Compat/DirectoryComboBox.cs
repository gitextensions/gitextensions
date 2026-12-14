using Avalonia.Controls;
using Avalonia.Controls.Primitives;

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
