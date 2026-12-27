using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace GitUI.Compat.WinFormsEvents;

/// <summary>
/// Exposes WinForms text-change and validation events on Avalonia's native combo box.
/// </summary>
public sealed class ComboBox : Avalonia.Controls.ComboBox
{
    private string? _lastText = string.Empty;

    public ComboBox()
    {
        LosingFocus += OnLosingFocus;
        LostFocus += OnLostFocus;
    }

    /// <summary>
    ///  Forwards native selection changes to the WinForms SelectedIndexChanged handler.
    /// </summary>
    public event EventHandler<SelectionChangedEventArgs>? SelectedIndexChanged
    {
        add => SelectionChanged += value;
        remove => SelectionChanged -= value;
    }

    public event EventHandler? TextChanged;
    public event EventHandler<CancelEventArgs>? Validating;
    public event EventHandler? Validated;

    // Framework constraint: Avalonia derived controls must opt into the base ComboBox theme template.
    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.ComboBox);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty || string.Equals(_lastText, Text, StringComparison.Ordinal))
        {
            return;
        }

        _lastText = Text;
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLosingFocus(object? sender, FocusChangingEventArgs e)
    {
        if (e.NewFocusedElement is Visual next && (next == this || this.IsVisualAncestorOf(next)))
        {
            return;
        }

        CancelEventArgs validation = new();
        Validating?.Invoke(this, validation);
        if (validation.Cancel)
        {
            e.TryCancel();
        }
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (!IsKeyboardFocusWithin)
        {
            Validated?.Invoke(this, EventArgs.Empty);
        }
    }
}
