using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using GitUI.Compat;
using GitUI.LeftPanel;
using PathShape = Avalonia.Controls.Shapes.Path;

namespace GitExtensionsTests;

// parity-scaffolding: Read painted template parts against shared roles independently of the style setters.
internal sealed class ComponentStateDriver(Window host)
{
    private const string ControlBackground = "ControlBackground";
    private const string ControlForeground = "ControlForeground";
    private const string DisabledForeground = "DisabledForeground";
    private const string Highlight = "HighlightBackground";
    private const string PointerOver = ":pointerover";
    private const string Pressed = ":pressed";
    private const string TextBackground = "TextInputBackground";
    private const string WindowText = "WindowText";

    private readonly List<string> _checks = [];
    private readonly HashSet<Control> _measuredItems = [];
    private readonly HashSet<Type> _measuredNodeBases = [];
    private readonly SortedSet<string> _issues = new(StringComparer.Ordinal);
    private string _target = string.Empty;

    internal int Checked => _checks.Count;

    internal IReadOnlyCollection<string> Checks => _checks;

    internal int Controls { get; private set; }

    internal IReadOnlyCollection<string> Issues => _issues;

    internal bool Passed => Checked > 0 && Controls > 0 && _issues.Count == 0;

    internal void Inspect(Control root)
    {
        Control[] controls = [.. root.GetLogicalDescendants().OfType<Control>()
            .Concat(root.GetVisualDescendants().OfType<Control>()).Prepend(root).Distinct()
            .Where(c => InputAccessibility.IsActionable(c) || c is Expander or TreeViewItem or ListBoxItem or TabItem or GridSplitter or TreeView)];
        foreach (Control control in controls)
        {
            // Selection already exercised these containers before the popup closed or virtualization recycled them.
            if (_measuredItems.Contains(control))
            {
                continue;
            }

            // The common combo template keeps its invisible edit even in WinForms DropDownList mode.
            if (control is TextBox { Name: "PART_EditableTextBox", TemplatedParent: ComboBox { IsEditable: false }, IsVisible: false })
            {
                continue;
            }

            // The left panel stores the owner on the real tree item. Never infer a consumer from a name or data template.
            string type = control is TreeViewItem { Tag: NodeBase node } && ReferenceEquals(node.TreeViewNode, control)
                ? node.GetType().Name : control.GetType().Name;
            _target = $"{++Controls} {type}#{control.Name}";
            // At either end of a track one page target has no extent. Reveal it without changing the scroll range.
            ScrollBar? scroll = control is RepeatButton { Name: "PART_PageUpButton" or "PART_PageDownButton", IsEffectivelyVisible: true }
                && (control.Bounds.Width <= 0 || control.Bounds.Height <= 0) ? control.FindAncestorOfType<ScrollBar>() : null;
            double position = scroll?.Value ?? 0;
            Popup? popup = control.GetLogicalAncestors().OfType<Popup>().FirstOrDefault(p => !p.IsOpen);
            try
            {
                if (popup is not null)
                {
                    popup.IsOpen = true;
                    Layout();
                }

                using IDisposable available = MakeAvailable(control);
                if (scroll is not null)
                {
                    scroll.SetCurrentValue(RangeBase.ValueProperty, (scroll.Minimum + scroll.Maximum) / 2);
                    Layout();
                }

                TopLevel? owner = TopLevel.GetTopLevel(control);
                // An empty auto-sized list acquires its extent when Select supplies rows.
                if (!control.IsEffectivelyVisible || (control is not ListBox { ItemCount: 0 } && !HasExtent(control))
                    || owner is null || (owner != host && (popup?.Child is null || owner != TopLevel.GetTopLevel(popup.Child))))
                {
                    Fail("not realized in this preview");
                    continue;
                }

                Exercise(control);
                if (control is TreeViewItem { Tag: NodeBase ownerNode } && ReferenceEquals(ownerNode.TreeViewNode, control))
                {
                    // Exercise inherited node state against a live derived item, once per base and with the same control ordinal.
                    for (Type? parent = ownerNode.GetType().BaseType; parent is not null && typeof(NodeBase).IsAssignableFrom(parent); parent = parent.BaseType)
                    {
                        if (_measuredNodeBases.Add(parent))
                        {
                            _target = $"{Controls} {parent.Name}#{type}";
                            Exercise(ownerNode.TreeViewNode);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                Fail(exception.GetBaseException().Message);
            }
            finally
            {
                if (scroll is not null)
                {
                    scroll.SetCurrentValue(RangeBase.ValueProperty, position);
                }

                if (popup is not null)
                {
                    popup.IsOpen = false;
                }

                if (scroll is not null || popup is not null)
                {
                    Layout();
                }
            }
        }

        if (Checked == 0)
        {
            Fail("no state measurement");
        }
    }

    private static bool HasExtent(Control control) => control.Bounds.Width > 0 && control.Bounds.Height > 0;

    private static T Part<T>(Control control, string name)
        where T : Control
        => control.GetVisualDescendants().OfType<T>().FirstOrDefault(item => item.Name == name)
            ?? throw new InvalidOperationException($"{name} did not render.");

    private void Brush(string state, IBrush? actual, string role)
    {
        string key = $"GitExtensions{role}Brush";
        if (!Application.Current!.TryGetResource(key, host.ActualThemeVariant, out object? resource)
            || resource is not ISolidColorBrush expected)
        {
            Fail($"{state} missing {key}");
        }
        else if (actual is not ISolidColorBrush painted || painted.Color != expected.Color || painted.Opacity != expected.Opacity)
        {
            Fail($"{state} expected {key} {expected.Color}, got {actual}");
        }
        else
        {
            _checks.Add($"{_target} {state} {key} {painted.Color}");
        }
    }

    private void ButtonState(Button button)
    {
        if (button.GetVisualDescendants().OfType<NativeToolStripButtonChrome>().FirstOrDefault(c => c.TemplatedParent == button) is { } strip)
        {
            ToolStripButtonState(button, strip);
            return;
        }

        if (button.Classes.Contains("gitextensions-native-flat-button"))
        {
            FlatButtonState(button);
            return;
        }

        Border? chrome = button.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PART_NativeButtonChrome");
        ContentPresenter? presenter = chrome is null ? Part<ContentPresenter>(button, "PART_ContentPresenter") : null;
        bool native = chrome is not null;
        // The split template leaves both buttons transparent over the shared owner at rest.
        bool splitPart = button.TemplatedParent is SplitButton && button.Name is "PART_PrimaryButton" or "PART_SecondaryButton";
        bool clear = button.Classes.Contains("filestatus-filter-delete");
        Brush("enabled", Background(), clear ? "WindowBackground" : splitPart ? "Transparent" : native ? "NativeButtonBackground" : ControlBackground);
        Brush("caption", button.Foreground, ControlForeground);
        Hover(button, () =>
        {
            Brush("hover", Background(), clear ? "WindowBackground" : native ? "NativeButtonPointerOverBackground" : "ControlPointerOverBackground");
            Brush("hover border", BorderBrush(), native ? "NativeButtonPointerOverBorder" : Highlight);
        }, () => Brush("pressed", Background(), clear ? "WindowBackground" : native ? "NativeButtonPressedBackground" : "ControlPressedBackground"));
        if (button.Focusable)
        {
            Focus(button, () =>
            {
                if (native)
                {
                    Brush("focused", BorderBrush(), button.IsDefault ? "NativeDefaultButtonBorder" : "NativeButtonFocusBorder");
                }
                else
                {
                    Brush("focused", Background(), ControlBackground);
                }

                VerifyFocusCue();
            });
        }

        Disable(button, () =>
        {
            Brush("disabled", Background(), clear ? "WindowBackground" : native ? "NativeButtonDisabledBackground" : ControlBackground);
            Brush("disabled caption", presenter?.Foreground ?? button.Foreground, !native ? DisabledForeground
                : button.Classes.Contains("gitextensions-icon-button") ? "NativeImageButtonDisabledForeground" : "NativeButtonDisabledForeground");
        });
        return;

        IBrush? Background() => native ? chrome!.Background : presenter!.Background;

        IBrush? BorderBrush() => native ? chrome!.BorderBrush : presenter!.BorderBrush;
    }

    private void Disable(Control control, Action check)
    {
        control.SetCurrentValue(InputElement.IsEnabledProperty, false);
        try
        {
            Layout();
            Require(!control.IsEffectivelyEnabled && control.Classes.Contains(":disabled"), "disabled");
            check();
        }
        finally
        {
            control.SetCurrentValue(InputElement.IsEnabledProperty, true);
            Layout();
        }
    }

    private void DropDownState(DropDownButton button)
    {
        Border border = Part<Border>(button, "RootBorder");
        bool native = button is IconDropDownButton { UseNativeToolStripLayout: true };
        Brush("enabled", border.Background, "Transparent");
        Brush("caption", button.Foreground, native ? "SourceControlText" : ControlForeground);
        ToolbarHover(button, () =>
        {
            Brush("hover", border.Background, "ToolStripPointerOverBackground");
            Brush("hover border", border.BorderBrush, Highlight);
        }, () => Brush("pressed", border.BorderBrush, Highlight));
        if (button.Focusable)
        {
            Focus(button, () => Brush("focused", border.Background, native ? "ToolStripPointerOverBackground" : "Transparent"));
        }

        Disable(button, () => Brush("disabled", button.Foreground, DisabledForeground));
    }

    private void EditorState(AvaloniaEdit.TextEditor editor, TextArea area)
    {
        bool output = editor.Classes.Contains("gitextensions-plain-console-output");
        bool history = editor.Classes.Contains("gitextensions-native-readonly-edit");
        string foreground = history || output ? WindowText : "DiffText";
        string background = output ? "NativeProcessOutputBackground" : history ? "NativeDisabledEditBackground" : "DiffEditorBackground";
        bool readOnly = editor.IsReadOnly;
        int start = editor.SelectionStart;
        int length = editor.SelectionLength;
        int offset = editor.CaretOffset;
        bool empty = editor.Document.TextLength == 0;
        try
        {
            if (empty)
            {
                editor.Document.Insert(0, "a");
            }

            Brush("enabled", editor.Background, background);
            Hover(area, () => Brush("hover", editor.Foreground, foreground), () => Brush("pressed", editor.Foreground, foreground));
            editor.IsReadOnly = true;
            Layout();
            Require(!area.ReadOnlySectionProvider.CanInsert(0), "read only");
            Brush("read only", editor.Foreground, foreground);
            editor.Select(0, 1);
            Focus(area, () =>
            {
                Require(!area.Selection.IsEmpty, "selected");
                Brush("focused selection", area.SelectionBrush, "SelectionBackground");
                Brush("selected text", area.SelectionForeground, "SelectionForeground");
            });
            Brush("unfocused selection", area.SelectionBrush, "SelectionBackground");
            editor.Select(0, 0);
            Require(area.Selection.IsEmpty, "unselected");
            editor.IsReadOnly = false;
            Require(area.ReadOnlySectionProvider.CanInsert(0), "editable");
            Brush("editable", editor.Foreground, foreground);
            Brush("editable fill", editor.Background, history ? TextBackground : background);
            editor.IsReadOnly = readOnly;
            Layout();
            Disable(area, () => Brush("disabled", editor.Background, background));
        }
        finally
        {
            editor.IsReadOnly = readOnly;
            if (empty)
            {
                editor.Document.Remove(0, 1);
            }

            editor.Select(start, length);
            editor.CaretOffset = offset;
        }
    }

    private void Exercise(Control control)
    {
        bool wasEnabled = control.IsEnabled;
        IPseudoClasses classes = control.Classes;
        bool hover = classes.Contains(PointerOver);
        bool pressed = classes.Contains(Pressed);
        try
        {
            host.FocusManager?.Focus(null);
            classes.Set(PointerOver, false);
            classes.Set(Pressed, false);
            control.SetCurrentValue(InputElement.IsEnabledProperty, true);
            Layout();
            Require(control.IsEffectivelyEnabled && !control.IsKeyboardFocusWithin, "enabled and unfocused");
            switch (control)
            {
                case GitUI.UserControls.WaitSpinner wait:
                    SpinnerState(wait);
                    break;
                case CheckBox or RadioButton:
                    Toggle((ToggleButton)control);
                    break;
                case ToggleButton toggle:
                    ToggleButtonState(toggle);
                    break;
                case TextArea area when area.FindAncestorOfType<AvaloniaEdit.TextEditor>() is { } editor
                    && (editor is FileViewerTextEditor || editor.Classes.Contains("gitextensions-plain-console-output")
                        || editor.Classes.Contains("gitextensions-native-readonly-edit")):
                    EditorState(editor, area);
                    break;
                case RepeatButton scroll when scroll.TemplatedParent is ScrollBar && scroll.Name is "PART_LineUpButton" or "PART_LineDownButton":
                    ScrollButton(scroll);
                    break;
                case RepeatButton page when page.Name is "PART_PageUpButton" or "PART_PageDownButton" && page.FindAncestorOfType<ScrollBar>() is { } bar:
                    ScrollPage(page, bar);
                    break;
                case RepeatButton spinner when spinner.TemplatedParent is ButtonSpinner:
                    SpinnerButton(spinner);
                    break;
                case HyperlinkButton link:
                    Link(link);
                    break;
                case GridSplitter splitter:
                    Brush("enabled", splitter.Background, "Transparent");
                    Hover(splitter,
                        () => Brush("hover", splitter.Background, "Transparent"),
                        () => Brush("pressed", splitter.Background, "Transparent"));
                    if (splitter.Focusable)
                    {
                        Focus(splitter, () => Brush("focused", splitter.Background, "Transparent"));
                    }

                    Disable(splitter, () => Brush("disabled", splitter.Background, "Transparent"));
                    break;
                case SplitButton split:
                    SplitButtonState(split);
                    break;
                case DropDownButton dropDown when dropDown.Classes.Contains("gitextensions-toolbar-button"):
                    DropDownState(dropDown);
                    break;
                case Button button:
                    ButtonState(button);
                    break;
                case XhtmlTextBlock block:
                    SelectableTextState(block);
                    break;
                case TextBox text:
                    TextState(text);
                    break;
                case ComboBox combo:
                    InputState(combo, combo.IsEditable ? TextBackground : "WindowBackground");
                    Select(combo);
                    break;
                case NumericUpDown numeric:
                    InputState(numeric, TextBackground);
                    break;
                case TreeView treeView:
                    ListState(treeView);
                    TreeState(treeView);
                    break;
                case SelectingItemsControl list:
                    Select(list);
                    break;
                case Expander expander:
                    Expand(expander, Expander.IsExpandedProperty);
                    break;
                case TreeViewItem tree:
                    _ = tree.FindAncestorOfType<TreeView>() ?? throw new InvalidOperationException("Tree detached.");
                    bool selected = tree.IsSelected;
                    try
                    {
                        tree.IsSelected = true;
                        Layout();
                        SelectedItem(tree);
                        if (tree.FindAncestorOfType<TreeView>()!.Classes.Contains("gitextensions-native-tree"))
                        {
                            NativeTreeParts(tree);
                        }

                        tree.IsSelected = false;
                        Layout();
                        Require(!tree.IsSelected && !tree.Classes.Contains(":selected"), "unselected tree node");
                        Brush("unselected node", Part<ContentPresenter>(tree, "PART_HeaderPresenter").Foreground, WindowText);
                        if (tree.ItemCount > 0)
                        {
                            Expand(tree, TreeViewItem.IsExpandedProperty);
                        }
                    }
                    finally
                    {
                        tree.IsSelected = selected;
                    }

                    break;
                case ListBoxItem or TabItem:
                    if (control.FindAncestorOfType<SelectingItemsControl>() is not { } parent || parent.IndexFromContainer(control) < 0)
                    {
                        Fail("missing selection owner");
                    }
                    else
                    {
                        // The owner drives selection and focus across siblings. Measure the container itself as well.
                        Disable(control, () => Brush("disabled item", Part<ContentPresenter>(control, "PART_ContentPresenter").Foreground, DisabledForeground));
                    }

                    break;
                default:
                    Fail("no shared state expectations for this control");
                    break;
            }
        }
        finally
        {
            classes.Set(PointerOver, hover);
            classes.Set(Pressed, pressed);
            control.SetCurrentValue(InputElement.IsEnabledProperty, wasEnabled);
            host.FocusManager?.Focus(null);
            Layout();
        }
    }

    private void Expand(TemplatedControl control, StyledProperty<bool> property)
    {
        if (control is Expander)
        {
            Hover(control, () => Brush("hover", control.Foreground, WindowText), () => Brush("pressed", control.Foreground, WindowText));
            if (control.Focusable)
            {
                Focus(control, () => Brush("focused", control.Foreground, WindowText));
            }

            Disable(control, () => Brush("disabled", control.Foreground, DisabledForeground));
        }

        bool original = control.GetValue(property);
        try
        {
            foreach (bool expanded in new[] { true, false })
            {
                control.SetCurrentValue(property, expanded);
                Layout();
                Require(control.GetValue(property) == expanded, expanded ? "expanded" : "collapsed");
                if (control is Expander expander)
                {
                    Require(control.Classes.Contains(":expanded") == expanded, "expander state");
                    Require(Part<ContentPresenter>(expander, "PART_ContentPresenter").IsEffectivelyVisible == expanded, "expander client visibility");
                }
                else if (control is TreeViewItem tree && tree.ItemCount > 0)
                {
                    Require(Part<ToggleButton>(tree, "PART_ExpandCollapseChevron").IsChecked == expanded, "tree chevron");
                    Require(tree.ContainerFromIndex(0)?.IsEffectivelyVisible == expanded, "child visibility");
                }

                Brush(expanded ? "expanded" : "collapsed", control.Foreground, WindowText);
            }
        }
        finally
        {
            control.SetCurrentValue(property, original);
        }
    }

    private void Fail(string reason) => _issues.Add($"{_target} {reason}");

    private void FlatButtonState(Button button)
    {
        NativeFlatButtonChrome chrome = Part<NativeFlatButtonChrome>(button, "PART_NativeFlatButtonChrome");
        Brush("enabled", chrome.Background, "NativeFlatButtonBackground");
        Brush("border", chrome.BorderBrush, "NativeFlatButtonBorder");
        Hover(button, () =>
        {
            Brush("hover", chrome.Background, "NativeFlatButtonHoverBackground");
            Brush("hover border", chrome.BorderBrush, "NativeFlatButtonHoverBorder");
        }, () =>
        {
            Brush("pressed", chrome.Background, "NativeFlatButtonPressedBackground");
            Brush("pressed border", chrome.BorderBrush, "NativeFlatButtonPressedBorder");
        });
        if (button.Focusable)
        {
            Focus(button, () =>
            {
                Require(chrome.ShowKeyboardFocus, "keyboard focus");
                Brush("focus", chrome.FocusBrush, "NativeFlatButtonFocus");
            });
        }

        Disable(button, () =>
        {
            Require(!chrome.ShowKeyboardFocus, "disabled without focus");
            Brush("disabled", chrome.Background, "NativeFlatButtonDisabledBackground");
            Brush("disabled border", chrome.BorderBrush, "NativeFlatButtonDisabledBorder");
            Brush("disabled caption", Part<ContentPresenter>(button, "PART_ContentPresenter").Foreground, DisabledForeground);
        });
    }

    private void Focus(Control control, Action check)
    {
        // Selection and text notifications can hide a filter or disable a dependent edit mid-audit.
        using IDisposable available = MakeAvailable(control);
        control.Focus(NavigationMethod.Tab);
        Layout();
        Require(control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.IsKeyboardFocusWithin, $"focused {control.GetType().Name}");
        check();
        host.FocusManager?.Focus(null);
        Layout();
        Require(!control.IsKeyboardFocusWithin, "unfocused");
    }

    private void Hover(Control control, Action checkHover, Action checkPressed)
    {
        IPseudoClasses classes = control.Classes;
        classes.Set(PointerOver, true);
        Layout();
        Require(classes.Contains(PointerOver), "hover");
        checkHover();
        classes.Set(Pressed, true);
        Layout();
        Require(classes.Contains(Pressed), "pressed");
        checkPressed();
        classes.Set(Pressed, false);
        classes.Set(PointerOver, false);
        Layout();
    }

    private void ToolbarHover(Button button, Action checkHover, Action checkPressed)
    {
        // ToolStrip records PointerEntered separately from the button's :pointerover pseudo-class.
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        button.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, button, pointer, host, default, 0, new(), KeyModifiers.None));
        try
        {
            Hover(button, checkHover, checkPressed);
        }
        finally
        {
            button.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent, button, pointer, host, default, 1, new(), KeyModifiers.None));
        }
    }

    private void InputState(TemplatedControl input, string background)
    {
        Brush("enabled", input.Background, background);
        Brush("foreground", input.Foreground, WindowText);
        if (input is ComboBox combo)
        {
            Border chrome = Part<Border>(combo, "Background");
            Brush("normal border", chrome.BorderBrush, combo.IsEditable ? "NativeEditBorder" : "ControlBorder");
            Hover(combo, () => Brush("hover border", chrome.BorderBrush, Highlight), () => Brush("pressed border", chrome.BorderBrush, Highlight));
        }

        Hover(input, () => Brush("hover", input.Background, background), () => Brush("pressed", input.Background, background));
        Control focusTarget = input is ComboBox { IsEditable: true }
            ? Part<TextBox>(input, "PART_EditableTextBox")
            : input;
        Focus(focusTarget, () =>
        {
            Brush("focus", input.Foreground, WindowText);
            if (input is ComboBox selector)
            {
                Brush("focus border", selector.BorderBrush, selector.IsEditable ? Highlight : "ControlBorder");
                Brush("painted focus border", Part<Border>(selector, "Background").BorderBrush, selector.IsEditable ? "NativeComboFocusBorder" : "ControlBorder");
            }
        });
        Disable(input, () =>
        {
            Brush("disabled", input.Background, ControlBackground);
            Brush("disabled foreground", input.Foreground, DisabledForeground);
        });
    }

    private void Layout()
    {
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
    }

    private IDisposable MakeAvailable(Control control)
    {
        if (control.IsEffectivelyVisible && control.IsEffectivelyEnabled)
        {
            return Disposable.Empty;
        }

        Control[] ancestors = [.. control.GetVisualAncestors().OfType<Control>().Prepend(control)];
        Control[] hidden = [.. ancestors.Where(item => !item.IsVisible)];
        Control[] disabled = [.. ancestors.Where(item => !item.IsEnabled)];
        IDisposable restore = Disposable.Create(() =>
        {
            foreach (Control ancestor in disabled.Reverse())
            {
                ancestor.SetCurrentValue(InputElement.IsEnabledProperty, false);
            }

            foreach (Control ancestor in hidden.Reverse())
            {
                ancestor.SetCurrentValue(Visual.IsVisibleProperty, false);
            }

            Layout();
        });

        try
        {
            foreach (Control ancestor in hidden)
            {
                ancestor.SetCurrentValue(Visual.IsVisibleProperty, true);
            }

            foreach (Control ancestor in disabled)
            {
                ancestor.SetCurrentValue(InputElement.IsEnabledProperty, true);
            }

            Layout();
            return restore;
        }
        catch
        {
            restore.Dispose();
            throw;
        }
    }

    private void Link(HyperlinkButton link)
    {
        ContentPresenter caption = Part<ContentPresenter>(link, "PART_ContentPresenter");
        Brush("enabled", caption.Foreground, "NativeLinkForeground");
        Hover(link,
            () => Brush("hover", caption.Foreground, "NativeLinkForeground"),
            () => Brush("pressed", caption.Foreground, "NativeLinkActive"));
        Focus(link, () =>
        {
            Brush("focused", caption.Foreground, "NativeLinkForeground");
            VerifyFocusCue();
        });
        Disable(link, () => Brush("disabled", caption.Foreground, DisabledForeground));
    }

    private void ListState(ItemsControl list)
    {
        string role = list is TabControl ? ControlForeground : WindowText;
        Brush("enabled", list.Foreground, role);
        Hover(list, () => Brush("hover", list.Foreground, role), () => Brush("pressed", list.Foreground, role));
        if (list.Focusable)
        {
            Focus(list, () => Brush("focused", list.Foreground, role));
        }

        Disable(list, () => Brush("disabled", list.Foreground, DisabledForeground));
    }

    private void NativeTreeParts(TreeViewItem item)
    {
        // The template focus target and chevron belong to this row. Selection must never paint its hierarchy lines.
        Border frame = Part<Border>(item, "PART_LayoutRoot");
        NativeTreeExpander toggle = Part<NativeTreeExpander>(item, "PART_ExpandCollapseChevron");
        Require(frame.TemplatedParent == item && toggle.TemplatedParent == item, "tree template ownership");
        Require(toggle.IsChecked == item.IsExpanded, "expansion indicator");
        Brush("tree frame", frame.Background, "Transparent");
        Focus(item, () => Brush("tree focus frame", frame.Background, "Transparent"));
        Hover(frame, () => Brush("tree hover frame", frame.Background, "Transparent"),
            () => Brush("tree pressed frame", frame.Background, "Transparent"));
        if (toggle.IsEffectivelyVisible && item.ItemCount > 0)
        {
            Hover(toggle, () => Brush("chevron hover", frame.Background, "Transparent"),
                () => Brush("chevron pressed", frame.Background, "Transparent"));
        }

        Disable(item, () =>
        {
            Require(!toggle.IsEffectivelyEnabled && !frame.IsEffectivelyEnabled, "disabled tree parts");
            Brush("tree disabled frame", frame.Background, "Transparent");
        });
        _measuredItems.Add(frame);
        _measuredItems.Add(toggle);
    }

    private void Require(bool condition, string expectation)
    {
        if (!condition)
        {
            Fail($"did not enter {expectation}");
        }
    }

    private void Select(SelectingItemsControl list)
    {
        int original = list.SelectedIndex;
        bool populate = list is ComboBox or ListBox && list.ItemCount == 0;
        System.Collections.IEnumerable? source = list.ItemsSource;
        try
        {
            if (populate)
            {
                // Supply real containers to an empty typed list without fabricating a domain object for its row template.
                object[] sample = list switch
                {
                    ComboBox { IsEditable: true } => ["A", "B"],
                    ComboBox => [new ComboBoxItem { Content = "A" }, new ComboBoxItem { Content = "B" }],
                    _ => [new ListBoxItem { Content = "A" }, new ListBoxItem { Content = "B" }],
                };
                list.SetCurrentValue(ItemsControl.ItemsSourceProperty, sample);
                Layout();
            }

            if (list is ComboBox combo)
            {
                // Match the native press route. Opening while another control owns focus lets light-dismiss
                // close the two-way popup during layout before its containers can be measured.
                combo.Focus(NavigationMethod.Pointer);
                Layout();
                combo.SetCurrentValue(ComboBox.IsDropDownOpenProperty, true);
                Layout();
                Require(combo.IsDropDownOpen, "expanded");
            }
            else
            {
                Require(HasExtent(list), "measurable list");
                ListState(list);
            }

            int count = list.ItemCount;
            if (count == 0)
            {
                Fail("no realized selection items");
            }

            for (int index = 0; index < count; index++)
            {
                // A search results list closes on focus loss between items.
                using IDisposable available = MakeAvailable(list);
                if (list.ContainerFromIndex(index) is null)
                {
                    list.ScrollIntoView(index);
                    Layout();
                }

                if (list.ContainerFromIndex(index) is not { } item)
                {
                    Fail($"item {index} of {count} not realized");
                    break;
                }

                list.SelectedIndex = index;
                Layout();
                Require(list.IndexFromContainer(item) == index && item.Classes.Contains(":selected"), $"selected item {index}");
                if (item is TabItem)
                {
                    Border tab = Part<Border>(item, "PART_LayoutRoot");
                    Brush("selected tab", tab.Background, "NativeTabSelectedBackground");
                    Hover(item,
                        () => Brush("tab hover", tab.Background, "NativeTabSelectedBackground"),
                        () => Brush("tab pressed", tab.Background, "NativeTabSelectedBackground"));
                    Focus(item, () => Brush("focused tab", tab.Background, "NativeTabSelectedBackground"));
                    Disable(item, () => Brush("disabled tab", Part<ContentPresenter>(item, "PART_ContentPresenter").Foreground, DisabledForeground));
                    if (list.ItemCount > 1)
                    {
                        list.SelectedIndex = (index + 1) % list.ItemCount;
                        Layout();
                        Brush("unselected tab", tab.Background, "NativeTabUnselectedBackground");
                    }
                    else
                    {
                        Fail("no alternate tab");
                    }
                }
                else
                {
                    SelectedItem(item, list);
                    ContentPresenter caption = Part<ContentPresenter>(item, "PART_ContentPresenter");
                    list.SelectedIndex = -1;
                    Layout();
                    Brush("unselected foreground", caption.Foreground, WindowText);
                }

                Require(!item.Classes.Contains(":selected"), "unselected");
                _measuredItems.Add(item);
            }
        }
        finally
        {
            if (list is ComboBox combo)
            {
                combo.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
                Layout();
                Require(!combo.IsDropDownOpen, "collapsed");
            }

            list.SelectedIndex = original;
            if (populate)
            {
                list.SetCurrentValue(ItemsControl.ItemsSourceProperty, source);
                Layout();
            }
        }
    }

    private void SelectedItem(Control item, SelectingItemsControl? list = null)
    {
        ComboBox? owner = list as ComboBox;
        bool grid = list?.Classes.Contains("gitextensions-data-grid-rows") == true;
        bool nativeList = list?.Classes.Contains("gitextensions-native-list-items") == true;
        bool suggestions = list?.Classes.Contains("gitextensions-directory-suggestions") == true;
        bool standard = list?.Classes.Contains("gitextensions-native-list-box-selection") == true;
        TreeView? ownerTree = item is TreeViewItem ? item.FindAncestorOfType<TreeView>() : null;
        bool nativeTree = ownerTree?.Classes.Contains("gitextensions-native-tree") == true;
        bool explorer = ownerTree?.Classes.Contains("gitextensions-explorer-tree") == true;
        (string active, string inactive, string foreground) = item switch
        {
            ComboBoxItem => (Highlight, Highlight, "HighlightForeground"),
            TreeViewItem when explorer => ("NativeTreeSelectionBackground",
                ownerTree!.Classes.Contains("gitextensions-hide-tree-selection") ? "Transparent" : "NativeTreeInactiveSelectionBackground",
                "NativeTreeSelectionForeground"),
            TreeViewItem when nativeTree => (Highlight, "InactiveSelectionBackground", "FileStatusSelectionForeground"),
            _ when list?.Classes.Contains("revision-grid") == true => ("DataGridViewSelectionBackground", "InactiveSelectionBackground", "RevisionSelectedSubject"),
            _ when suggestions => ("NativeEditSelectionBackground", "NativeEditSelectionBackground", "NativeEditSelectionForeground"),
            _ when nativeList => ("NativeListSelectionBackground", "NativeListInactiveSelectionBackground", WindowText),
            _ when standard => ("NativeListBoxSelectionBackground", "NativeListBoxSelectionBackground", "NativeListBoxSelectionForeground"),
            _ when grid => ("DataGridViewSelectionBackground", "DataGridViewSelectionBackground", "NativeSelectionForeground"),
            _ => ("NativeSelectionBackground", "InactiveSelectionBackground", "NativeSelectionForeground"),
        };
        ContentPresenter caption = Part<ContentPresenter>(item,
            item is TreeViewItem ? "PART_HeaderPresenter" : "PART_ContentPresenter");
        Border? tree = explorer ? Part<Border>(item, "PART_NativeSelectionBorder")
            : item is TreeViewItem && !nativeTree ? Part<Border>(item, "PART_LayoutRoot") : null;
        Require(item.Classes.Contains(":selected"), "selected");
        // A ComboBox keeps keyboard focus in its edit while the popup highlights the item.
        Control target = owner is { IsEditable: true } ? Part<TextBox>(owner, "PART_EditableTextBox") : owner ?? item;
        Focus(target, () =>
        {
            Require(item.IsEffectivelyVisible && item.Bounds.Height > 0, "visible selection");
            Brush("selected foreground", caption.Foreground, foreground);
            Brush("selected background", tree?.Background ?? caption.Background, active);
            Hover(item,
                () => Brush("selected hover", tree?.Background ?? caption.Background, active),
                () => Brush("selected pressed", tree?.Background ?? caption.Background, active));
        });
        Brush("inactive selection", tree?.Background ?? caption.Background, inactive);
        Disable(item, () => Brush("disabled item", caption.Foreground, DisabledForeground));
    }

    private void ScrollButton(RepeatButton button)
    {
        ContentPresenter presenter = Part<ContentPresenter>(button, "PART_ContentPresenter");
        PathIcon arrow = button.GetVisualDescendants().OfType<PathIcon>().Single();
        Check("enabled");
        Hover(button, () => Check("hover"), () => Check("pressed"));
        Disable(button, () => Check("disabled"));
        return;

        void Check(string state)
        {
            Brush(state, presenter.Background, "Transparent");
            Brush($"{state} border", presenter.BorderBrush, "Transparent");
            Brush($"{state} arrow", arrow.Foreground, "NativeScrollBarThumb");
        }
    }

    private void SplitButtonState(SplitButton split)
    {
        Button primary = Part<Button>(split, "PART_PrimaryButton");
        Button secondary = Part<Button>(split, "PART_SecondaryButton");
        Brush("enabled", split.Foreground, ControlForeground);
        Require(primary.IsEffectivelyEnabled && secondary.IsEffectivelyEnabled, "enabled parts");
        if (split.Focusable)
        {
            Focus(split, () => Brush("focused", split.Foreground, ControlForeground));
        }

        if (split.Classes.Contains("gitextensions-toolbar-button"))
        {
            Hover(split, () =>
            {
                Brush("hover primary", Part<ContentPresenter>(primary, "PART_ContentPresenter").Background, "ToolStripPointerOverBackground");
                Brush("hover arrow", Part<ContentPresenter>(secondary, "PART_ContentPresenter").Background, "ToolStripPointerOverBackground");
            }, () => Brush("pressed", split.BorderBrush, Highlight));
        }

        Disable(split, () =>
        {
            Require(!primary.IsEffectivelyEnabled && !secondary.IsEffectivelyEnabled, "disabled parts");
            Brush("disabled primary", Part<ContentPresenter>(primary, "PART_ContentPresenter").Foreground, DisabledForeground);
            Brush("disabled arrow", Part<ContentPresenter>(secondary, "PART_ContentPresenter").Foreground, DisabledForeground);
        });
    }

    private void ScrollPage(RepeatButton page, ScrollBar bar)
    {
        // The page targets are transparent hit areas on the shared track.
        Rectangle track = Part<Rectangle>(bar, "TrackRect");
        Check("enabled");
        Hover(page, () => Check("hover"), () => Check("pressed"));
        Disable(page, () => Check("disabled"));
        return;

        void Check(string state)
        {
            Brush(state, track.Fill, "NativeScrollBarBackground");
            Brush($"{state} page", page.GetVisualDescendants().OfType<Border>().First().Background, "Transparent");
        }
    }

    private void SpinnerState(GitUI.UserControls.WaitSpinner spinner)
    {
        Check("enabled");
        Hover(spinner, () => Check("hover"), () => Check("pressed"));
        Focus(spinner, () => Check("focused"));
        Check("unfocused");
        Disable(spinner, () => Check("disabled"));
        return;

        void Check(string state)
        {
            DrawingGroup drawing = new();
            using (DrawingContext context = drawing.Open())
            {
                spinner.Render(context);
            }

            // WinForms draws the same ControlDarkDark ramp in every input state.
            ISolidColorBrush[] dots = [.. drawing.Children.OfType<GeometryDrawing>().Select(item => (ISolidColorBrush)item.Brush!)];
            Require(dots.Length == 11 && dots.Any(dot => dot.Color.A > 0), "visible spinner");
            foreach (ISolidColorBrush dot in dots)
            {
                Brush(state, new SolidColorBrush(Color.FromRgb(dot.Color.R, dot.Color.G, dot.Color.B)), "KnownColorControlDarkDark");
            }
        }
    }

    private void SpinnerButton(RepeatButton spinner)
    {
        Border chrome = Part<Border>(spinner, "PART_SpinnerChrome");
        PathIcon arrow = (PathIcon)spinner.Content!;
        Brush("enabled arrow", arrow.Foreground, WindowText);
        Brush("enabled", chrome.Background, "Transparent");
        Hover(spinner,
            () => Brush("hover", chrome.Background, "ControlPointerOverBackground"),
            () => Brush("pressed", chrome.Background, "ControlPressedBackground"));
        Disable(spinner, () =>
        {
            Brush("disabled", chrome.Background, "Transparent");
            Brush("disabled arrow", arrow.Foreground, DisabledForeground);
        });
    }

    private void TextState(TextBox text)
    {
        bool readOnly = text.IsReadOnly;
        try
        {
            text.SetCurrentValue(TextBox.IsReadOnlyProperty, false);
            Layout();
            Border border = Part<Border>(text, "PART_BorderElement");
            bool embedded = text.TemplatedParent is ComboBox or NumericUpDown;
            bool transparent = embedded || text.Classes.Contains("gitextensions-borderless-readonly") || text.Classes.Contains("gitextensions-search-fixed-single");
            bool cleanup = text.Classes.Contains("gitextensions-cleanup-preview");
            string background = transparent ? "Transparent" : cleanup ? "CleanupPreviewBackground" : TextBackground;
            Require(!text.IsReadOnly, "editable");
            Brush("editable", border.Background, background);
            string foreground = text.Classes.Contains("gitextensions-hotkey-assigned") ? "HotkeyAssignedForeground" : WindowText;
            Brush("enabled", text.Foreground, foreground);
            Brush("edit content", Part<TextPresenter>(text, "PART_TextPresenter").Foreground, foreground);
            int start = text.SelectionStart;
            int end = text.SelectionEnd;
            string? original = text.Text;
            try
            {
                if (string.IsNullOrEmpty(original))
                {
                    text.SetCurrentValue(TextBox.TextProperty, "1");
                }

                text.SelectAll();
                Layout();
                Require(text.SelectionStart != text.SelectionEnd, "text selected");
                Brush("selection", text.SelectionBrush, "NativeEditSelectionBackground");
                Brush("selection foreground", text.SelectionForegroundBrush, "NativeEditSelectionForeground");
                text.SelectionStart = text.SelectionEnd;
                Layout();
                Require(text.SelectionStart == text.SelectionEnd, "text unselected");
            }
            finally
            {
                text.SetCurrentValue(TextBox.TextProperty, original);
                text.SelectionStart = start;
                text.SelectionEnd = end;
            }

            Hover(text, () => Brush("hover", text.BorderBrush, Highlight), () => Brush("pressed", text.BorderBrush, Highlight));
            Focus(text, () =>
            {
                Brush("focus", text.BorderBrush, Highlight);
                Brush("focus fill", border.Background, background);
                if (text.TemplatedParent is NumericUpDown)
                {
                    Brush("embedded focus rim", border.BorderBrush, "Transparent");
                }
                else if (!embedded && text.BorderThickness != default)
                {
                    Brush("focus rim", border.BorderBrush, "NativeEditFocusBorder");
                    Brush("focus underline", (border.Child as Border)?.Background, "NativeEditFocusUnderline");
                }
            });
            Brush("unfocused", text.BorderBrush, text.TemplatedParent is NumericUpDown ? "Transparent" : "ControlBorder");
            text.SetCurrentValue(TextBox.IsReadOnlyProperty, true);
            Layout();
            Require(text.IsReadOnly, "read only");
            Brush("read only", border.Background, cleanup ? "CleanupPreviewBackground" : transparent ? "Transparent"
                : text.Classes.Contains("gitextensions-native-readonly-edit") ? "NativeDisabledEditBackground"
                : text.Classes.Contains("plugin-setting-text") ? "SettingReadOnlyBackground" : "ReadOnlyTextInputBackground");
            text.SetCurrentValue(TextBox.IsReadOnlyProperty, false);
            Disable(text, () =>
            {
                Brush("disabled foreground", text.Foreground, DisabledForeground);
                Brush("disabled background", border.Background, cleanup ? "CleanupPreviewBackground" : transparent ? "Transparent"
                    : text.Classes.Contains("gitextensions-native-disabled-text") ? "NativeButtonDisabledBackground"
                    : text.Classes.Contains("gitextensions-native-disabled-edit") ? "NativeDisabledEditBackground" : ControlBackground);
            });
        }
        finally
        {
            text.SetCurrentValue(TextBox.IsReadOnlyProperty, readOnly);
        }
    }

    private void SelectableTextState(XhtmlTextBlock block)
    {
        int start = block.SelectionStart;
        int end = block.SelectionEnd;
        bool empty = string.IsNullOrEmpty(block.Text) && block.GetPlainText().Length == 0;
        try
        {
            if (empty)
            {
                block.SetXHTMLText("Revision");
                Layout();
            }

            Brush("enabled", block.Foreground, WindowText);
            Hover(block, () => Brush("hover", block.Foreground, WindowText), () => Brush("pressed", block.Foreground, WindowText));
            block.SelectAll();
            Require(block.SelectionStart != block.SelectionEnd, "text selected");
            Focus(block, () =>
            {
                Brush("selected", block.SelectionBrush, "NativeEditSelectionBackground");
                Brush("selected text", block.SelectionForegroundBrush, "NativeEditSelectionForeground");
            });
            block.SelectionEnd = block.SelectionStart;
            Require(block.SelectionStart == block.SelectionEnd, "text unselected");
            Disable(block, () => Brush("disabled", block.Foreground, DisabledForeground));
        }
        finally
        {
            if (empty)
            {
                block.Clear();
            }

            block.SelectionStart = start;
            block.SelectionEnd = end;
        }
    }

    private void Toggle(ToggleButton toggle)
    {
        bool? original = toggle.IsChecked;
        try
        {
            Border indicator = Part<Border>(toggle, "PART_Indicator");
            bool?[] states = toggle.IsThreeState ? [false, true, null] : [false, true];
            foreach (bool? value in states)
            {
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, value);
                Layout();
                Require(toggle.IsChecked == value, $"checked={value}");
                bool marked = value != false;
                Brush("indicator", indicator.Background, marked ? "NativeToggleSelected" : ControlBackground);
                Brush("border", indicator.BorderBrush, marked ? "NativeToggleSelected" : "NativeToggleBorder");
                Brush("caption", toggle.Foreground, ControlForeground);
                if (toggle is CheckBox)
                {
                    Require(Part<PathShape>(toggle, "PART_CheckGlyph").IsVisible == (value == true), "check glyph");
                    Require(Part<Border>(toggle, "PART_IndeterminateGlyph").IsVisible == (value is null), "indeterminate glyph");
                }
                else
                {
                    Require(Part<Ellipse>(toggle, "PART_CheckedGlyph").IsVisible == marked, "radio glyph");
                }

                if (marked)
                {
                    Brush("marked glyph", Glyph(), "HighlightForeground");
                }

                Hover(toggle,
                    () => Brush("hover", indicator.Background, marked ? "NativeToggleSelectedHover" : "NativeToggleHover"),
                    () => Brush("pressed", indicator.Background, marked ? "NativeToggleSelectedPressed" : "NativeTogglePressed"));
                Focus(toggle, () =>
                {
                    Brush("focus", indicator.Background, marked ? "NativeToggleSelected" : ControlBackground);
                    VerifyFocusCue();
                });
                Disable(toggle, () =>
                {
                    if (marked)
                    {
                        Brush("disabled glyph", Glyph(), toggle is RadioButton ? "NativeRadioInactiveCenter" : "NativeToggleDisabledGlyph");
                    }

                    Brush("disabled caption", toggle.Foreground, "NativeToggleDisabledText");
                    Brush("disabled indicator", indicator.Background, marked ? "NativeToggleDisabledFill"
                        : toggle is RadioButton ? "NativeRadioUncheckedDisabled" : ControlBackground);
                });

                IBrush? Glyph() => toggle is RadioButton ? Part<Ellipse>(toggle, "PART_CheckedGlyph").Fill
                    : value is null ? Part<Border>(toggle, "PART_IndeterminateGlyph").Background : Part<PathShape>(toggle, "PART_CheckGlyph").Stroke;
            }
        }
        finally
        {
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, original);
        }
    }

    private void ToolStripButtonState(Button button, NativeToolStripButtonChrome chrome)
    {
        ContentPresenter caption = Part<ContentPresenter>(button, "PART_ContentPresenter");
        Brush("enabled", caption.Background, "Transparent");
        string foreground = button.Classes.Contains("filestatus-toolbar-item") ? button.Name switch
        {
            "btnUnequalChange" => "FileFilterRemoved",
            "btnOnlyB" => "FileFilterRenamed",
            "btnOnlyA" => "FileFilterModified",
            "btnSameChange" => "FileFilterAdded",
            _ => ControlForeground,
        } : ControlForeground;
        Brush("caption", caption.Foreground, foreground);
        if (button.Focusable)
        {
            Focus(button, () =>
            {
                Require(chrome.IsSelected, "toolbar keyboard selection");
                Brush("focused", chrome.SelectedBrush, "NativeToolStripButtonSelected");
            });
        }

        ToolbarHover(button, () =>
        {
            Require(chrome.IsSelected, "toolbar hover");
            Brush("hover", chrome.SelectedBrush, "NativeToolStripButtonSelected");
            Brush("hover border", chrome.BorderBrush, "NativeToolStripButtonBorder");
        }, () =>
        {
            Require(chrome.IsPressed, "toolbar pressed");
            Brush("pressed", chrome.PressedBrush, "NativeToolStripButtonPressed");
        });

        Require(!chrome.IsSelected, "toolbar unselected");
        Disable(button, () =>
        {
            Require(!chrome.IsSelected && !chrome.IsEffectivelyEnabled, "toolbar disabled");
            Brush("disabled", caption.Foreground, DisabledForeground);
        });
    }

    private void ToggleButtonState(ToggleButton toggle)
    {
        bool? original = toggle.IsChecked;
        try
        {
            if (toggle.GetVisualDescendants().OfType<NativeToolStripButtonChrome>().FirstOrDefault(c => c.TemplatedParent == toggle) is { } chrome)
            {
                foreach (bool value in new[] { false, true })
                {
                    toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, value);
                    Layout();
                    Require(toggle.IsChecked == value && chrome.IsChecked == value, $"toolbar checked={value}");
                    Brush(value ? "checked" : "unchecked", chrome.CheckedBrush, "ToolStripCheckedBackground");
                    ToolStripButtonState(toggle, chrome);
                }

                return;
            }

            ContentPresenter presenter = Part<ContentPresenter>(toggle, "PART_ContentPresenter");
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            Layout();
            Brush("unchecked", presenter.Background, ControlBackground);
            Hover(toggle,
                () => Brush("hover", presenter.Background, "ControlPointerOverBackground"),
                () => Brush("pressed", presenter.Background, "ControlPressedBackground"));
            Focus(toggle, VerifyFocusCue);
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Layout();
            Brush("checked", presenter.Background, "ControlPressedBackground");
            Disable(toggle, () => Brush("disabled", toggle.Foreground, DisabledForeground));
        }
        finally
        {
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, original);
        }
    }

    private void TreeState(TreeView tree)
    {
        if (tree.ItemCount != 0)
        {
            Require(tree.GetRealizedContainers().Any(), "realized tree nodes");
            return;
        }

        System.Collections.IEnumerable? source = tree.ItemsSource;
        TreeViewItem parent = new() { Header = "Root", Items = { new TreeViewItem { Header = "Child" } } };
        try
        {
            tree.SetCurrentValue(ItemsControl.ItemsSourceProperty, new[] { parent });
            Layout();
            Require(parent.IsEffectivelyVisible && parent.Bounds.Height > 0, "realized tree nodes");
            Exercise(parent);
        }
        finally
        {
            tree.SetCurrentValue(ItemsControl.ItemsSourceProperty, source);
            Layout();
        }
    }

    private void VerifyFocusCue()
    {
        WinFormsFocusAdorner? focus = host.GetVisualDescendants().OfType<WinFormsFocusAdorner>().FirstOrDefault(cue => cue.IsEffectivelyVisible);
        Brush("keyboard focus cue", focus?.Stroke, WindowText);
    }
}
