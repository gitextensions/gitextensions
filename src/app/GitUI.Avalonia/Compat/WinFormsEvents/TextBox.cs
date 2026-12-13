using System.ComponentModel;
using Avalonia.Input;

namespace GitUI.Compat.WinFormsEvents;

/// <summary>
/// Preserves the cancellable WinForms <c>TextBox.Validating</c> boundary on Avalonia.
/// </summary>
public sealed class TextBox : Avalonia.Controls.TextBox
{
    private bool _receivedFocus;

    public TextBox()
    {
        // WinForms HideSelection hides the highlighted range without discarding it.
        ClearSelectionOnLostFocus = false;
        IsInactiveSelectionHighlightEnabled = false;
        LosingFocus += OnLosingFocus;
    }

    public event EventHandler<CancelEventArgs>? Validating;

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
