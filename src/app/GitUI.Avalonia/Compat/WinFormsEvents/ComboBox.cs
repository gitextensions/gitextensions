using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace GitUI.Compat.WinFormsEvents;

/// <summary>
/// Exposes WinForms text-change and validation events on Avalonia's native combo box.
/// </summary>
public sealed class ComboBox : Avalonia.Controls.ComboBox
{
    private string? _lastText = string.Empty;
    private string? _assignedText;

    public ComboBox()
    {
        LosingFocus += OnLosingFocus;
        NativeComboBoxInteraction.AddLeaveHandler(this, OnLostFocus);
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

    // Setting WinForms Text on a realized editable combo changes the edit first,
    // then selects the matching item. Typing and binding updates skip that setter.
    public new string? Text
    {
        get => base.Text;
        set
        {
            string? previous = _assignedText;
            _assignedText = IsEditable && IsLoaded && !string.IsNullOrEmpty(value) ? value : null;
            try
            {
                base.Text = value;
            }
            finally
            {
                _assignedText = previous;
            }
        }
    }

    // Framework constraint: Avalonia derived controls must opt into the base ComboBox theme template.
    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.ComboBox);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (_assignedText is string text && text == Text)
        {
            if (change.Property == TextProperty)
            {
                // Avalonia matches the index inside the base TextProperty callback.
                _assignedText = null;
                NotifyTextChanged();
                _assignedText = text;
            }
            else if (change.Property == SelectedIndexProperty && SelectedIndex >= 0)
            {
                // WinForms raises TextChanged again before SelectedIndexChanged.
                _assignedText = null;
                TextChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            NotifyTextChanged();
        }
    }

    private void NotifyTextChanged()
    {
        if (_lastText != Text)
        {
            _lastText = Text;
            TextChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnLosingFocus(object? sender, FocusChangingEventArgs e)
    {
        if (NativeComboBoxInteraction.OwnsFocusTarget(this, e.NewFocusedElement))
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
        => Validated?.Invoke(this, EventArgs.Empty);
}
