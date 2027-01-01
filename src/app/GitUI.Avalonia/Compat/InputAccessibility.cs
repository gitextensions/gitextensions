using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Diagnostics;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitExtensions.Extensibility.Translations;

namespace GitUI.Compat;

internal readonly record struct InputControlMetadata(
    string FieldName,
    int? TabIndex,
    bool? IsTabStop,
    string? AccessibleName);

// parity-scaffolding: Identifies the original Designer control kind without introducing a
// System.Windows.Forms dependency into the portable capture and accessibility assembly.
internal readonly record struct SourceControlMetadata(string FieldName, string SourceType);

internal readonly record struct DesignerDpiMetadata(decimal Horizontal, decimal Vertical);

// parity-scaffolding: Preserves Designer layout semantics in cross-framework capture trees;
// rendered bounds and colors remain measured from the native Avalonia controls.
internal readonly record struct DesignerLayoutMetadata(
    string FieldName,
    IReadOnlyList<string>? Anchor,
    string? Dock,
    bool? AutoSize,
    Thickness? Margin,
    Thickness? Padding,
    string? Alignment,
    string? BorderStyle,
    string? FlatStyle,
    bool HasExplicitForeground,
    bool HasExplicitBackground);

internal static class InputAccessibility
{
    private static readonly object InitializedMarker = new();
    private static readonly ConditionalWeakTable<Control, object> InitializedHosts = new();
    private static readonly ConditionalWeakTable<MenuItem, object> MenuCueHosts = new();
    private static readonly ConditionalWeakTable<TopLevel, object> ShiftContextMenuPresses = new();

    static InputAccessibility()
    {
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>(HandleShiftContextMenuPress, RoutingStrategies.Bubble);
        InputElement.KeyUpEvent.AddClassHandler<TopLevel>(HandleShiftContextMenuRelease, RoutingStrategies.Tunnel, handledEventsToo: true);

        // WinForms gives the editable child the same label as the combo that owns it.
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<ComboBox>((comboBox, e) =>
        {
            if (comboBox.IsEditable && AutomationProperties.GetLabeledBy(comboBox) is Label
                && e.NameScope.Find<TextBox>("PART_EditableTextBox") is { } editor
                && !editor.IsSet(AutomationProperties.NameProperty))
            {
                editor[!AutomationProperties.NameProperty] = comboBox[!AutomationProperties.NameProperty];
            }
        });

        TemplatedControl.TemplateAppliedEvent.AddClassHandler<MenuItem>((menuItem, _) =>
        {
            if (MenuCueHosts.TryAdd(menuItem, InitializedMarker))
            {
                menuItem.AttachedToVisualTree += (_, _) =>
                    Dispatcher.UIThread.Post(() => ShowMenuAccessKeys(menuItem), DispatcherPriority.Loaded);
            }

            // Avalonia follows the platform keyboard-cue setting; desktop Git Extensions menus
            // keep mnemonic underlines visible so their keyboard routes remain discoverable.
            Dispatcher.UIThread.Post(() => ShowMenuAccessKeys(menuItem), DispatcherPriority.Loaded);
        });

        // Retained popup visuals reattach without applying their templates again.
        MenuBase.OpenedEvent.AddClassHandler<MenuBase>((menu, _) =>
            Dispatcher.UIThread.Post(() => ShowMenuItemAccessKeys(menu), DispatcherPriority.Loaded));
        MenuItem.SubmenuOpenedEvent.AddClassHandler<MenuItem>((item, e) =>
        {
            if (ReferenceEquals(e.Source, item))
            {
                Dispatcher.UIThread.Post(() => ShowMenuItemAccessKeys(item), DispatcherPriority.Loaded);
            }
        });
    }

    private static void ShowMenuAccessKeys(MenuItem menuItem)
    {
        foreach (AccessText accessText in menuItem.GetVisualDescendants().OfType<AccessText>())
        {
            accessText.ShowAccessKey = true;
        }
    }

