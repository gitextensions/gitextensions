using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using GitUI.Compat;
using GitUI.LeftPanel;
using PathShape = Avalonia.Controls.Shapes.Path;
using RepositoryList = GitUI.CommandsDialogs.BrowseDialog.DashboardControl.UserRepositoriesList;

namespace GitExtensionsTests;

// parity-scaffolding: Read painted template parts against shared roles independently of the style setters.
internal sealed class ComponentStateDriver(Window host)
{
    private const string ControlBackground = "ControlBackground";
    private const string ControlForeground = "ControlForeground";
    private const string RepositoryText = "DashboardLinkForeground";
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
        // The exception view resolves selected nodes through its own exception dictionary.
        foreach (BugReporter.ExceptionDetails details in root.GetLogicalDescendants().Prepend(root).OfType<BugReporter.ExceptionDetails>())
        {
            if (details.FindControl<TreeView>("exceptionTreeView") is { ItemCount: 0 })
            {
                details.Initialize(new BugReporter.Serialization.SerializableException(new InvalidOperationException("State audit", new Exception("Cause"))));
                Layout();
            }
        }

        Control[] controls = [.. root.GetLogicalDescendants().OfType<Control>()
            .Concat(root.GetVisualDescendants().OfType<Control>()).Prepend(root).Distinct()
            // Capture membership before opening menus. Dynamic items are replaced when their parent opens.
            .Where(c => c is not MenuItem { Parent: MenuItem parent } || !RebuildsChildren(parent))
            .Where(c => InputAccessibility.IsActionable(c) || c is Expander or TreeViewItem or ListBoxItem or TabItem or GridSplitter or TreeView)];
        // Static pages have no tab stop. Drive the inherited enabled state of their actual text
        // or user control. Images with context menus need the menu itself to be exercised.
        if (controls.Length == 0 && !root.GetLogicalDescendants().Prepend(root).OfType<Control>().Any(c => c.ContextMenu is not null))
        {
            Control? passive = root.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(c => c.IsEffectivelyVisible && HasExtent(c))
                ?? (Control?)(root as UserControl);
            if (passive is not null)
            {
                controls = [passive];
            }
        }

        // Selection and header actions can recycle existing rows. Inspect the live row controls first.
        foreach (Control control in controls.OrderByDescending(c => c.FindAncestorOfType<ListBoxItem>() is not null))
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

