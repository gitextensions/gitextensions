using System.ComponentModel;
using Avalonia.Input;

namespace GitUI.Compat.WinFormsEvents;

/// <summary>
/// Preserves the cancellable WinForms <c>TextBox.Validating</c> boundary on Avalonia.
/// </summary>
public sealed class TextBox : Avalonia.Controls.TextBox
{
    private DirectorySuggestions? _directorySuggestions;
    private bool _receivedFocus;

    public TextBox()
    {
        // WinForms HideSelection hides the highlighted range without discarding it.
        ClearSelectionOnLostFocus = false;
        IsInactiveSelectionHighlightEnabled = false;
        LosingFocus += OnLosingFocus;
    }

    // Avalonia posts TextChanged. WinForms runs the handler with the updated text
    // before the setter returns, including when it opens a modal dialog.
    public new event EventHandler<Avalonia.Controls.TextChangingEventArgs>? TextChanged
    {
        add => TextChanging += value;
        remove => TextChanging -= value;
    }

    public event EventHandler<CancelEventArgs>? Validating;

    /// <summary>Enables the source directory-only SuggestAppend route.</summary>
    public bool SuggestDirectoryPaths
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            if (value)
            {
                _directorySuggestions ??= new DirectorySuggestions(this, text => SetCurrentValue(TextProperty, text));
                LogicalChildren.Add(_directorySuggestions.Popup);
                _directorySuggestions.SetEditor(this);
            }
            else if (_directorySuggestions is { } suggestions)
            {
                suggestions.SetEditor(null);
                LogicalChildren.Remove(suggestions.Popup);
            }
        }
    }

    // Framework constraint: Avalonia derived controls must opt into the base TextBox theme template.
    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.TextBox);

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (!_receivedFocus)
        {
            _receivedFocus = true;

            // WinForms selects the initial text when focus arrives without a mouse press.
            if (e.NavigationMethod != NavigationMethod.Pointer && SelectionStart == SelectionEnd)
            {
                SelectAll();
            }
        }
    }

    private void OnLosingFocus(object? sender, FocusChangingEventArgs e)
    {
        CancelEventArgs validatingEvent = new();
        Validating?.Invoke(this, validatingEvent);
        if (validatingEvent.Cancel)
        {
            e.TryCancel();
        }
    }
}