    private static void ShowMenuItemAccessKeys(ItemsControl owner)
    {
        foreach (MenuItem item in owner.Items.OfType<MenuItem>())
        {
            ShowMenuAccessKeys(item);
        }
    }

    /// <summary>
    ///  Finds the first enabled Designer tab stop, comparing indices only among siblings.
    /// </summary>
    internal static InputElement? FindFirstTabStop(InputElement client)
    {
        TopLevel? window = TopLevel.GetTopLevel(client);
        return FirstIn(client);

        InputElement? FirstIn(InputElement parent)
        {
            foreach (InputElement child in Children(parent).OrderBy(item => item.TabIndex))
            {
                // Editable combos delegate their tab stop to the template edit.
                if (child.Focusable && (KeyboardNavigation.GetIsTabStop(child)
                    || (child is ComboBox { IsEditable: true } && child.GetDiagnostic(KeyboardNavigation.IsTabStopProperty).Priority != BindingPriority.LocalValue)))
                {
                    return child;
                }

                if (FirstIn(child) is { } nested)
                {
                    return nested;
                }
            }

            return null;
        }

        IEnumerable<InputElement> Children(InputElement parent)
        {
            foreach (InputElement child in parent.GetLogicalChildren().OfType<InputElement>())
            {
                // MenuStrip and its titles enter through menu activation, never through the form's first tab stop.
                if (child is Menu || !child.IsEffectivelyVisible || !child.IsEffectivelyEnabled || TopLevel.GetTopLevel(child) != window)
                {
                    continue;
                }

                if (child.IsSet(InputElement.TabIndexProperty))
                {
                    yield return child;
                }
                else if (child is not UserControl)
                {
                    // AXAML-only layout wrappers have no corresponding WinForms tab scope.
                    foreach (InputElement nested in Children(child))
                    {
                        yield return nested;
                    }
                }
            }
        }
    }

    internal static void Apply(Control host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!InitializedHosts.TryAdd(host, InitializedMarker))
        {
            return;
        }

        Dictionary<string, Control> fields = TranslationUtils.GetObjFields(host, "$this")
            .Where(field => field.Item is Control)
            .GroupBy(field => field.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (Control)group.First().Item,
                StringComparer.Ordinal);
        if (WinFormsInputMetadata.ByType.TryGetValue(host.GetType().FullName ?? host.GetType().Name, out IReadOnlyList<InputControlMetadata>? metadata))
        {
            foreach (InputControlMetadata item in metadata)
            {
                Control? control = fields.GetValueOrDefault(item.FieldName)
                    ?? host.FindControl<Control>(item.FieldName);
                if (control is null)
                {
                    continue;
                }

                if (item.TabIndex is int tabIndex)
                {
                    KeyboardNavigation.SetTabIndex(control, tabIndex);

                    // WinForms compares TabIndex among siblings. Keep nested Designer indices
                    // local so the editable child of a composite cannot jump ahead of its parent.
                    if (control is Panel or HeaderedContentControl or UserControl
                        && !control.IsSet(KeyboardNavigation.TabNavigationProperty))
                    {
                        KeyboardNavigation.SetTabNavigation(control, KeyboardNavigationMode.Local);
                    }
                }

                if (item.IsTabStop is bool isTabStop && control is not RadioButton)
                {
                    KeyboardNavigation.SetIsTabStop(control, isTabStop);
                }

                if (!string.IsNullOrWhiteSpace(item.AccessibleName))
                {
                    AutomationProperties.SetName(control, item.AccessibleName);
                }
            }
        }

        foreach (RadioButton radioButton in fields.Values.OfType<RadioButton>().Distinct())
        {
            ApplyRadioButtonTabStop(radioButton);
            radioButton.AddHandler(InputElement.KeyDownEvent, HandleRadioButtonKey, RoutingStrategies.Tunnel);
            radioButton.IsCheckedChanged += (_, _) => ApplyRadioButtonTabStop(radioButton);
        }