            Popup? popup = control.GetLogicalAncestors().OfType<Popup>().FirstOrDefault(p => !p.IsOpen);
            try
            {
                using IDisposable pages = SelectContainingTabs(control);
                using IDisposable menus = OpenContainingMenus(control);
                if (popup is not null)
                {
                    popup.IsOpen = true;
                    Layout();
                }

                using IDisposable available = MakeAvailable(control);

                using IDisposable overflow = ShowOverflow(control, out NativeToolStrip? strip);
                using IDisposable range = RealizePage(control);

                TopLevel? owner = TopLevel.GetTopLevel(control);
                // An empty auto-sized list acquires its extent when Select supplies rows.
                bool menuPopup = control is MenuItem && control.GetLogicalAncestors().OfType<MenuItem>().FirstOrDefault() is { IsSubMenuOpen: true } menu
                    && menu.IndexFromContainer(control) >= 0 && control.FindAncestorOfType<ItemsPresenter>()?.TemplatedParent == menu;
                if (!control.IsEffectivelyVisible || (control is not ListBox { ItemCount: 0 } && !HasExtent(control))
                    || owner is null || (owner != host && !menuPopup && (strip is null || owner != TopLevel.GetTopLevel(strip.OverflowContent)) && (popup?.Child is null || owner != TopLevel.GetTopLevel(popup.Child))))
                {
                    string ancestry = string.Join("/", control.GetLogicalAncestors().OfType<Control>().Select(c =>
                        c is NativeToolStrip bar ? $"{bar.Name}({bar.GetItemPlacement(control)}, overflow={bar.HasOverflow})" : $"{c.GetType().Name}#{c.Name}"));
                    Fail($"not realized in this preview (visible={control.IsEffectivelyVisible}, size={control.Bounds.Size}, owner={owner?.GetType().Name}, path={ancestry})");
                    continue;
                }

                // The filter recomputes the enabled state on every option change.
                CheckBox? history = control is CheckBox { Name: "SimplifyMergesCheck" }
                    ? controls.OfType<CheckBox>().Single(check => check.Name == "FullHistoryCheck") : null;
                bool? original = history?.IsChecked;
                try
                {
                    history?.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                    Exercise(control);
                }
                finally
                {
                    history?.SetCurrentValue(ToggleButton.IsCheckedProperty, original);
                }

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
                if (popup is not null)
                {
                    popup.IsOpen = false;
                    Layout();
                }
            }
        }

        if (controls.Length == 0)
        {
            foreach (Control target in root.GetLogicalDescendants().Prepend(root).OfType<Control>().Where(c => c.ContextMenu is not null))
            {
                ContextMenu menu = target.ContextMenu!;
                try
                {
                    menu.Open(target);
                    Layout();
                    InspectContextMenu(menu);
                }
                finally
                {
                    menu.Close();
                    Layout();
                    Require(!menu.IsOpen, "context menu closed");
                }
            }
        }

        if (Checked == 0)
        {
            Fail("no state measurement");
        }
    }

    internal void InspectContextMenu(ContextMenu menu)
    {
        Require(menu.IsOpen, "context menu open");
        foreach (MenuItem item in menu.GetRealizedContainers().OfType<MenuItem>())
        {
            _target = $"{++Controls} {item.GetType().Name}#{item.Name}";
            Require(HasExtent(item) && TopLevel.GetTopLevel(item) is not null, "context item realized");
            Exercise(item);
        }
    }

    private IDisposable RealizePage(Control control)
    {
        if (control is not RepeatButton { Name: "PART_PageUpButton" or "PART_PageDownButton" }
            || HasExtent(control) || control.FindAncestorOfType<ScrollBar>() is not { } bar
            || control.FindAncestorOfType<Track>() is not { } track)
        {
            return Disposable.Empty;
        }

        // A short track can be entirely occupied by the thumb, even with a positive range.
        // The two-way track also updates its owner while the temporary thumb position is active.
        double originalValue = bar.Value;
        CompositeDisposable restore = new();
        try
        {
            Override(bar, bar.Orientation == Orientation.Horizontal ? Layoutable.MinWidthProperty : Layoutable.MinHeightProperty, 140);
            Override(track, Track.MaximumProperty, track.Minimum + 100);
            Override(track, Track.ViewportSizeProperty, 10);
            Override(track, Track.ValueProperty, track.Minimum + 50);
            Layout();
            return Disposable.Create(Restore);
        }
        catch
        {
            Restore();
            throw;
        }

        void Restore()
        {
            restore.Dispose();
            bar.SetCurrentValue(RangeBase.ValueProperty, originalValue);
            Layout();
        }

        void Override(Control target, StyledProperty<double> property, double value)
        {
            if (target.SetValue(property, value, BindingPriority.Animation) is { } lease)
            {
                restore.Add(lease);
            }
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
        Application.Current!.TryGetResource(key, host.ActualThemeVariant, out object? resource);
        if (resource is ILinearGradientBrush gradient && actual is ILinearGradientBrush paintedGradient
            && gradient.StartPoint == paintedGradient.StartPoint && gradient.EndPoint == paintedGradient.EndPoint
            && gradient.Opacity == paintedGradient.Opacity && gradient.SpreadMethod == paintedGradient.SpreadMethod
            && gradient.GradientStops.Count > 0
            && gradient.GradientStops.Select(stop => (stop.Offset, stop.Color))
                .SequenceEqual(paintedGradient.GradientStops.Select(stop => (stop.Offset, stop.Color))))
        {
            _checks.Add($"{_target} {state} {key} {string.Join(",", paintedGradient.GradientStops.Select(stop => stop.Color))}");
        }
        else if (resource is not ISolidColorBrush expected)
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

        if (button.Classes.Contains("gitextensions-native-flat-button") || button.Classes.Contains("checklist-status"))
        {
            FlatButtonState(button);
            return;
        }

        Border? chrome = button.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PART_NativeButtonChrome");
        ContentPresenter? presenter = chrome is null ? Part<ContentPresenter>(button, "PART_ContentPresenter") : null;
        bool native = chrome is not null;
        // The split template leaves both buttons transparent over the shared owner at rest.
        bool splitPart = button.TemplatedParent is SplitButton split && split.Classes.Contains("gitextensions-toolbar-button") && button.Name is "PART_PrimaryButton" or "PART_SecondaryButton";
        bool professionalPart = splitPart && button.TemplatedParent is NativeToolStripSplitButton { UseNativeToolStripLayout: true, UseSystemVisualStyle: false };
        bool clear = button.Classes.Contains("filestatus-filter-delete");
        DatePicker? date = button.TemplatedParent as DatePicker;
        bool conflicts = button.Classes.Contains("gitextensions-merge-conflicts");
        bool commandLink = button.Classes.Contains("gitextensions-command-link");
        // The config page uses non-focusable, transparent help images.
        bool help = !button.Focusable && button.Name?.StartsWith("pic", StringComparison.Ordinal) == true
            && button.FindAncestorOfType<GitUI.CommandsDialogs.SettingsDialog.Pages.GitConfigAdvancedSettingsPage>() is not null;
        Brush("enabled", Background(), commandLink ? "WindowBackground" : help ? "Transparent" : conflicts ? "MergeConflictsBackground" : date is not null ? TextBackground : clear ? "WindowBackground"
            : splitPart ? "Transparent" : native || button.TemplatedParent is SplitButton ? "NativeButtonBackground" : ControlBackground);
        Brush("caption", button.Foreground, commandLink ? "XhtmlLinkForeground" : conflicts ? "MergeConflictsForeground" : date is not null ? WindowText : ControlForeground);
        Hover(button, () =>
        {
            Brush("hover", Background(), help || professionalPart ? "Transparent" : clear ? "WindowBackground" : native ? "NativeButtonPointerOverBackground" : "ControlPointerOverBackground");
            Brush("hover border", BorderBrush(), professionalPart ? "Transparent" : native ? "NativeButtonPointerOverBorder" : Highlight);
        }, () => Brush("pressed", Background(), help || professionalPart ? "Transparent" : clear ? "WindowBackground" : native ? "NativeButtonPressedBackground" : "ControlPressedBackground"));
        if (button.Focusable)
        {
            Focus(button, () =>
            {
                if (native)
                {
                    bool defaultCue = button.IsDefault || TopLevel.GetTopLevel(button) is ResourceManager.GitExtensionsFormBase;
                    Brush("focused", BorderBrush(), defaultCue ? "NativeDefaultButtonBorder" : "NativeButtonFocusBorder");
                }
                else
                {
                    Brush("focused", Background(), date is not null ? TextBackground : ControlBackground);
                }

                VerifyFocusCue();
            });
        }

        Disable(date is null ? button : date, () =>
        {
            Require(!button.IsEffectivelyEnabled, "disabled button");
            Brush("disabled", Background(), help || professionalPart ? "Transparent" : date is not null ? "NativeDisabledDateBackground" : clear ? "WindowBackground" : native ? "NativeButtonDisabledBackground" : ControlBackground);
            Brush("disabled caption", presenter?.Foreground ?? button.Foreground, date is not null ? "NativeDisabledEditForeground" : !native ? DisabledForeground
                : button.Classes.Contains("gitextensions-icon-button") ? "NativeImageButtonDisabledForeground"
                : button.IsDefault ? "NativeButtonDisabledForeground" : "NativeSecondaryButtonDisabledForeground");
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
        bool professional = native && IsProfessionalToolbarItem(button);
        string selected = professional ? "NativeMenuSelectedBackground" : "ToolStripPointerOverBackground";
        string outline = professional ? "NativeMenuSelectedBorder" : Highlight;
        Brush("enabled", border.Background, "Transparent");
        Brush("caption", button.Foreground, native ? "SourceControlText" : ControlForeground);
        ToolbarHover(button, () =>
        {
            Brush("hover", border.Background, selected);
            Brush("hover border", border.BorderBrush, outline);
        }, () => Brush("pressed", border.BorderBrush, outline));
        if (button.Focusable)
        {
            Focus(button, () => Brush("focused", border.Background, native ? selected : "Transparent"));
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
        try
        {
            Brush("enabled", editor.Background, background);
            Hover(area, () => Brush("hover", editor.Foreground, foreground), () => Brush("pressed", editor.Foreground, foreground));
            editor.IsReadOnly = true;
            Layout();
            Require(!area.ReadOnlySectionProvider.CanInsert(0), "read only");
            Brush("read only", editor.Foreground, foreground);
            Focus(area, () => CheckSelection(focused: true));
            CheckSelection(focused: false);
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
        }

        return;

        void CheckSelection(bool focused)
        {
            // Layout and focus pump the dispatcher. A pending diff can replace the document in either.
            // Borrow and restore the current selection without dispatching other work in between.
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

                editor.Select(0, 1);
                Require(!area.Selection.IsEmpty && area.IsKeyboardFocusWithin == focused, "selected");
                Brush(focused ? "focused selection" : "unfocused selection", area.SelectionBrush, "SelectionBackground");
                Brush("selected text", area.SelectionForeground, "SelectionForeground");
                editor.Select(0, 0);
                Require(area.Selection.IsEmpty, "unselected");
            }
            finally
            {
                if (empty)
                {
                    editor.Document.Remove(0, 1);
                }

                editor.Select(start, length);
                editor.CaretOffset = offset;
            }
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
                case StackPanel { Name: "ButtonContainer" } panel when panel.FindAncestorOfType<GitUI.UserControls.InteractiveGitActionControl>() is { } banner:
                    bool conflict = banner.Classes.Contains("conflict");
                    try
                    {
                        foreach (bool active in new[] { false, true })
                        {
                            banner.Classes.Set("conflict", active);
                            Layout();
                            string role = active ? "InteractiveConflict" : "InteractiveAction";
                            Brush("banner", banner.Background, role + "Background");
                            Brush("caption", banner.Foreground, role + "Foreground");
                            Hover(panel, () => Brush("hover", banner.Background, role + "Background"),
                                () => Brush("pressed", banner.Background, role + "Background"));
                            Focus(panel, () => Brush("focused", banner.Background, role + "Background"));
                            Disable(panel, () =>
                            {
                                Require(panel.Children.OfType<Button>().Any() && panel.Children.OfType<Button>().All(child => !child.IsEffectivelyEnabled),
                                    "disabled action group");
                                Brush("disabled", banner.Background, role + "Background");
                            });
                        }
                    }
                    finally
                    {
                        banner.Classes.Set("conflict", conflict);
                    }

                    break;
                case GitUI.UserControls.WaitSpinner wait:
                    SpinnerState(wait);
                    break;
                case CheckBox or RadioButton:
                    Toggle((ToggleButton)control);
                    break;
                case DashboardLinkLabel link:
                    DashboardLink(link);
                    break;
                case Button action when action.Classes.Contains("dashboard-group-action") || action.Classes.Contains("dashboard-group-toggle"):
                    RepositoryAction(action);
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
                case RepeatButton arrow when arrow.Classes.Contains("gitextensions-tab-scroll-arrow"):
                    Border chrome = Part<Border>(arrow, "PART_SpinnerChrome");
                    PathIcon icon = (PathIcon)arrow.Content!;
                    Brush("enabled tab arrow", icon.Foreground, "NativeTabArrow");
                    Brush("tab arrow fill", chrome.Background, "NativeTabArrowBackground");
                    Hover(arrow, () => Brush("hover", chrome.Background, "NativeTabArrowActive"),
                        () => Brush("pressed", chrome.Background, "NativeTabArrowActive"));
                    Disable(arrow, () => Brush("disabled tab arrow", icon.Foreground, "NativeTabArrowDisabled"));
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
                    InputState(combo, combo switch
                    {
                        ToolbarComboBox { Name: "encodingToolStripComboBox" } => "KnownColorControl",
                        { Name: "gpgSignCommitToolStripComboBox" } => ControlBackground,
                        { IsEditable: true } when !combo.Classes.Contains("gitextensions-flat-combo") && !combo.Classes.Contains("gitextensions-popup-combo") => TextBackground,
                        _ => "WindowBackground",
                    });
                    Select(combo);
                    break;
                case NumericUpDown numeric:
                    InputState(numeric, TextBackground);
                    break;
                case TreeView treeView:
                    ListState(treeView);
                    TreeState(treeView);
                    break;
                case MenuItem command:
                    MenuState(command);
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
                case Border { Focusable: true } separator:
                    Brush("enabled separator", separator.Background, "KnownColorControlDark");
                    Focus(separator, () => Brush("focused separator", separator.Background, "KnownColorControlDark"));
                    Disable(separator, () => Brush("disabled separator", separator.Background, "KnownColorControlDark"));
                    break;
                case Panel { Focusable: true, Children.Count: 0 } spacer:
                    Require(spacer.Background is null, "empty spacer");
                    Brush("spacer surface", spacer.FindAncestorOfType<Grid>()?.Background, "KnownColorControlLightLight");
                    Focus(spacer, () => Require(spacer.Background is null, "focused spacer"));
                    Disable(spacer, () => Require(!spacer.IsEffectivelyEnabled && spacer.Background is null, "disabled spacer"));
                    break;
                case TextBlock label:
                    string labelText = label.Classes.Contains("gitextensions-task-heading") ? "TaskHeading" : WindowText;
                    Brush("enabled", label.Foreground, labelText);
                    Disable(label, () => Brush("disabled inherited text", label.Foreground, labelText));
                    break;
                case UserControl view:
                    string viewText = view is RepositoryList ? RepositoryText : WindowText;
                    Brush("enabled", view.Foreground, viewText);
                    Hover(view, () => Brush("hover", view.Foreground, viewText), () => Brush("pressed", view.Foreground, viewText));
                    if (view.Focusable)
                    {
                        Focus(view, () => Brush("focused", view.Foreground, viewText));
                    }

                    Disable(view, () => Brush("disabled inherited text", view.Foreground, viewText));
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
                    // The header toggle has a presenter of the same name. Inspect the details presenter.
                    ContentPresenter client = expander.GetVisualDescendants().OfType<ContentPresenter>()
                        .Single(item => item.TemplatedParent == expander && item.Name == "PART_ContentPresenter");
                    Require(client.IsEffectivelyVisible == expanded, "expander client visibility");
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
        string? status = button.Classes.Contains("gitextensions-setting-valid") ? "ValidSetting"
            : button.Classes.Contains("gitextensions-setting-warning") ? "WarningSetting"
            : button.Classes.Contains("gitextensions-setting-invalid") ? "InvalidSetting" : null;
        string? background = status is not null ? status + "Background"
            : button.Classes.Contains("checklist-status") ? "KnownColorControlDark" : null;
        string? hover = background is not null && !chrome.UseDarkMode ? "ChecklistStatusHover" : background;
        if (background is not null)
        {
            Brush("caption", button.Foreground, status is not null ? status + "Foreground" : ControlForeground);
        }

        Brush("enabled", chrome.Background, background ?? "NativeFlatButtonBackground");
        Brush("border", chrome.BorderBrush, "NativeFlatButtonBorder");
        Hover(button, () =>
        {
            Brush("hover", chrome.Background, hover ?? "NativeFlatButtonHoverBackground");
            Brush("hover border", chrome.BorderBrush, "NativeFlatButtonHoverBorder");
        }, () =>
        {
            Brush("pressed", chrome.Background, hover ?? "NativeFlatButtonPressedBackground");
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
            Brush("disabled", chrome.Background, background ?? "NativeFlatButtonDisabledBackground");
            Brush("disabled border", chrome.BorderBrush, "NativeFlatButtonDisabledBorder");
            Brush("disabled caption", Part<ContentPresenter>(button, "PART_ContentPresenter").Foreground, DisabledForeground);
        });
    }

    private IDisposable ShowOverflow(Control control, out NativeToolStrip? strip)
    {
        strip = control.GetLogicalAncestors().OfType<NativeToolStrip>()
            .FirstOrDefault(bar => !bar.IsOverflowOpen && bar.OverflowItems.Contains(control));
        if (strip is null)
        {
            return Disposable.Empty;
        }

        strip.ShowOverflow();
        Layout();
        return Disposable.Create(strip.CloseOverflow);
    }

    private void Focus(Control control, Action check)
    {
        // Selection and text notifications can hide a filter or disable a dependent edit mid-audit.
        Layout();
        using IDisposable available = MakeAvailable(control);
        using IDisposable overflow = ShowOverflow(control, out _);
        bool focused = control.Focus(NavigationMethod.Tab);
        Layout();
        Require(control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.IsKeyboardFocusWithin,
            $"focused {control.GetType().Name} (accepted {focused}, visible {control.IsEffectivelyVisible}, enabled {control.IsEffectivelyEnabled}, current {host.FocusManager?.GetFocusedElement()})");
        check();
        host.FocusManager?.Focus(null);
        Layout();
        if (control.IsKeyboardFocusWithin)
        {
            // A closing popup can hand focus back to its owner after the first focus change.
            host.FocusManager?.Focus(null);
            Layout();
        }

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
        string? popupRim = input is ComboBox { IsDropDownOpen: false } popup
            && popup.Classes.Contains("gitextensions-toolbar-input") && popup.Classes.Contains("gitextensions-popup-combo")
            ? NativeToolStripDropDownMenuItem.GetUseSystemVisualStyle(popup) ? "NativeButtonShadow" : "NativeToolStripSplitProfessionalBorder"
            : null;
        Brush("enabled", input.Background, background);
        Brush("foreground", input.Foreground, WindowText);
        if (input is ComboBox combo)
        {
            Border chrome = Part<Border>(combo, "Background");
            if (IsListButton(combo))
            {
                Brush("normal border", chrome.BorderBrush, "NativeComboListBorder");
                Brush("normal list fill", chrome.Background, "NativeButtonBackground");
                Hover(combo, () =>
                {
                    Brush("hover border", chrome.BorderBrush, "NativeComboHoverBorder");
                    Brush("hover list fill", chrome.Background, "NativeComboHoverBackground");
                }, () =>
                {
                    Brush("pressed border", chrome.BorderBrush, "NativeComboOpenBorder");
                    Brush("pressed list fill", chrome.Background, "NativeButtonPressedBackground");
                });
            }
            else if (IsNativeEdit(combo))
            {
                bool system = combo.Classes.Contains("gitextensions-system-combo");
                string hover = system ? "NativeComboSystemEditBorder" : "NativeComboEditHoverBorder";
                Brush("normal border", chrome.BorderBrush, system ? "NativeComboSystemEditBorder" : "NativeComboEditBorder");
                Brush("normal edit fill", chrome.Background, system ? "NativeComboFace" : "NativeComboEditBackground");
                if (combo.Classes.Contains("gitextensions-native-editable-list"))
                {
                    Border inset = Part<Border>(combo, "EditInset");
                    Require(inset.IsVisible, "visible list edit");
                    Brush("normal list fill", inset.Background, "WindowBackground");
                }

                Hover(combo, () => Brush("hover border", chrome.BorderBrush, hover), () =>
                {
                    Brush("pressed border", chrome.BorderBrush, hover);
                    Brush("pressed arrow fill", Part<Border>(combo, "DropDownOverlay").Background,
                        system ? "NativeComboSystemPressedBackground" : "NativeButtonPressedBackground");
                });
            }
            else
            {
                string border = combo switch
                {
                    _ when combo.Classes.Contains("gitextensions-popup-combo") => "NativeWindow",
                    { IsEditable: true } => "NativeEditBorder",
                    _ => "ControlBorder",
                };
                Brush("normal border", chrome.BorderBrush, border);
            }

            if (!IsListButton(combo) && !IsNativeEdit(combo))
            {
                Hover(combo, () => Brush("hover border", chrome.BorderBrush, popupRim ?? Highlight), () => Brush("pressed border", chrome.BorderBrush, popupRim ?? Highlight));
            }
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
                Brush("focus border", selector.BorderBrush, popupRim ?? (selector.IsEditable ? Highlight : "ControlBorder"));
                string border = selector switch
                {
                    _ when popupRim is not null => popupRim,
                    _ when IsListButton(selector) => "NativeComboListBorder",
                    _ when IsNativeEdit(selector) => selector.Classes.Contains("gitextensions-system-combo")
                        ? "NativeComboSystemFocusBorder"
                        : "NativeComboEditFocusBorder",
                    _ when selector.Classes.Contains("gitextensions-flat-combo") => background,
                    _ when selector.Classes.Contains("gitextensions-branch-picker") => "NativeComboIdleBorder",
                    { IsEditable: true } => "NativeComboFocusBorder",
                    _ => "ControlBorder",
                };
                Brush("painted focus border", Part<Border>(selector, "Background").BorderBrush, border);
            }
        });
        Disable(input, () =>
        {
            Brush("disabled", input.Background, input is NumericUpDown ? "NativeDisabledEditBackground" : ControlBackground);
            Brush("disabled foreground", input.Foreground, DisabledForeground);
        });

        static bool IsNativeEdit(ComboBox box)
            => box.IsEditable && !box.Classes.Any(c => c is "gitextensions-flat-combo" or "gitextensions-branch-picker" or "gitextensions-popup-combo");

        static bool IsListButton(ComboBox box)
            => !box.IsEditable && !box.Classes.Contains("gitextensions-system-combo") && !box.Classes.Contains("gitextensions-toolbar-input");
    }

    private void Layout()
    {
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
    }

    private IDisposable SelectContainingTabs(Control control)
    {
        if (TopLevel.GetTopLevel(control) is not null)
        {
            return Disposable.Empty;
        }

        // TabControl keeps inactive content in the logical tree without a presentation root.
        Stack<(TabControl Owner, int Index)> previous = new();
        IDisposable restore = Disposable.Create(() =>
        {
            while (previous.TryPop(out var tab))
            {
                tab.Owner.SetCurrentValue(SelectingItemsControl.SelectedIndexProperty, tab.Index);
                Layout();
            }
        });
        try
        {
            foreach (TabItem page in control.GetLogicalAncestors().OfType<TabItem>().Reverse())
            {
                if (!page.IsSelected && page.GetLogicalAncestors().OfType<TabControl>().FirstOrDefault() is { } owner
                    && owner.IndexFromContainer(page) >= 0)
                {
                    previous.Push((owner, owner.SelectedIndex));
                    owner.SetCurrentValue(SelectingItemsControl.SelectedIndexProperty, owner.IndexFromContainer(page));
                    Layout();
                }
            }

            return restore;
        }
        catch
        {
            restore.Dispose();
            throw;
        }
    }

    private IDisposable OpenContainingMenus(Control control)
    {
        if (control is not MenuItem)
        {
            return Disposable.Empty;
        }

        Stack<MenuItem> opened = new();
        IDisposable restore = Disposable.Create(() =>
        {
            while (opened.TryPop(out MenuItem? menu))
            {
                menu.SetCurrentValue(MenuItem.IsSubMenuOpenProperty, false);
                Layout();
            }
        });
        try
        {
            foreach (MenuItem menu in control.GetLogicalAncestors().OfType<MenuItem>().Reverse())
            {
                if (!menu.IsSubMenuOpen)
                {
                    opened.Push(menu);
                    menu.SetCurrentValue(MenuItem.IsSubMenuOpenProperty, true);
                    Layout();
                }
            }

            return restore;
        }
        catch
        {
            restore.Dispose();
            throw;
        }
    }

    private static bool RebuildsChildren(MenuItem item)
        => item is GitUI.UserControls.RevisionGrid.CopyContextMenuItem || item.Name is "tsmiFavouriteRepositories" or "tsmiRecentRepositories";

    private void MenuState(MenuItem item)
    {
        bool top = item.Parent is Menu;
        string menuText = top && item.FindAncestorOfType<RepositoryList>() is not null ? RepositoryText : WindowText;
        bool selected = item.IsSelected;
        bool expanded = item.IsSubMenuOpen;
        bool marked = item.IsChecked;
        ContentPresenter caption = Part<ContentPresenter>(item, "PART_HeaderPresenter");
        Border frame = Part<Border>(item, top ? "PART_LayoutRoot" : "PART_NativeSelectionBorder");
        try
        {
            item.SetCurrentValue(MenuItem.IsSelectedProperty, false);
            Layout();
            Brush("enabled", caption.Foreground, menuText);
            Require(!item.Classes.Contains(":selected") && (top || !frame.IsVisible), "unselected");
            Hover(item, () =>
            {
                if (!top && item.Parent is not SelectingItemsControl { SelectedIndex: -1 })
                {
                    // An unselected popup paints hover directly. Otherwise the menu interaction
                    // handler moves selection on pointer motion, which a pseudo-class cannot send.
                    Require(!frame.IsVisible, "unselected under pointer");
                    item.SetCurrentValue(MenuItem.IsSelectedProperty, true);
                    Layout();
                }

                HighlightItem("hover");
            }, () => HighlightItem("pressed"));
            item.SetCurrentValue(MenuItem.IsSelectedProperty, true);
            Layout();
            Require(item.Classes.Contains(":selected"), "selected");
            HighlightItem("selected");
            if (item.Focusable)
            {
                Focus(item, () => Brush("focused", caption.Foreground, WindowText));
            }

            if (item.ToggleType != MenuItemToggleType.None)
            {
                foreach (bool value in new[] { true, false })
                {
                    item.SetCurrentValue(MenuItem.IsCheckedProperty, value);
                    Layout();
                    Require(item.Classes.Contains(":checked") == value && item.IsChecked == value, "menu check");
                    Brush("toggle caption", caption.Foreground, menuText);
                }
            }

            if (item.ItemCount > 0)
            {
                item.SetCurrentValue(MenuItem.IsSubMenuOpenProperty, true);
                Layout();
                Require(item.IsSubMenuOpen && item.Classes.Contains(":open") && item.GetRealizedContainers().Any(HasExtent), "expanded");
                if (top)
                {
                    Brush("open", frame.Background, "NativeMenuOpenBackground");
                }

                if (RebuildsChildren(item))
                {
                    string parentTarget = _target;
                    foreach (MenuItem child in item.GetRealizedContainers().OfType<MenuItem>().ToArray())
                    {
                        _target = $"{++Controls} {child.GetType().Name}#{child.Name}";
                        Require(child.IsEffectivelyVisible && HasExtent(child), "dynamic menu item");
                        Exercise(child);
                    }

                    _target = parentTarget;
                }

                item.SetCurrentValue(MenuItem.IsSubMenuOpenProperty, false);
                Layout();
                Require(!item.IsSubMenuOpen && !item.Classes.Contains(":open"), "collapsed");
            }

            Disable(item, () => Brush("disabled", caption.Foreground, DisabledForeground));
        }
        finally
        {
            item.SetCurrentValue(MenuItem.IsSubMenuOpenProperty, expanded);
            item.SetCurrentValue(MenuItem.IsSelectedProperty, selected);
            item.SetCurrentValue(MenuItem.IsCheckedProperty, marked);
        }

        void HighlightItem(string state)
        {
            Require(frame.IsVisible, state + " selection");
            Brush(state, frame.Background, "NativeMenuSelectedBackground");
        }
    }

    private IDisposable MakeAvailable(Control control)
    {
        // An asynchronous file change can hide the strip or its deferred preview link while focus is being measured.
        bool dynamicViewerControl = control is ToolbarComboBox or HyperlinkButton { Name: "_NO_TRANSLATE_lblShowPreview" };
        if (!dynamicViewerControl && control.IsEffectivelyVisible && control.IsEffectivelyEnabled && TopLevel.GetTopLevel(control) is not null && control is not RepeatButton)
        {
            return Disposable.Empty;
        }

        // A collapsed presenter can leave only logical ancestors until its content attaches.
        Control[] ancestors = [.. control.GetVisualAncestors().Concat<object>(control.GetLogicalAncestors())
            .OfType<Control>().Prepend(control).Distinct()];
        Control[] hidden = [.. ancestors.Where(item => dynamicViewerControl || !item.IsVisible || item is ScrollBar)];
        CompositeDisposable visible = new();
        Control[] disabled = [.. ancestors.Where(item => !item.IsEnabled)];
        IDisposable restore = Disposable.Create(() =>
        {
            foreach (Control ancestor in disabled.Reverse())
            {
                ancestor.SetCurrentValue(InputElement.IsEnabledProperty, false);
            }

            visible.Dispose();

            Layout();
        });

        try
        {
            if (control.Parent is NativeToolStrip bar && ReferenceEquals(bar.OverflowButton, control) && !bar.HasOverflow)
            {
                // The overflow button is a logical child even when all commands fit the strip.
                // Reserve only its own width so even the editor's single Save item overflows.
                double limit = double.IsNaN(control.Width) ? 40 : control.Width;
                if (bar.SetValue(Layoutable.MaxWidthProperty, limit, BindingPriority.Animation) is { } width)
                {
                    visible.Add(width);
                }
            }

            foreach (Control ancestor in hidden)
            {
                // SetCurrentValue can be overwritten by the viewer when the range changes.
                if (ancestor.SetValue(Visual.IsVisibleProperty, true, BindingPriority.Animation) is { } lease)
                {
                    visible.Add(lease);
                }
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

    private void DashboardLink(DashboardLinkLabel link)
    {
        ContentPresenter caption = Part<ContentPresenter>(link, "PART_ContentPresenter");
        IPseudoClasses classes = link.Classes;
        Brush("enabled", caption.Foreground, RepositoryText);
        Brush("link surface", caption.Background, "Transparent");
        try
        {
            // The timed LinkLabel hover and caption-only press use the native link states.
            Hover(link, () =>
            {
                classes.Set(":native-mousehover", true);
                Layout();
                Brush("caption hover", caption.Foreground, "DashboardLinkHoverForeground");
            },
            () =>
            {
                classes.Set(":native-link-active", true);
                Layout();
                Brush("caption pressed", caption.Foreground, "DashboardLinkActive");
            });
        }
        finally
        {
            classes.Set(":native-link-active", false);
            classes.Set(":native-mousehover", false);
        }

        Focus(link, () =>
        {
            Require(link.Classes.Contains(":focus-visible") && link.CaptionFocusBounds is { Width: > 1, Height: > 1 }, "keyboard caption cue");
            Brush("focused", caption.Foreground, RepositoryText);
        });
        Brush("unfocused", caption.Foreground, RepositoryText);
        Disable(link, () => Brush("disabled", caption.Foreground, "KnownColorGrayText"));
    }

    private void RepositoryAction(Button action)
    {
        ContentPresenter content = Part<ContentPresenter>(action, "PART_ContentPresenter");
        if (action is ToggleButton toggle)
        {
            bool? original = toggle.IsChecked;
            ListBox list = toggle.FindAncestorOfType<ListBox>()!;
            ListBoxItem[] tiles = [.. list.GetRealizedContainers().OfType<ListBoxItem>().Where(item => item.Classes.Contains("repository-tile"))];
            try
            {
                foreach (bool expanded in new[] { false, true })
                {
                    toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, expanded);
                    Layout();
                    Require(toggle.IsChecked == expanded && tiles.Length > 0 && tiles.All(item => item.IsVisible == expanded), $"group expanded={expanded}");
                    Brush(expanded ? "expanded" : "collapsed", ((PathIcon)toggle.Content!).Foreground, "NativeListGroupHeading");
                }
            }
            finally
            {
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, original);
            }
        }
        else
        {
            Brush("action caption", content.Foreground, "NativeListGroupTask");
        }

        Brush("enabled", content.Background, "Transparent");
        Hover(action, () => Brush("hover", content.Background, "Transparent"), () => Brush("pressed", content.Background, "Transparent"));
        Focus(action, () => Brush("focused", content.Background, "Transparent"));
        Disable(action, () =>
        {
            Brush("disabled", content.Background, "Transparent");
            if (action is not ToggleButton)
            {
                Brush("disabled caption", content.Foreground, DisabledForeground);
            }
        });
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
        bool discussion = list.Classes.Contains("repository-host-discussion");
        string role = discussion ? "NativeDiscussionText" : list is TabControl ? ControlForeground
            : list.FindAncestorOfType<RepositoryList>() is not null ? RepositoryText : WindowText;
        Brush("enabled", list.Foreground, role);
        Hover(list, () => Brush("hover", list.Foreground, role), () => Brush("pressed", list.Foreground, role));
        if (list.Focusable)
        {
            Focus(list, () => Brush("focused", list.Foreground, role));
        }

        Disable(list, () => Brush("disabled", list.Foreground, discussion ? role : DisabledForeground));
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
        bool visible = toggle.IsEffectivelyVisible && item.ItemCount > 0;
        if (visible && toggle.UseClassicGlyph)
        {
            Border plus = Part<Border>(toggle, "PART_Plus");
            Border minus = Part<Border>(toggle, "PART_Minus");
            Require(plus.IsVisible != item.IsExpanded, "classic tree expansion indicator");
            Brush("classic tree plus", plus.Background, "TreePlus");
            Brush("classic tree minus", minus.Background, "TreeMinus");
            Hover(toggle, () => Brush("classic tree hover", minus.Background, "TreeMinus"),
                () => Brush("classic tree pressed", minus.Background, "TreeMinus"));
        }

        PathShape? glyph = visible && !toggle.UseClassicGlyph ? Part<PathShape>(toggle, "ChevronPath") : null;
        if (glyph is not null)
        {
            string normal = item.IsExpanded ? "TreeExpanded" : "TreeCollapsed";
            string hot = item.IsExpanded ? "TreeExpandedHover" : "TreeExpanded";
            Brush("chevron glyph", glyph.Fill, normal);
            Hover(toggle, () =>
            {
                Brush("chevron hover", frame.Background, "Transparent");
                Brush("chevron hover glyph", glyph.Fill, hot);
            }, () =>
            {
                Brush("chevron pressed", frame.Background, "Transparent");
                Brush("chevron pressed glyph", glyph.Fill, hot);
            });
            Brush("chevron after leave", glyph.Fill, normal);
        }

        Disable(item, () =>
        {
            Require(!toggle.IsEffectivelyEnabled && !frame.IsEffectivelyEnabled, "disabled tree parts");
            Brush("tree disabled frame", frame.Background, "Transparent");
            if (glyph is not null)
            {
                Brush("disabled chevron glyph", glyph.Fill, "NativeGrayText");
            }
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
                    ListBox grid when grid.Classes.Contains("gitextensions-cell-select") =>
                    [
                        new GitExtensions.Plugins.FindLargeFiles.GitObject("abc1234", "first.txt", 100, "first"),
                        new GitExtensions.Plugins.FindLargeFiles.GitObject("def5678", "second.txt", 200, "second"),
                    ],
                    ComboBox { IsEditable: true } => ["A", "B"],
                    ComboBox => [new ComboBoxItem { Content = "A" }, new ComboBoxItem { Content = "B" }],
                    _ => [new ListBoxItem { Content = "A" }, new ListBoxItem { Content = "B" }],
                };
                list.SetCurrentValue(ItemsControl.ItemsSourceProperty, sample);
                Layout();
            }

            using IDisposable overflow = ShowOverflow(list, out _);
            if (list is ComboBox combo)
            {
                // Match the native press route. Opening while another control owns focus lets light-dismiss
                // close the two-way popup during layout before its containers can be measured.
                Control focus = combo.IsEditable ? Part<TextBox>(combo, "PART_EditableTextBox") : combo;
                focus.Focus(NavigationMethod.Pointer);
                Layout();
                Require(combo.IsKeyboardFocusWithin && combo.IsEffectivelyVisible, "visible combo focus before expansion");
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
                    using IDisposable show = MakeAvailable(item);
                    Border tab = Part<Border>(item, "PART_LayoutRoot");
                    string prefix = item.Classes.Contains("gitextensions-workspace-tab") ? "BrowseTab" : "NativeTab";
                    Brush("selected tab", tab.Background, prefix + "SelectedBackground");
                    Hover(item,
                        () => Brush("tab hover", tab.Background, prefix + "SelectedBackground"),
                        () => Brush("tab pressed", tab.Background, prefix + "SelectedBackground"));
                    Focus(item, () => Brush("focused tab", tab.Background, prefix + "SelectedBackground"));
                    Disable(item, () => Brush("disabled tab", Part<ContentPresenter>(item, "PART_ContentPresenter").Foreground, DisabledForeground));
                    if (list.ItemCount > 1)
                    {
                        list.SelectedIndex = (index + 1) % list.ItemCount;
                        Layout();
                        Brush("unselected tab", tab.Background, prefix + "UnselectedBackground");
                        Hover(item,
                            () => Brush("unselected tab hover", tab.Background, "NativeTabHoverBackground"),
                            () => Brush("unselected tab pressed", tab.Background, "NativeTabHoverBackground"));
                        Brush("tab after pointer leave", tab.Background, prefix + "UnselectedBackground");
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
                    // An AlwaysSelected grid deselects a cell by selecting another row.
                    list.SelectedIndex = list is ListBox box && box.SelectionMode.HasFlag(SelectionMode.AlwaysSelected)
                        ? (index + 1) % count : -1;
                    Layout();
                    bool tile = item.Classes.Contains("repository-tile");
                    Brush("unselected foreground", caption.Foreground, tile || item.Classes.Contains("repository-group") ? RepositoryText : WindowText);
                    if (tile)
                    {
                        Grid content = RepositoryTile(item);
                        Brush("unselected tile", content.Background, "Transparent");
                        Hover(item, () => Brush("tile hover", content.Background, "DashboardStartBackground"),
                            () => Brush("tile pressed", content.Background, "DashboardStartBackground"));
                    }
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

    private static Grid RepositoryTile(Control item)
        => item.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Classes.Contains("repository-tile-content"));

    private void SelectedItem(Control item, SelectingItemsControl? list = null)
    {
        ComboBox? owner = list as ComboBox;
        bool grid = list?.Classes.Contains("gitextensions-data-grid-rows") == true;
        bool cell = list?.Classes.Contains("gitextensions-cell-select") == true;
        bool nativeList = list?.Classes.Contains("gitextensions-native-list-items") == true;
        bool suggestions = list?.Classes.Contains("gitextensions-directory-suggestions") == true;
        bool standard = list?.Classes.Contains("gitextensions-native-list-box-selection") == true;
        bool checkedList = list?.Classes.Contains("gitextensions-native-checked-list") == true;
        TreeView? ownerTree = item is TreeViewItem ? item.FindAncestorOfType<TreeView>() : null;
        bool nativeTree = ownerTree?.Classes.Contains("gitextensions-native-tree") == true;
        bool explorer = ownerTree?.Classes.Contains("gitextensions-explorer-tree") == true;
        (string active, string inactive, string foreground) = item switch
        {
            _ when item.Classes.Contains("repository-tile") || item.Classes.Contains("repository-group")
                => ("Transparent", "Transparent", "NativeSelectionForeground"),
            ComboBoxItem => ("NativeListBoxSelectionBackground", "NativeListBoxSelectionBackground", "NativeListBoxSelectionForeground"),
            TreeViewItem when explorer && ownerTree!.Classes.Contains("gitextensions-dialog-tree")
                => ("NativeDialogTreeSelectionBackground", "Transparent", "NativeDialogTreeSelectionForeground"),
            TreeViewItem when explorer => ("NativeTreeSelectionBackground",
                ownerTree!.Classes.Contains("gitextensions-hide-tree-selection") ? "Transparent" : "NativeTreeInactiveSelectionBackground",
                "NativeTreeSelectionForeground"),
            TreeViewItem when nativeTree => (Highlight, "InactiveSelectionBackground", "FileStatusSelectionForeground"),
            _ when list?.Classes.Contains("revision-grid") == true => ("DataGridViewSelectionBackground", "InactiveSelectionBackground", "RevisionSelectedSubject"),
            _ when list is { Name: "AutoComplete" } && list.FindAncestorOfType<GitUI.SpellChecker.EditNetSpell>() is not null
                => ("NativeSelectionBackground", Highlight, "NativeSelectionForeground"),
            _ when suggestions => ("NativeEditSelectionBackground", "NativeEditSelectionBackground", "NativeEditSelectionForeground"),
            _ when checkedList => ("NativeCheckedListSelectionBackground", "NativeCheckedListSelectionBackground", "NativeCheckedListSelectionForeground"),
            _ when nativeList => ("NativeListSelectionBackground", "NativeListInactiveSelectionBackground", WindowText),
            _ when standard => ("NativeListBoxSelectionBackground", "NativeListBoxSelectionBackground", "NativeListBoxSelectionForeground"),
            _ when grid => ("DataGridViewSelectionBackground", "DataGridViewSelectionBackground", "NativeSelectionForeground"),
            _ => ("NativeSelectionBackground", "InactiveSelectionBackground", "NativeSelectionForeground"),
        };
        ContentPresenter caption = Part<ContentPresenter>(item,
            item is TreeViewItem ? "PART_HeaderPresenter" : "PART_ContentPresenter");
        Border? tree = explorer ? Part<Border>(item, "PART_NativeSelectionBorder")
            : item is TreeViewItem && !nativeTree ? Part<Border>(item, "PART_LayoutRoot") : null;
        Border? selection = cell
            ? item.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("gitextensions-cell-highlight"))
            : tree;
        Require(item.Classes.Contains(":selected"), "selected");
        // A ComboBox keeps keyboard focus in its edit while the popup highlights the item.
        GitUI.UserControls.CaseSensitiveComboBox? completion = list is { Name: "Suggestions", Focusable: false }
            ? list.GetLogicalAncestors().OfType<GitUI.UserControls.CaseSensitiveComboBox>().FirstOrDefault() : null;
        if (completion is not null)
        {
            // Suggestions never take focus from the edit. The popup uses the inactive list highlight.
            Require(!item.Focusable, "non-focusable suggestion");
            active = inactive;
            foreground = WindowText;
        }

        if (item.Classes.Contains("repository-group"))
        {
            // Headers cannot take focus. The group task and chevron have their own keyboard targets.
            Require(!item.Focusable, "non-focusable repository header");
            Brush("selected header", caption.Background, "Transparent");
            Brush("selected header text", caption.Foreground, WindowText);
            Disable(item, () => Brush("disabled header", caption.Foreground, DisabledForeground));
            return;
        }

        Control target = (completion ?? owner) is { IsEditable: true } editOwner ? Part<TextBox>(editOwner, "PART_EditableTextBox") : owner ?? item;
        Focus(target, () =>
        {
            Require(item.IsEffectivelyVisible && item.Bounds.Height > 0, "visible selection");
            if (cell)
            {
                TextBlock selected = item.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("gitextensions-current-cell"));
                Brush("selected cell foreground", selected.Foreground, foreground);
                Brush("other cells", caption.Background, "WindowBackground");
                Brush("other cell text", caption.Foreground, WindowText);
            }
            else
            {
                Brush("selected foreground", caption.Foreground, foreground);
            }

            Brush("selected background", selection?.Background ?? caption.Background, active);
            Hover(item,
                () => Brush("selected hover", selection?.Background ?? caption.Background, active),
                () => Brush("selected pressed", selection?.Background ?? caption.Background, active));
        });
        Brush("inactive selection", selection?.Background ?? caption.Background, inactive);
        if (item.Classes.Contains("repository-tile"))
        {
            // The native owner-drawn tile paints its content rectangle, leaving the presenter transparent.
            Grid content = RepositoryTile(item);
            Brush("inactive tile", content.Background, "DashboardStartBackground");
            Focus(item, () =>
            {
                Brush("selected tile", content.Background, "DashboardStartBackground");
                Hover(item, () => Brush("selected tile hover", content.Background, "DashboardStartBackground"),
                    () => Brush("selected tile pressed", content.Background, "DashboardStartBackground"));
            });
        }

        Disable(checkedList && list is not null ? list : item, () =>
        {
            Brush("disabled item", caption.Foreground, checkedList ? "NativeGrayText" : DisabledForeground);
            if (checkedList)
            {
                Brush("disabled selection", caption.Background, "NativeCheckedListDisabledSelectionBackground");
            }
        });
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
            Brush($"{state} arrow", arrow.Foreground, button.TemplatedParent switch
            {
                ScrollBar { AllowAutoHide: false } when state == "hover" => "NativeScrollBarArrowHover",
                ScrollBar { AllowAutoHide: false, Minimum: 0, Maximum: 0 } => "NativeScrollBarNoRangeArrow",
                _ => "NativeScrollBarThumb",
            });
        }
    }

    private void SplitButtonState(SplitButton split)
    {
        Button primary = Part<Button>(split, "PART_PrimaryButton");
        Button secondary = Part<Button>(split, "PART_SecondaryButton");
        string foreground = split is NativeToolStripSplitButton { UseNativeToolStripLayout: true } ? "SourceControlText" : ControlForeground;
        Brush("enabled", split.Foreground, foreground);
        Require(primary.IsEffectivelyEnabled && secondary.IsEffectivelyEnabled, "enabled parts");
        if (split.Focusable)
        {
            Focus(split, () => Brush("focused", split.Foreground, foreground));
        }

        if (split is NativeToolStripSplitButton native && IsProfessionalToolbarItem(split))
        {
            // The Professional renderer paints behind both transparent button parts.
            Require(native.UseNativeToolStripLayout && !native.UseSystemVisualStyle, "explicit Professional split renderer");
            Hover(split, () =>
            {
                Brush("hover primary", Part<ContentPresenter>(primary, "PART_ContentPresenter").Background, "Transparent");
                Brush("hover arrow", Part<ContentPresenter>(secondary, "PART_ContentPresenter").Background, "Transparent");
                Brush("hover", native.ProfessionalSelectedBrush, "NativeMenuSelectedBackground");
                Brush("hover border", native.ProfessionalBorderBrush, "NativeMenuSelectedBorder");
                Brush("hover divider", native.ProfessionalSplitterBrush, "ProfessionalToolbarSplitter");
            }, () =>
            {
                Brush("pressed", native.ProfessionalPressedBrush, "ProfessionalToolbarPressed");
                Brush("pressed border", split.BorderBrush, "Transparent");
            });
        }
        else if (split.Classes.Contains("gitextensions-toolbar-button"))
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
        Brush("enabled arrow", arrow.Foreground, "NativeSpinnerArrow");
        Brush("enabled", chrome.Background, "NativeSpinnerBackground");
        Brush("enabled border", chrome.BorderBrush, "NativeSpinnerBorder");
        Hover(spinner, () =>
        {
            Brush("hover", chrome.Background, "NativeSpinnerHoverBackground");
            Brush("hover border", chrome.BorderBrush, "NativeSpinnerHoverBorder");
            Brush("hover arrow", arrow.Foreground, "NativeSpinnerHoverArrow");
        }, () =>
        {
            Brush("pressed", chrome.Background, "NativeSpinnerPressedBackground");
            Brush("pressed border", chrome.BorderBrush, "NativeSpinnerPressedBorder");
            Brush("pressed arrow", arrow.Foreground, "NativeSpinnerPressedArrow");
        });

        // UpDownBase disables its buttons together. A range limit affects only the spin direction.
        Disable((ButtonSpinner)spinner.TemplatedParent!, () =>
        {
            Brush("disabled", chrome.Background, "NativeSpinnerDisabledBackground");
            Brush("disabled border", chrome.BorderBrush, "NativeSpinnerDisabledBorder");
            Brush("disabled arrow", arrow.Foreground, "NativeSpinnerDisabledArrow");
        });
    }

    private void TextState(TextBox text)
    {
        bool readOnly = text.IsReadOnly;
        try
        {
            text.SetCurrentValue(TextBox.IsReadOnlyProperty, false);
            Layout();
            bool search = text.FindAncestorOfType<RepositoryList>() is not null && text.Name == "textBoxSearch";
            Border border = Part<Border>(text, search ? "NativeFrame" : "PART_BorderElement");
            bool embedded = text.TemplatedParent is ComboBox or NumericUpDown;
            bool transparent = embedded || text.Classes.Contains("gitextensions-borderless-readonly") || text.Classes.Contains("gitextensions-search-fixed-single");
            bool cleanup = text.Classes.Contains("gitextensions-cleanup-preview");
            // The stash message has a Designer-assigned Info background even when read-only.
            bool stash = text.Classes.Contains("gitextensions-stash-message");
            GitUI.SpellChecker.EditNetSpell? editor = text.FindAncestorOfType<GitUI.SpellChecker.EditNetSpell>();
            string? fixedFill = search ? "DashboardSearchBackground"
                : text.Classes.Contains("gitextensions-native-readonly-surface") ? "NativeDisabledEditBackground"
                : text.Classes.Contains("gitextensions-control-light-light-edit") ? "KnownColorControlLightLight"
                : stash ? "KnownColorInfo"
                : text.Classes.Contains("gitextensions-window-edit") ? "WindowBackground"
                : text.Classes.Contains("gitextensions-control-light-edit") ? "KnownColorControlLight"
                : text.Classes.Contains("gitextensions-control-edit") ? "KnownColorControl"
                : text.Classes.Contains("gitextensions-info-edit") ? "KnownColorInfo" : null;
            // The editable system combo supplies a separate fill inside the arrow well. The read-only edit inherits it.
            bool systemEdit = text.TemplatedParent is ComboBox combo && combo.Classes.Contains("gitextensions-system-combo");
            string background = systemEdit ? "WindowBackground" : editor is not null ? "CommitEditorBackground" : fixedFill ?? (transparent ? "Transparent" : cleanup ? "CleanupPreviewBackground" : TextBackground);
            Require(!text.IsReadOnly, "editable");
            Brush("editable", border.Background, background);
            string foreground = text.Classes.Contains("winforms-watermark") ? "KnownColorGrayText"
                : text.Classes.Contains("gitextensions-hotkey-assigned") ? "HotkeyAssignedForeground"
                : text.Classes.Contains("gitextensions-control-edit") ? "KnownColorControlText" : WindowText;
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

            void CheckFixedSingleFrame()
            {
                Brush("fixed single rim", Part<Border>(text, "NativeFrame").BorderBrush, "NativeFixedSingleBorder");
                Require(!Part<Border>(text, "NativeInnerRim").IsVisible, "no inner rim");
                Require(!Part<Border>(text, "NativeUnderline").IsVisible, "no accent underline");
            }

            string activeBorder = editor is null ? Highlight : "Transparent";
            Hover(text, () => Brush("hover", text.BorderBrush, activeBorder), () => Brush("pressed", text.BorderBrush, activeBorder));
            Focus(text, () =>
            {
                Brush("focus", text.BorderBrush, activeBorder);
                Brush("focus fill", border.Background, background);
                if (text.Classes.Contains("gitextensions-fixed-single"))
                {
                    CheckFixedSingleFrame();
                }
                else if (search || border.Child is NativeSingleLineEditChrome)
                {
                    Brush("focus rim", Part<Border>(text, "NativeFrame").BorderBrush, "NativeSearchRim");
                    Brush("focus underline", Part<Border>(text, "NativeUnderline").Background, "NativeSearchFocusedUnderline");
                }
                else if (text.TemplatedParent is NumericUpDown)
                {
                    Brush("embedded focus rim", border.BorderBrush, "Transparent");
                    Require(border.Child is null, "no inner spinner underline");
                }
                else if (!embedded && text.BorderThickness != default)
                {
                    Brush("focus rim", border.BorderBrush, "NativeEditFocusBorder");
                    Brush("focus underline", (border.Child as Border)?.Background, "NativeEditFocusUnderline");
                }
            });
            Brush("unfocused", text.BorderBrush, text.TemplatedParent is NumericUpDown || editor is not null ? "Transparent" : "ControlBorder");
            if (text.Classes.Contains("gitextensions-fixed-single"))
            {
                CheckFixedSingleFrame();
            }
            else if (search || border.Child is NativeSingleLineEditChrome)
            {
                Brush("unfocused underline", Part<Border>(text, "NativeUnderline").Background, "NativeSearchUnderline");
            }

            text.SetCurrentValue(TextBox.IsReadOnlyProperty, true);
            Layout();
            Require(text.IsReadOnly, "read only");
            Brush("read only", border.Background, editor is not null ? "CommitEditorReadOnlyBackground" : fixedFill ?? (cleanup ? "CleanupPreviewBackground" : transparent ? "Transparent"
                : text.Classes.Contains("gitextensions-native-readonly-edit") ? "NativeDisabledEditBackground"
                : text.Classes.Contains("plugin-setting-text") ? "SettingReadOnlyBackground" : "ReadOnlyTextInputBackground"));
            text.SetCurrentValue(TextBox.IsReadOnlyProperty, false);

            // The embedded edit takes its enabled state and watermark foreground from the owning combo.
            Disable(editor is not null ? editor : text.TemplatedParent is ComboBox owner ? owner : text, () =>
            {
                Require(!text.IsEffectivelyEnabled && text.Classes.Contains(":disabled"), "disabled edit");
                if (editor is not null)
                {
                    Require(text.IsReadOnly, "disabled editor is read only");
                    Brush("disabled foreground", text.Foreground, WindowText);
                    Brush("disabled background", border.Background, "CommitEditorReadOnlyBackground");
                    return;
                }

                Brush("disabled foreground", text.Foreground, text.Classes.Contains("plugin-setting-text") ? "NativeDisabledEditForeground" : DisabledForeground);
                Brush("disabled background", border.Background, search ? "DashboardSearchBackground" : stash ? "KnownColorInfo" : cleanup ? "CleanupPreviewBackground" : transparent ? "Transparent"
                    : text.Classes.Contains("gitextensions-native-disabled-edit") ? "NativeDisabledEditBackground"
                    : text.Classes.Contains("plugin-setting-number") && !text.Classes.Contains("plugin-setting-invalid") ? "NativeDisabledNumberEditBackground" : ControlBackground);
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
                bool checkedList = toggle.FindAncestorOfType<ListBox>()?.Classes.Contains("gitextensions-native-checked-list") == true;
                bool mixedList = value is null && checkedList;
                bool grid = toggle.Classes.Contains("gitextensions-grid-check");
                string selected = grid ? "GridCheckSelected" : "NativeToggleSelected";
                string fill = marked ? selected : grid ? "GridCheckBackground" : "NativeToggleBackground";
                Brush("indicator", indicator.Background, fill);
                Brush("border", indicator.BorderBrush, marked ? selected : "NativeToggleBorder");
                string? surface = toggle.Classes.Contains("gitextensions-reset-soft") ? "ResetSoft"
                    : toggle.Classes.Contains("gitextensions-reset-mixed") ? "ResetMixed"
                    : toggle.Classes.Contains("gitextensions-reset-hard") ? "ResetHard" : null;
                if (surface is not null)
                {
                    Brush("radio surface", Part<Grid>(toggle, "PART_RadioContent").Background, surface + "Background");
                }

                Brush("caption", toggle.Foreground, surface is null ? ControlForeground : surface + "Foreground");
                if (toggle is CheckBox)
                {
                    Require(Part<PathShape>(toggle, "PART_CheckGlyph").IsVisible == (value == true || mixedList), "check glyph");
                    Require(Part<Border>(toggle, "PART_IndeterminateGlyph").IsVisible == (value is null && !mixedList), "indeterminate glyph");
                }
                else
                {
                    Require(Part<Ellipse>(toggle, "PART_CheckedGlyph").IsVisible == marked, "radio glyph");
                }

                if (marked)
                {
                    Brush("marked glyph", Glyph(), mixedList ? "NativeToggleDisabledGlyph" : grid ? "GridCheckGlyph" : "HighlightForeground");
                }

                Hover(toggle,
                    () => Brush("hover", indicator.Background, marked ? "NativeToggleSelectedHover" : "NativeToggleHover"),
                    () => Brush("pressed", indicator.Background, marked ? "NativeToggleSelectedPressed" : "NativeTogglePressed"));
                Focus(toggle, () =>
                {
                    Brush("focus", indicator.Background, fill);
                    VerifyFocusCue();
                });
                Disable(toggle, () =>
                {
                    if (marked)
                    {
                        Brush("disabled glyph", Glyph(), toggle is RadioButton ? "NativeRadioInactiveCenter"
                            : checkedList && value == true ? "HighlightForeground" : "NativeToggleDisabledGlyph");
                    }

                    bool controlSurface = toggle.Classes.Contains("gitextensions-native-disabled-caption")
                        || toggle.FindAncestorOfType<GitUI.CommandsDialogs.SettingsDialog.SettingsPageBase>() is not null;
                    Brush("disabled caption", toggle.Foreground, controlSurface ? "KnownColorControlDark" : "NativeToggleDisabledText");
                    Brush("disabled indicator", indicator.Background, checkedList && value is not null ? fill : marked ? "NativeToggleDisabledFill"
                        : toggle is RadioButton ? "NativeRadioUncheckedDisabled" : ControlBackground);
                    if (checkedList && value is not null)
                    {
                        Brush("disabled indicator border", indicator.BorderBrush, marked ? selected : "NativeToggleBorder");
                    }
                });

                IBrush? Glyph() => toggle is RadioButton ? Part<Ellipse>(toggle, "PART_CheckedGlyph").Fill
                    : value is null && !mixedList ? Part<Border>(toggle, "PART_IndeterminateGlyph").Background : Part<PathShape>(toggle, "PART_CheckGlyph").Stroke;
            }
        }
        finally
        {
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, original);
        }
    }

    private static bool IsProfessionalToolbarItem(Control item)
        => item.Parent is StackPanel panel && panel.Classes.Contains("gitextensions-professional-toolbar");

    private void ToolStripButtonState(Button button, NativeToolStripButtonChrome chrome)
    {
        bool professional = IsProfessionalToolbarItem(button);
        string selected = professional ? "NativeMenuSelectedBackground" : "NativeToolStripButtonSelected";
        if (professional)
        {
            Require(!chrome.UseSystemVisualStyle, "explicit Professional renderer");
        }

        ContentPresenter caption = Part<ContentPresenter>(button, "PART_ContentPresenter");
        Brush("enabled", caption.Background, "Transparent");
        string foreground = button.Classes.Contains("filestatus-toolbar-item") ? button.Name switch
        {
            "btnUnequalChange" => "FileFilterRemoved",
            "btnOnlyB" => "FileFilterRenamed",
            "btnOnlyA" => "FileFilterModified",
            "btnSameChange" => "FileFilterAdded",
            _ => ControlForeground,
        } : button.Classes.Contains("gitextensions-source-caption") ? "SourceControlText" : ControlForeground;
        Brush("caption", caption.Foreground, foreground);
        if (button.Focusable)
        {
            Focus(button, () =>
            {
                Require(chrome.IsSelected, "toolbar keyboard selection");
                Brush("focused", chrome.SelectedBrush, selected);
            });
        }

        ToolbarHover(button, () =>
        {
            Require(chrome.IsSelected, "toolbar hover");
            Brush("hover", chrome.SelectedBrush, selected);
            Brush("hover border", chrome.BorderBrush, professional ? "NativeMenuSelectedBorder" : "NativeToolStripButtonBorder");
        }, () =>
        {
            Require(chrome.IsPressed, "toolbar pressed");
            Brush("pressed", chrome.PressedBrush, professional ? "ProfessionalToolbarPressed" : "NativeToolStripButtonPressed");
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
                    Brush(value ? "checked" : "unchecked", chrome.CheckedBrush, IsProfessionalToolbarItem(toggle) ? "Transparent" : "ToolStripCheckedBackground");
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
