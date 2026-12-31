using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI.Compat;

namespace GitUI.UserControls;

public class CaseSensitiveComboBox : ComboBox
{
    private string? _lastTextChangedValue;
    private bool _notifyingAutoComplete;
    private readonly ListBox _suggestionItems = new() { Name = "Suggestions", Focusable = false, MaxHeight = 240 };
    private readonly Popup _suggestionPopup = new()
    {
        Placement = PlacementMode.Bottom,
        IsLightDismissEnabled = true,
        OverlayDismissEventPassThrough = true,
    };
    private TextBox? _editor;
    private string? _typedPrefix;
    private bool _applyingSuggestion;

    private bool SystemAutoCompleteEnabled => IsEditable;

    public CaseSensitiveComboBox()
    {
        IsEditable = true;

        // Avalonia's editable ComboBox matches whole strings. Source SuggestAppend retains its own list.
        _suggestionPopup.Child = _suggestionItems;
        LogicalChildren.Add(_suggestionPopup);
        _suggestionItems.ContainerPrepared += (_, args) => args.Container.Focusable = false;
        _suggestionItems.AddHandler(PointerReleasedEvent, SuggestionItems_PointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        DropDownOpened += (_, _) => CloseSuggestions();
        AddHandler(KeyDownEvent, Suggestions_KeyDown, RoutingStrategies.Tunnel);

        // Avalonia validates the editable combobox when routed keyboard focus leaves it.
        NativeComboBoxInteraction.AddLeaveHandler(this, (_, e) =>
        {
            CloseSuggestions();
            OnValidating(e);
        });
    }

    // Framework constraint: Avalonia derived controls must opt into the base ComboBox theme template.
    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        CloseSuggestions();
        if (_editor is not null)
        {
            _editor.TextChanging -= Editor_TextChanging;
        }

        base.OnApplyTemplate(e);
        _editor = e.NameScope.Find<TextBox>("PART_EditableTextBox");
        _suggestionPopup.PlacementTarget = _editor;
        if (_editor is not null)
        {
            _editor.TextChanging += Editor_TextChanging;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CloseSuggestions();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TextProperty && !_notifyingAutoComplete)
        {
            OnTextChanged(EventArgs.Empty);
        }
        else if (change.Property == ItemsSourceProperty || change.Property == IsEditableProperty)
        {
            CloseSuggestions();
        }
    }

    protected virtual void OnValidating(RoutedEventArgs e)
    {
        if (SystemAutoCompleteEnabled)
        {
            NotifyAutoComplete();
        }
    }

    protected virtual void OnTextChanged(EventArgs e)
    {
        if (SystemAutoCompleteEnabled)
        {
            string text = Text ?? string.Empty;
            if (text == _lastTextChangedValue)
            {
                return;
            }

            _lastTextChangedValue = text;
        }
    }