        // Associate the mnemonic target with its translated label before generating a fallback name.
        IReadOnlyCollection<Control> controls = EnumerateControls(host, fields);
        foreach (Label label in controls.OfType<Label>())
        {
            if (label.Target is Control target && target is TextBox { AcceptsReturn: false } or (ComboBox and not ToolbarComboBox)
                && AutomationProperties.GetLabeledBy(target) is null && string.IsNullOrWhiteSpace(AutomationProperties.GetName(target)))
            {
                AutomationProperties.SetLabeledBy(target, label);
            }
        }

        foreach (Control control in controls)
        {
            ApplyAutomationProperties(control);
        }

        // Supply missing platform gestures on release. Shift+F10 has its own source press route.
        host.AddHandler(InputElement.KeyUpEvent, HandleContextMenuKey, RoutingStrategies.Bubble);
    }

    private static void ApplyRadioButtonTabStop(RadioButton radioButton)
        => KeyboardNavigation.SetIsTabStop(radioButton, radioButton.IsChecked == true);

    internal static void SelectAdjacentTab(this TabControl tabControl, bool forward)
    {
        TabItem[] tabs = [.. tabControl.Items.OfType<TabItem>().Where(tab => tab.IsVisible)];
        if (tabs.Length == 0)
        {
            return;
        }

        int selectedIndex = Array.IndexOf(tabs, tabControl.SelectedItem);
        if (selectedIndex < 0)
        {
            selectedIndex = forward ? -1 : 0;
        }

        IFocusManager? focusManager = TopLevel.GetTopLevel(tabControl)?.FocusManager;
        IInputElement? previousFocus = tabControl.IsKeyboardFocusWithin ? focusManager?.GetFocusedElement() : null;
        int offset = forward ? 1 : -1;
        TabItem next = tabs[(selectedIndex + offset + tabs.Length) % tabs.Length];
        tabControl.SelectedItem = next;

        // WinForms retains focus on the tab pane when selection replaces the focused page.
        if (previousFocus is not null
            && (!tabControl.IsKeyboardFocusWithin || ReferenceEquals(focusManager?.GetFocusedElement(), previousFocus)))
        {
            next.Focus(NavigationMethod.Directional);
        }
    }

    private static void HandleRadioButtonKey(object? sender, KeyEventArgs e)
    {
        // WinForms arrow navigation includes unchecked radio siblings before the next enabled field.
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)
            || sender is not RadioButton { Parent: { } parent } button)
        {
            return;
        }

        InputElement[] siblings = [.. parent.GetLogicalChildren().OfType<InputElement>()
            .Where(item => item is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
            .OrderBy(item => item.TabIndex)];
        int index = Array.IndexOf(siblings, button);
        if (index < 0 || siblings.Length < 2)
        {
            return;
        }

        int step = e.Key is Key.Down or Key.Right ? 1 : -1;
        InputElement next = siblings[(index + step + siblings.Length) % siblings.Length];
        e.Handled = next.Focus(NavigationMethod.Directional);
        if (e.Handled && next is RadioButton radioButton)
        {
            radioButton.IsChecked = true;
        }
    }

    internal static bool IsActionable(Control control)
        => control is Button
            or MenuItem
            or TextBox
            or (SelectingItemsControl and not MenuBase)
            or NumericUpDown
            or Slider
            or SplitButton
            || control.Focusable;

    internal static IReadOnlyCollection<Control> EnumerateControls(Control host)
    {
        Dictionary<string, Control> fields = TranslationUtils.GetObjFields(host, "$this")
            .Where(field => field.Item is Control)
            .GroupBy(field => field.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (Control)group.First().Item,
                StringComparer.Ordinal);
        return EnumerateControls(host, fields);
    }

    private static IReadOnlyCollection<Control> EnumerateControls(
        Control host,
        IReadOnlyDictionary<string, Control> fields)
    {
        HashSet<Control> controls = [host];
        controls.UnionWith(host.GetLogicalDescendants().OfType<Control>());
        controls.UnionWith(fields.Values);
        return controls;
    }

    private static void ApplyAutomationProperties(Control control)
    {
        if (!string.IsNullOrWhiteSpace(control.Name))
        {
            AutomationProperties.SetAutomationId(control, control.Name);
        }

        string? labelText = AutomationProperties.GetLabeledBy(control) switch
        {
            TextBlock textBlock => textBlock.Text,
            Control label => GetText(label),
            _ => null,
        };
        string? text = string.IsNullOrWhiteSpace(labelText) ? GetText(control) : labelText;
        if (string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)) && IsActionable(control))
        {
            string name = !string.IsNullOrWhiteSpace(text)
                ? AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(text)
                : GetToolTip(control) ?? HumanizeName(control.Name ?? control.GetType().Name);
            if (string.IsNullOrWhiteSpace(labelText)
                && (control is MenuItem
                    || (control is Button && !string.IsNullOrWhiteSpace(text))
                    || (control is HyperlinkButton { Content: null or "" } && GetToolTip(control) is not null)))
            {
                // Menu headers and button captions can replace translated placeholders after initialization.
                // A later explicit automation name takes precedence even when it has the same text.
                control.SetCurrentValue(AutomationProperties.NameProperty, name);
                control.PropertyChanged += CaptionChanged;
                UpdateCaptionAccessKey(control, text);
            }
            else
            {
                AutomationProperties.SetName(control, name);
            }
        }

        if (string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(control))
            && GetToolTip(control) is string helpText)
        {
            AutomationProperties.SetHelpText(control, helpText);
        }

        if (string.IsNullOrWhiteSpace(AutomationProperties.GetAccessKey(control))
            && GetMnemonic(text) is char mnemonic)
        {
            AutomationProperties.SetAccessKey(control, $"Alt+{char.ToUpperInvariant(mnemonic)}");
        }
    }

    private static void CaptionChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is not Control control || (e.Property != MenuItem.HeaderProperty && e.Property != ContentControl.ContentProperty))
        {
            return;
        }

        if (!control.GetDiagnostic(AutomationProperties.NameProperty).IsOverriddenCurrentValue
            || AutomationProperties.GetLabeledBy(control) is not null)
        {
            control.PropertyChanged -= CaptionChanged;
            return;
        }

        if (control is HyperlinkButton { Content: string link })
        {
            // Runtime link text can contain literal underscores in author and branch names.
            control.SetCurrentValue(AutomationProperties.NameProperty, link);
            UpdateCaptionAccessKey(control, null);
        }
        else if (GetText(control) is { Length: > 0 } caption)
        {
            control.SetCurrentValue(AutomationProperties.NameProperty, AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(caption));
            UpdateCaptionAccessKey(control, caption);
        }
    }

    private static void UpdateCaptionAccessKey(Control control, string? text)
    {
        bool generated = control.GetDiagnostic(AutomationProperties.AccessKeyProperty).IsOverriddenCurrentValue;
        if (GetMnemonic(text) is char mnemonic)
        {
            if (generated || string.IsNullOrWhiteSpace(AutomationProperties.GetAccessKey(control)))
            {
                control.SetCurrentValue(AutomationProperties.AccessKeyProperty, $"Alt+{char.ToUpperInvariant(mnemonic)}");
            }
        }
        else if (generated)
        {
            control.SetCurrentValue(AutomationProperties.AccessKeyProperty, string.Empty);
        }
    }

    private static void HandleShiftContextMenuPress(TopLevel host, KeyEventArgs e)
    {
        if (e.Key != Key.F10 || e.Source is not Control focused || TopLevel.GetTopLevel(focused) != host
            || ApplicationForms.FindTopLevel(host) != host)
        {
            return;
        }

        if (e.KeyModifiers != KeyModifiers.Shift || FindContextMenuOwner(focused) is null)
        {
            ShiftContextMenuPresses.Remove(host);
            return;
        }

        // Windows raises the keyboard context request on Shift+F10 down, but on Apps up.
        // Remember the press at the owning top level because opening can move focus to a PopupRoot.
        ShiftContextMenuPresses.TryAdd(host, InitializedMarker);
        e.Handled = true;
        focused.RaiseEvent(new ContextRequestedEventArgs());
    }

    private static void HandleShiftContextMenuRelease(TopLevel host, KeyEventArgs e)
    {
        if (e.Key == Key.F10 && ApplicationForms.FindTopLevel(host) is { } owner && ShiftContextMenuPresses.Remove(owner))
        {
            // Do not retry a cancelled opening or close the popup on the release of its opening key.
            e.Handled = true;
        }
    }

    private static void HandleContextMenuKey(object? sender, KeyEventArgs e)
    {
        bool isContextMenuKey = e.Key == Key.Apps
            || (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift);
        if (!isContextMenuKey || sender is not Control host)
        {
            return;
        }

        // The native key route already raised Opening, even when the handler cancelled it.
        // Supply only missing platform gestures; retrying a native one ignores cancellation.
        if (host.GetPlatformSettings()?.HotkeyConfiguration.OpenContextMenu
            .Any(gesture => gesture.Matches(e)) is true)
        {
            return;
        }

        Control? control = FindContextMenuOwner(TopLevel.GetTopLevel(host)?.FindFocusedControl());
        if (control is not null)
        {
            // Direct Open bypasses Opening, including dynamic contents and cancellation.
            control.RaiseEvent(new ContextRequestedEventArgs());
            e.Handled = true;
        }
    }

    private static Control? FindContextMenuOwner(Control? focused)
    {
        for (Control? control = focused; control is not null; control = control.GetLogicalParent() as Control)
        {
            if (control.ContextMenu is not null)
            {
                return control;
            }
        }

        return focused?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(control => control.ContextMenu is not null);
    }

    private static string? GetText(Control control)
        => control switch
        {
            MenuItem menuItem => GetContentText(menuItem.Header),
            HeaderedContentControl headered => GetContentText(headered.Header),
            HeaderedSelectingItemsControl headered => GetContentText(headered.Header),
            HeaderedItemsControl headered => GetContentText(headered.Header),
            ContentControl contentControl => GetContentText(contentControl.Content),
            TextBox textBox when !string.IsNullOrWhiteSpace(textBox.PlaceholderText) => textBox.PlaceholderText,
            _ => null,
        };

    private static string? GetContentText(object? content)
        => content switch
        {
            string text => text,
            TextBlock textBlock => textBlock.Text,
            _ => null,
        };

    private static string? GetToolTip(Control control)
        => ToolTip.GetTip(control) switch
        {
            string text when !string.IsNullOrWhiteSpace(text) => text,
            TextBlock { Text: string text } when !string.IsNullOrWhiteSpace(text) => text,
            _ => null,
        };

    private static char? GetMnemonic(string? text)
    {
        if (text is null)
        {
            return null;
        }

        for (int i = 0; i < text.Length - 1; i++)
        {
            if (text[i] != '_')
            {
                continue;
            }

            if (text[i + 1] == '_')
            {
                i++;
                continue;
            }

            return text[i + 1];
        }

        return null;
    }

    private static string HumanizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Control";
        }

        string value = name.StartsWith("_NO_TRANSLATE_", StringComparison.Ordinal)
            ? name[14..]
            : name.TrimStart('_');
        string[] prefixes = ["toolStrip", "tsmi", "tsbtn", "tssbtn", "tsddbtn", "btn", "lbl", "txt", "cbx", "chk", "rb", "gbx", "lnk", "lst", "tv"];
        foreach (string prefix in prefixes)
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && value.Length > prefix.Length)
            {
                value = value[prefix.Length..];
                break;
            }
        }

        StringBuilder result = new();
        foreach (char character in value)
        {
            if (result.Length > 0 && char.IsUpper(character) && !char.IsUpper(result[^1]))
            {
                result.Append(' ');
            }

            result.Append(character is '_' ? ' ' : character);
        }

        return result.ToString().Trim();
    }
}