    private int FindStringExactCase(string s)
    {
        for (int i = 0; i < Items.Count; i++)
        {
            if ((Items[i]?.ToString() ?? string.Empty).Equals(s, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private void NotifyAutoComplete()
    {
        string text = Text ?? string.Empty;
        bool textChanged = text != _lastTextChangedValue;
        int index;
        if (textChanged && text.Equals(_lastTextChangedValue, StringComparison.OrdinalIgnoreCase))
        {
            index = -1;
        }
        else
        {
            index = FindStringExactCase(text);
        }

        try
        {
            _notifyingAutoComplete = true;
            if (index != -1 && index != SelectedIndex)
            {
                SelectedIndex = index;
                Text = text;

                // Avalonia keeps the caret and selection in the editable template part.
                this.GetVisualDescendants().OfType<TextBox>()
                    .FirstOrDefault(textBox => textBox.Name == "PART_EditableTextBox")?.SelectAll();
            }
        }
        finally
        {
            _notifyingAutoComplete = false;
            _lastTextChangedValue = text;
        }
    }

    private void Editor_TextChanging(object? sender, TextChangingEventArgs e)
    {
        if (_applyingSuggestion || _notifyingAutoComplete || _editor is not { IsFocused: true } editor
            || !SystemAutoCompleteEnabled || IsDropDownOpen)
        {
            return;
        }

        string text = editor.Text ?? string.Empty;
        bool append = _typedPrefix?.StartsWith(text, StringComparison.Ordinal) != true;
        _typedPrefix = text;

        // TextChanging precedes the native editor's caret update and ComboBox text binding.
        Dispatcher.UIThread.Post(() => UpdateSuggestions(editor, text, append), DispatcherPriority.Input);
    }

    private void UpdateSuggestions(TextBox editor, string text, bool append)
    {
        if (!ReferenceEquals(editor, _editor) || !editor.IsFocused || IsDropDownOpen || _typedPrefix != text || editor.Text != text)
        {
            return;
        }

        string[] matches = text.Length == 0 ? [] : Items
            .Select(item => item?.ToString())
            .OfType<string>()
            .Where(item => item.StartsWith(text, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length == 0)
        {
            CloseSuggestions();
            return;
        }

        _suggestionItems.ItemsSource = matches;
        _suggestionItems.SelectedIndex = -1;
        if (append && editor.CaretIndex == text.Length && matches[0].Length > text.Length)
        {
            string first = matches[0];
            int separator = first.AsSpan(text.Length).IndexOfAny('/', '\\');

            // WinForms SuggestAppend stops the appended text at the next path separator.
            SetSuggestionText(separator < 0 ? first : first[..(text.Length + separator + 1)], text.Length);
            _suggestionItems.SelectedIndex = 0;
        }

        _suggestionPopup.MinWidth = editor.Bounds.Width;
        _suggestionPopup.IsOpen = true;
    }

    private void Suggestions_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!_suggestionPopup.IsOpen || (e.KeyModifiers != KeyModifiers.None && e.Key != Key.Tab))
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                _suggestionItems.SelectedIndex = Math.Min(_suggestionItems.SelectedIndex + 1, _suggestionItems.ItemCount - 1);
                _suggestionItems.ScrollIntoView(_suggestionItems.SelectedIndex);
                e.Handled = true;
                break;
            case Key.Up:
                _suggestionItems.SelectedIndex = Math.Max(0, _suggestionItems.SelectedIndex - 1);
                _suggestionItems.ScrollIntoView(_suggestionItems.SelectedIndex);
                e.Handled = true;
                break;
            case Key.Escape:
                if (_typedPrefix is { } typedPrefix)
                {
                    SetSuggestionText(typedPrefix, typedPrefix.Length);
                }

                CloseSuggestions();
                e.Handled = true;
                break;
            case Key.Enter when _suggestionItems.SelectedItem is string selection:
                SelectSuggestion(selection);
                e.Handled = true;
                break;
            case Key.Tab when _suggestionItems.SelectedItem is string selection:
                SelectSuggestion(selection);
                break;
            case Key.Enter:
            case Key.Tab:
                CloseSuggestions();
                break;
        }
    }

    private void SuggestionItems_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left
            && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { Content: string selection })
        {
            SelectSuggestion(selection);
        }
    }

    private void SelectSuggestion(string selection)
    {
        SetSuggestionText(selection, selection.Length);
        CloseSuggestions();
    }

    private void SetSuggestionText(string text, int selectionStart)
    {
        if (_editor is not { } editor)
        {
            return;
        }

        _applyingSuggestion = true;
        try
        {
            SetCurrentValue(TextProperty, text);
            editor.CaretIndex = text.Length;
            editor.SelectionStart = selectionStart;
            editor.SelectionEnd = text.Length;
        }
        finally
        {
            _applyingSuggestion = false;
        }
    }

    private void CloseSuggestions()
    {
        _typedPrefix = null;
        _suggestionPopup.IsOpen = false;
    }
}
