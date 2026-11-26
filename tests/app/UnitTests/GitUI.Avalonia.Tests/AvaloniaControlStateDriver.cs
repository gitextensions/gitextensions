using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitExtensions.ParityCapture;
using GitUI.AutoCompletion;
using GitUI.CommandsDialogs;
using GitUI.Editor;
using GitUI.SpellChecker;

namespace GitExtensionsTests;

internal sealed class AvaloniaControlStateDriver : IDisposable
{
    private readonly List<TopLevel> _externalTopLevels = [];
    private readonly List<Control> _popupSurfaceRoots = [];
    private readonly List<Action> _restoreActions = [];
    private readonly Control _root;
    private readonly TopLevel _topLevel;
    private Control? _referencePlacedPopupRoot;
    private bool _hasPopupFocusOwner;

    private AvaloniaControlStateDriver(Control root, TopLevel topLevel)
    {
        _root = root;
        _topLevel = topLevel;
    }

    public IReadOnlyList<TopLevel> ExternalTopLevels => _externalTopLevels;

    public IReadOnlyList<Control> PopupSurfaceRoots => _popupSurfaceRoots;

    public Control? PopupFocusOwner { get; private set; }

    public bool RequiresExternalSurfaceCapture => _externalTopLevels.Count > 0;

    public PixelRect GetCaptureBounds(Control popupRoot, PixelRect actualBounds)
    {
        if (!ReferenceEquals(popupRoot, _referencePlacedPopupRoot))
        {
            return actualBounds;
        }

        PixelPoint rootOrigin = _root.PointToScreen(default);
        PixelPoint rootCenter = _root.PointToScreen(new Point(
            Math.Max(1, Math.Floor(_root.Bounds.Width / 2)),
            Math.Max(1, Math.Floor(_root.Bounds.Height / 2))));
        PixelPoint topLevelOrigin = _topLevel.PointToScreen(default);
        PixelPoint normalizedCenter = new(
            topLevelOrigin.X + rootCenter.X - rootOrigin.X,
            topLevelOrigin.Y + rootCenter.Y - rootOrigin.Y);
        return new PixelRect(normalizedCenter, actualBounds.Size);
    }

    public static AvaloniaControlStateDriver Apply(Control root, CaptureStatePlan state)
    {
        TopLevel topLevel = TopLevel.GetTopLevel(root)
            ?? throw new AvaloniaCaptureStateUnsupportedException("The control is not attached to a headless top level.");
        AvaloniaControlStateDriver driver = new(root, topLevel);
        try
        {
            driver.ApplyRequestedSize(state);
            object? target = state.TargetField is null ? root : FindFieldValue(root, state.TargetField);
            if (target is null)
            {
                throw new AvaloniaCaptureStateUnsupportedException($"Field '{state.TargetField}' was not found.");
            }

            target = ResolveFrameworkSplitTarget(root, target);

            if (state.Kind != CaptureStateKind.Focus)
            {
                driver.FocusSourceDefault();
            }

            switch (state.Kind)
            {
                case CaptureStateKind.Normal:
                    if (root is EditNetSpell editNetSpell)
                    {
                        editNetSpell.Focus();
                    }

                    break;
                case CaptureStateKind.Focus:
                    driver.Focus(target);
                    break;
                case CaptureStateKind.Disabled:
                    driver.Disable(target);
                    break;
                case CaptureStateKind.ReadOnly:
                    driver.MakeReadOnly(target);
                    break;
                case CaptureStateKind.Checked:
                    driver.Check(target);
                    break;
                case CaptureStateKind.Expanded:
                    driver.Expand(target);
                    break;
                case CaptureStateKind.Hover:
                    driver.Hover(target);
                    break;
                case CaptureStateKind.Pressed:
                    driver.Press(target);
                    break;
                case CaptureStateKind.MenuOpen:
                    driver.OpenMenu(target);
                    break;
                case CaptureStateKind.MenuOpenHoveredOwner:
                    driver.Hover(target);
                    driver.OpenMenu(target, neutralizePointer: false);
                    break;
                default:
                    throw new AvaloniaCaptureStateUnsupportedException($"State kind '{state.Kind}' is not implemented.");
            }

            if (state.Kind == CaptureStateKind.Disabled
                && topLevel.FocusManager?.GetFocusedElement() is null)
            {
                driver.FocusSourceDefault();
            }

            Dispatcher.UIThread.RunJobs();
            return driver;
        }
        catch
        {
            driver.Dispose();
            throw;
        }
    }

    private void FocusSourceDefault()
    {
        // These source forms move focus during their asynchronous load. Their settled normal
        // state must retain that product focus rather than restart tab navigation.
        if (_root.GetType().FullName is
            "GitUI.CommandsDialogs.FormBrowse" or
            "GitUI.CommandsDialogs.FormCommit" or
            "GitUI.CommandsDialogs.BrowseDialog.DashboardControl.Dashboard" or
            "GitUI.CommandsDialogs.RepoHosting.ViewPullRequestsForm")
        {
            return;
        }

        object? preferred = _root.GetType().FullName switch
        {
            "GitExtensions.Plugins.Gource.GourceStart" => FindFieldValue(_root, "button1"),
            "GitUI.CommandsDialogs.FormApplyPatch" => FindFieldValue(_root, "PatchFile"),
            "GitUI.CommandsDialogs.FormArchive" => FindFieldValue(_root, "buttonArchiveRevision"),
            "GitUI.CommandsDialogs.FormCherryPick" =>
                FindFieldValue(_root, "lvParentsList") is Control { IsEffectivelyVisible: true } parentList
                    ? parentList
                    : FindFieldValue(_root, "cbxAutoCommit"),
            "GitUI.CommandsDialogs.FormClone" => FindFieldValue(_root, "Ok"),
            "GitUI.CommandsDialogs.FormDeleteRemoteBranch" => FindFieldValue(_root, "Branches"),
            "GitUI.CommandsDialogs.FormCreateBranch" => FindFieldValue(_root, "BranchNameTextBox"),
            "GitUI.CommandsDialogs.FormCheckoutBranch" => FindFieldValue(_root, "Branches"),
            "GitUI.CommandsDialogs.FormDeleteBranch" => FindFieldValue(_root, "Delete"),
            "GitUI.CommandsDialogs.FormInit" => FindFieldValue(_root, "Init"),
            "GitUI.CommandsDialogs.FormPull" or
            "GitUI.CommandsDialogs.FormPush" => FindFieldValue(_root, "_NO_TRANSLATE_Remotes"),
            "GitUI.CommandsDialogs.FormRebase" => FindFieldValue(_root, "cboBranches"),
            "GitUI.CommandsDialogs.FormRemotes" => FindFieldValue(_root, "Remotes"),
            "GitUI.CommandsDialogs.FormSettings" => FindFieldValue(_root, "textBoxFind"),
            "GitUI.LeftPanel.RepoObjectsTree" => FindFieldValue(_root, "treeMain"),
            "GitUI.CommandsDialogs.FormSparseWorkingCopy" =>
                ((FormSparseWorkingCopy)_root).GetTestAccessor().SeparatorAfterHeader,
            "GitUI.UserControls.BranchSelector" => FindFieldValue(_root, "LocalBranch"),
            "GitUI.UserControls.InteractiveGitActionControl" => FindFieldValue(_root, "ButtonContainer"),
            "GitUI.UserControls.Settings.SettingsCheckBox" => FindFieldValue(_root, "checkBox"),
            "GitUI.UserControls.CaseSensitiveComboBox" or
            "GitUI.UserControls.WatermarkComboBox" or
            "GitUI.UserControls.WaitSpinner" => _root,
            _ => null,
        };
        Control? focusTarget = preferred as Control;
        if (focusTarget?.Focusable != true
            || !focusTarget.IsEffectivelyVisible
            || !focusTarget.IsEffectivelyEnabled)
        {
            focusTarget = EnumerateLogicalControls(_root)
                .Where(control => control.Focusable && control.IsEffectivelyVisible && control.IsEffectivelyEnabled)
                .OrderBy(KeyboardNavigation.GetTabIndex)
                .FirstOrDefault();
        }

        focusTarget?.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();
    }

    private void ApplyRequestedSize(CaptureStatePlan state)
    {
        if (state.WidthDip is not int width || state.HeightDip is not int height)
        {
            return;
        }

        double originalWidth = _root.Width;
        double originalHeight = _root.Height;
        _root.Width = width;
        _root.Height = height;
        Dispatcher.UIThread.RunJobs();
        _restoreActions.Add(() =>
        {
            _root.Width = originalWidth;
            _root.Height = originalHeight;
        });
    }

    // parity-scaffolding: The original FileStatusList has one FileStatusListView while the
    // Avalonia twin uses separate list/tree visuals; drive whichever native visual owns that state.
    private static object ResolveFrameworkSplitTarget(Control root, object target)
    {
        if (root is FormBrowse browse
            && target is MenuItem { Name: "navigateToolStripMenuItem" or "viewToolStripMenuItem" } menuItem)
        {
            // The source FormBrowse field names identify its main-menu entries. The Avalonia
            // main-menu entries are owned by FormBrowseMenus, while the first same-named
            // fields found by reflection belong to the revision-grid context menu.
            return browse.mainMenuStrip.Items.OfType<MenuItem>()
                .Single(item => item.Name == menuItem.Name);
        }

        if (target is Control { Name: "FileStatusListView", IsEffectivelyVisible: false }
            && EnumerateLogicalControls(root).FirstOrDefault(
                control => control.Name == "tvDiffFiles" && control.IsEffectivelyVisible) is Control activeDiffTree)
        {
            return activeDiffTree;
        }

        return target;
    }

    public void Dispose()
    {
        for (int i = _restoreActions.Count - 1; i >= 0; i--)
        {
            _restoreActions[i]();
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static object? FindFieldValue(Control root, string fieldName)
    {
        foreach (Control owner in EnumerateFieldControls(root))
        {
            for (Type? type = owner.GetType(); type is not null; type = type.BaseType)
            {
                FieldInfo? field = type.GetField(
                    fieldName,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (field is not null)
                {
                    return field.GetValue(owner);
                }
            }
        }

        return EnumerateLogicalControls(root).FirstOrDefault(control => control.Name == fieldName);
    }

    private static IEnumerable<Control> EnumerateFieldControls(Control root)
    {
        HashSet<Control> visited = new(ReferenceEqualityComparer.Instance);
        return Enumerate(root);

        IEnumerable<Control> Enumerate(Control control)
        {
            if (!visited.Add(control))
            {
                yield break;
            }

            yield return control;
            for (Type? type = control.GetType(); type is not null; type = type.BaseType)
            {
                foreach (FieldInfo field in type.GetFields(
                             BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (field.GetValue(control) is not Control child)
                    {
                        continue;
                    }

                    foreach (Control descendant in Enumerate(child))
                    {
                        yield return descendant;
                    }
                }
            }
        }
    }

    private static IEnumerable<Control> EnumerateLogicalControls(Control root)
    {
        yield return root;
        foreach (Control child in root.GetLogicalChildren().OfType<Control>())
        {
            foreach (Control descendant in EnumerateLogicalControls(child))
            {
                yield return descendant;
            }
        }
    }

    private void Check(object target)
    {
        ToggleButton? toggle = target as ToggleButton;
        if (toggle is null && target is Control composite)
        {
            ToggleButton[] descendants = EnumerateLogicalControls(composite)
                .OfType<ToggleButton>()
                .Take(2)
                .ToArray();
            if (descendants.Length == 1)
            {
                toggle = descendants[0];
            }
        }

        if (toggle is null)
        {
            throw new AvaloniaCaptureStateUnsupportedException(
                "The checked state requires a ToggleButton or a composite control with one ToggleButton.");
        }

        bool? previous = toggle.IsChecked;
        toggle.IsChecked = toggle.IsThreeState ? null : true;
        _restoreActions.Add(() => toggle.IsChecked = previous);
    }

    private void Disable(object target)
    {
        if (target is not Control control)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The disabled state requires a Control.");
        }

        bool previous = control.IsEnabled;
        control.IsEnabled = false;
        _restoreActions.Add(() => control.IsEnabled = previous);
    }

    private void MakeReadOnly(object target)
    {
        if (target is not TextBox textBox)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The read-only state requires a TextBox.");
        }

        bool previous = textBox.IsReadOnly;
        bool wasFocused = textBox.IsKeyboardFocusWithin;
        textBox.IsReadOnly = true;
        Dispatcher.UIThread.RunJobs();
        if (wasFocused && !textBox.IsKeyboardFocusWithin)
        {
            textBox.Focus();
        }

        _restoreActions.Add(() => textBox.IsReadOnly = previous);
    }

    private void Expand(object target)
    {
        Control? control = target as Control;
        TreeViewItem? treeItem = control as TreeViewItem
            ?? (control is null ? null : EnumerateLogicalControls(control).OfType<TreeViewItem>().FirstOrDefault());
        if (treeItem is not null)
        {
            bool previous = treeItem.IsExpanded;
            treeItem.IsExpanded = true;
            _restoreActions.Add(() => treeItem.IsExpanded = previous);
            return;
        }

        Expander? expander = control as Expander
            ?? (control is null ? null : EnumerateLogicalControls(control).OfType<Expander>().FirstOrDefault());
        if (expander is null)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The expanded state requires a populated TreeViewItem or Expander.");
        }

        bool wasExpanded = expander.IsExpanded;
        expander.IsExpanded = true;
        _restoreActions.Add(() => expander.IsExpanded = wasExpanded);
    }

    private void Focus(object target)
    {
        if (target is not Control control)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The focused state requires a focusable Control.");
        }

        ActivateContainingTabs(control);

        // WinForms Control.Focus does not move the pointer. Use the editor's own keyboard
        // focus path so a focused FileViewer does not also expose its hover-only toolbar.
        if (control is FileViewer fileViewer && fileViewer.IsEffectivelyVisible)
        {
            fileViewer.FocusViewer();
            Dispatcher.UIThread.RunJobs();
            if (IsFocusWithin(control))
            {
                return;
            }
        }

        if (control is GitUI.UserControls.Settings.SettingsCheckBox settingsCheckBox)
        {
            Control checkBox = settingsCheckBox.GetTestAccessor().CheckBox;
            checkBox.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            if (IsFocusWithin(control))
            {
                return;
            }
        }

        if (IsFocusWithin(control))
        {
            return;
        }

        MethodInfo? hostedFocusMethod = control.GetType().GetMethod(
            nameof(InputElement.Focus),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null);
        if (!control.Focusable
            && hostedFocusMethod?.ReturnType == typeof(bool)
            && hostedFocusMethod.Invoke(control, null) is true)
        {
            Dispatcher.UIThread.RunJobs();
            if (IsFocusWithin(control))
            {
                return;
            }
        }

        if (!control.Focusable
            && control.IsEffectivelyVisible
            && control.Bounds.Width > 0
            && control.Bounds.Height > 0)
        {
            Point point = GetCenter(control);
            _topLevel.MouseMove(point, RawInputModifiers.None);
            _topLevel.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            _topLevel.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            if (IsFocusWithin(control))
            {
                return;
            }
        }

        Control? focusTarget = control.Focusable && control.IsEffectivelyVisible
            ? control
            : control.GetVisualDescendants()
                .OfType<Control>()
                .FirstOrDefault(candidate => candidate.Focusable && candidate.IsEffectivelyVisible);
        if (focusTarget is null)
        {
            throw new AvaloniaCaptureStateUnsupportedException(
                "The focused state requires a focusable Control or generated focusable descendant.");
        }

        focusTarget.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();
        if (!IsFocusWithin(control))
        {
            throw new AvaloniaCaptureStateUnsupportedException(
                $"The headless focus manager did not focus the requested {control.GetType().FullName} "
                + $"named '{control.Name}' (visible={control.IsEffectivelyVisible}, enabled={control.IsEffectivelyEnabled}, "
                + $"bounds={control.Bounds}).");
        }
    }

    private bool IsFocusWithin(Control control)
    {
        IInputElement? focusedElement = _topLevel.FocusManager?.GetFocusedElement();
        return ReferenceEquals(focusedElement, control)
            || (focusedElement is Visual focusedVisual
                && focusedVisual.GetVisualAncestors().Contains(control));
    }

    private void ActivateContainingTabs(Control control)
    {
        TabItem[] tabItems = new[] { control }.Concat(control.GetLogicalAncestors().OfType<Control>())
            .OfType<TabItem>()
            .Reverse()
            .ToArray();
        foreach (TabItem tabItem in tabItems)
        {
            TabControl? tabControl = tabItem.GetLogicalAncestors().OfType<TabControl>().FirstOrDefault();
            if (tabControl is null || ReferenceEquals(tabControl.SelectedItem, tabItem))
            {
                continue;
            }

            object? previous = tabControl.SelectedItem;
            tabControl.SelectedItem = tabItem;
            Dispatcher.UIThread.RunJobs();
            _restoreActions.Add(() => tabControl.SelectedItem = previous);
        }
    }

    private void Hover(object target)
    {
        OpenPointerOwner(target);
        Control control = RequireVisibleControl(target, "hover");
        IInputElement? focusedElement = _topLevel.FocusManager?.GetFocusedElement();
        Point point = GetCenter(control);
        _restoreActions.Add(() => _topLevel.MouseMove(new Point(-1, -1), RawInputModifiers.None));
        _topLevel.MouseMove(point, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        if (!control.IsPointerOver)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The headless pointer did not enter the requested Control.");
        }

        if (focusedElement is Control focusedControl
            && !ReferenceEquals(_topLevel.FocusManager?.GetFocusedElement(), focusedElement))
        {
            focusedControl.Focus();
        }
    }

    private void OpenPointerOwner(object target)
    {
        if (target is not MenuItem row)
        {
            return;
        }

        // A declared popup row is not yet a visual child. Open its actual owning
        // menu before driving input, retaining the original handlers and collection.
        ContextMenu? contextMenu = EnumerateLogicalControls(_root)
            .Select(control => control.ContextMenu)
            .OfType<ContextMenu>()
            .FirstOrDefault(menu => HasMenuRow(menu, row));
        if (contextMenu is not null && !contextMenu.IsOpen)
        {
            OpenMenu(contextMenu);
        }

        Control? flyoutOwner = EnumerateLogicalControls(_root)
            .FirstOrDefault(control => GetFlyout(control) is MenuFlyout menu && HasMenuRow(menu.Items, row));
        MenuFlyout? owningFlyout = flyoutOwner is null ? null : GetFlyout(flyoutOwner) as MenuFlyout;
        if (flyoutOwner is not null && owningFlyout is not null)
        {
            OpenMenu(flyoutOwner);
        }

        ItemsControl? owningMenu = contextMenu;
        owningMenu ??= EnumerateLogicalControls(_root).OfType<Menu>().FirstOrDefault(menu => HasMenuRow(menu, row));
        MenuItem[] owners = owningFlyout is not null
            ? EnumerateMenuOwners(owningFlyout.Items, row).ToArray()
            : owningMenu is null
                ? row.GetLogicalAncestors().OfType<MenuItem>().Reverse().ToArray()
                : EnumerateMenuOwners(owningMenu.Items, row).ToArray();
        foreach (MenuItem owner in owners)
        {
            if (!owner.IsSubMenuOpen)
            {
                OpenMenu(owner);
            }
        }
    }

    private static IEnumerable<MenuItem> EnumerateMenuOwners(IEnumerable<object?> items, MenuItem row)
    {
        // Closed submenu containers have no logical ancestry until their popup opens.
        foreach (MenuItem child in items.OfType<MenuItem>().Where(child => HasMenuRow(child, row)))
        {
            yield return child;
            foreach (MenuItem descendant in EnumerateMenuOwners(child.Items, row))
            {
                yield return descendant;
            }
        }
    }

    private static bool HasMenuRow(ItemsControl owner, MenuItem expected) => HasMenuRow(owner.Items, expected);

    private static bool HasMenuRow(IEnumerable<object?> items, MenuItem expected)
    {
        return items.Any(item => ReferenceEquals(item, expected)
            || (item is ItemsControl child && HasMenuRow(child, expected)));
    }

    private void OpenMenu(object target, bool neutralizePointer = true)
    {
        if (!_hasPopupFocusOwner && _root is FormBrowse)
        {
            // Native ToolStrip popups retain the previously focused HWND. Preserve
            // the observed owner before Avalonia enters a separate popup focus scope.
            PopupFocusOwner = _topLevel.FocusManager?.GetFocusedElement() as Control;
            _hasPopupFocusOwner = true;
        }

        if (target is ListBox { Name: "AutoComplete" } && _root is EditNetSpell editNetSpell)
        {
            OpenAutoComplete(editNetSpell);
            return;
        }

        if (target is ComboBox comboBox)
        {
            bool comboPrevious = comboBox.IsDropDownOpen;
            try
            {
                // The source branch filter populates its list in DropDown. Let the
                // twin's real DropDownOpened handler run before judging its items.
                comboBox.IsDropDownOpen = true;
                Dispatcher.UIThread.RunJobs();
                if (comboBox.ItemCount == 0)
                {
                    throw new AvaloniaCaptureStateUnsupportedException(
                        "The requested ComboBox popup remained unpopulated after opening.");
                }

                if (!comboBox.IsDropDownOpen)
                {
                    throw new AvaloniaCaptureStateUnsupportedException("The requested ComboBox popup declined to open.");
                }

                TrackExternalTopLevels(comboBox);
                if (_externalTopLevels.Count == 0 && _popupSurfaceRoots.Count == 0)
                {
                    throw new AvaloniaCaptureStateUnsupportedException(
                        "The ComboBox opened without exposing a rendered popup surface.");
                }

                _restoreActions.Add(() => comboBox.IsDropDownOpen = comboPrevious);
                return;
            }
            catch
            {
                // Apply cannot return a disposable driver on failure, so this owned
                // popup also needs its normal rollback on the unsupported path.
                comboBox.IsDropDownOpen = comboPrevious;
                Dispatcher.UIThread.RunJobs();
                throw;
            }
        }

        if (target is ContextMenu contextMenu)
        {
            // parity-scaffolding: Exercise the grid-owned ContextMenu through Avalonia's real popup surface.
            Control owner = EnumerateLogicalControls(_root)
                .FirstOrDefault(control => ReferenceEquals(control.ContextMenu, contextMenu))
                ?? throw new AvaloniaCaptureStateUnsupportedException("The ContextMenu is not attached to a control in the captured view.");
            _restoreActions.Add(contextMenu.Close);
            if (_root is EditNetSpell spellEditor)
            {
                spellEditor.CheckSpelling();
                int previousCaretIndex = spellEditor.CaretIndex;
                int wordStart = FindFirstWordStart(spellEditor.Text);
                spellEditor.CaretIndex = Math.Min(wordStart + 2, spellEditor.Text.Length);
                _restoreActions.Add(() => spellEditor.CaretIndex = Math.Min(previousCaretIndex, spellEditor.Text.Length));
            }

            owner.RaiseEvent(new ContextRequestedEventArgs());
            Dispatcher.UIThread.RunJobs();
            RequireOpenContextMenu(contextMenu);
            PlaceContextMenuAtReferenceCapturePoint(contextMenu);
            Dispatcher.UIThread.RunJobs();
            PrepareLongOverlayOwner(contextMenu);
            contextMenu.Open(owner);
            Dispatcher.UIThread.RunJobs();
            int previousPopupCount = _popupSurfaceRoots.Count;
            TrackExternalTopLevels(contextMenu);
            if (_popupSurfaceRoots.Count > previousPopupCount)
            {
                _referencePlacedPopupRoot = _popupSurfaceRoots[previousPopupCount];
            }

            return;
        }

        if (target is Control { ContextMenu: { } attachedContextMenu })
        {
            _restoreActions.Add(attachedContextMenu.Close);
            ((Control)target).RaiseEvent(new ContextRequestedEventArgs());
            Dispatcher.UIThread.RunJobs();
            RequireOpenContextMenu(attachedContextMenu);
            PrepareLongOverlayOwner(attachedContextMenu);
            attachedContextMenu.Open((Control)target);
            Dispatcher.UIThread.RunJobs();
            TrackExternalTopLevels(attachedContextMenu);
            return;
        }

        static int FindFirstWordStart(string text)
        {
            int index = 0;
            while (index < text.Length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            return index;
        }

        if (target is Control controlWithFlyout && GetFlyout(controlWithFlyout) is PopupFlyoutBase flyout)
        {
            IInputElement? previouslyFocusedElement = _topLevel.FocusManager?.GetFocusedElement();
            if (!flyout.IsOpen)
            {
                // Register before opening: unsupported layout or popup tracking must
                // still retire only the real flyout this state driver opened.
                _restoreActions.Add(flyout.Hide);
            }

            flyout.ShowAt(controlWithFlyout);
            Dispatcher.UIThread.RunJobs();
            if (!flyout.IsOpen)
            {
                throw new AvaloniaCaptureStateUnsupportedException("The headless flyout did not open.");
            }

            TrackPopup(flyout.Popup);
            if (previouslyFocusedElement is Control previouslyFocusedControl)
            {
                // WinForms keeps focus on the pre-existing control when a ToolStripDropDown
                // is opened by pointer. ShowAt otherwise gives the first Avalonia flyout item
                // keyboard focus, which changes both the product state and captured visual.
                previouslyFocusedControl.Focus();
                Dispatcher.UIThread.RunJobs();
            }

            return;
        }

        MenuItem? menuItem = target switch
        {
            MenuItem direct => direct,
            Control control => EnumerateLogicalControls(control).OfType<MenuItem>().FirstOrDefault(),
            _ => null
        };
        if (menuItem is null)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The open-menu state requires a ComboBox, Menu, or MenuItem.");
        }

        ContextMenu? owningContextMenu = EnumerateLogicalControls(_root)
            .Select(control => control.ContextMenu)
            .OfType<ContextMenu>()
            .FirstOrDefault(contextMenu => ContainsMenuItem(contextMenu, menuItem));
        if (owningContextMenu is not null && !owningContextMenu.IsOpen)
        {
            Control owner = EnumerateLogicalControls(_root)
                .First(control => ReferenceEquals(control.ContextMenu, owningContextMenu));
            _restoreActions.Add(owningContextMenu.Close);
            owner.RaiseEvent(new ContextRequestedEventArgs());
            Dispatcher.UIThread.RunJobs();
            RequireOpenContextMenu(owningContextMenu);
            owningContextMenu.Open(owner);
            Dispatcher.UIThread.RunJobs();
        }

        if (owningContextMenu is not null
            && (!menuItem.IsEffectivelyVisible || menuItem.Bounds.Width <= 0 || menuItem.Bounds.Height <= 0))
        {
            // parity-scaffolding: Headless OverlayPopupHost clips long menus to the tiny standalone owner;
            // reparent the actual product item into a compact Menu on a taller real owner viewport.
            if (_topLevel is not Window captureWindow)
            {
                throw new AvaloniaCaptureStateUnsupportedException(
                    "The requested menu item needs a taller owner-hosted viewport, but the capture top level is not a Window.");
            }

            double originalHeight = captureWindow.Height;
            int originalIndex = owningContextMenu.Items.IndexOf(menuItem);
            owningContextMenu.Close();
            owningContextMenu.Items.RemoveAt(originalIndex);
            captureWindow.Height = Math.Max(originalHeight, 700);
            object? originalContent = captureWindow.Content;
            if (originalContent is not Control originalControl)
            {
                throw new AvaloniaCaptureStateUnsupportedException(
                    "The requested menu item needs a real owner-hosted menu, but the capture window content is not a Control.");
            }

            Menu captureMenu = new() { ItemsSource = new[] { menuItem } };
            DockPanel.SetDock(captureMenu, Dock.Top);
            DockPanel captureHost = new();
            captureHost.Children.Add(captureMenu);
            captureWindow.Content = null;
            Dispatcher.UIThread.RunJobs();
            captureHost.Children.Add(originalControl);
            captureWindow.Content = captureHost;
            Dispatcher.UIThread.RunJobs();
            captureWindow.CaptureRenderedFrame();
            Dispatcher.UIThread.RunJobs();
            _restoreActions.Add(() =>
            {
                menuItem.IsSubMenuOpen = false;
                captureMenu.ItemsSource = null;
                captureHost.Children.Remove(originalControl);
                captureWindow.Content = originalContent;
                owningContextMenu.Items.Insert(originalIndex, menuItem);
                captureWindow.Height = originalHeight;
            });
        }

        // parity-scaffolding: A headless overlay can open underneath the last synthetic pointer
        // position and select a dynamic child that the equivalent WinForms ShowDropDown leaves idle.
        if (neutralizePointer)
        {
            _topLevel.MouseMove(new Point(-1, -1), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        bool previous = menuItem.IsSubMenuOpen;
        _restoreActions.Add(() => menuItem.IsSubMenuOpen = previous);
        menuItem.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();
        if (!menuItem.IsSubMenuOpen)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The headless menu did not open.");
        }

        if (!menuItem.IsEffectivelyVisible || menuItem.Bounds.Width <= 0 || menuItem.Bounds.Height <= 0)
        {
            throw new AvaloniaCaptureStateUnsupportedException(
                "The requested menu item was not realized in the opened menu, so its popup surface cannot be captured honestly.");
        }

        if (neutralizePointer)
        {
            _topLevel.MouseMove(new Point(-1, -1), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        TrackExternalTopLevels(menuItem);

        static bool ContainsMenuItem(ItemsControl owner, MenuItem expected)
        {
            foreach (object? item in owner.Items)
            {
                if (ReferenceEquals(item, expected)
                    || (item is ItemsControl child && ContainsMenuItem(child, expected)))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private void PlaceContextMenuAtReferenceCapturePoint(ContextMenu contextMenu)
    {
        PlacementMode originalPlacement = contextMenu.Placement;
        Control? originalPlacementTarget = contextMenu.PlacementTarget;
        Rect? originalPlacementRect = contextMenu.PlacementRect;
        PopupAnchor originalPlacementAnchor = contextMenu.PlacementAnchor;
        PopupGravity originalPlacementGravity = contextMenu.PlacementGravity;

        // The WinForms capture driver opens a requested ContextMenuStrip at the captured
        // root's client-area centre. Use the equivalent native popup placement rather than
        // letting a synthetic ContextRequested event choose the selected row's pointer anchor.
        contextMenu.Placement = PlacementMode.AnchorAndGravity;
        contextMenu.PlacementTarget = _root;
        contextMenu.PlacementRect = new Rect(
            Math.Max(1, Math.Floor(_root.Bounds.Width / 2)),
            Math.Max(1, Math.Floor(_root.Bounds.Height / 2)),
            0,
            0);
        contextMenu.PlacementAnchor = PopupAnchor.TopLeft;
        contextMenu.PlacementGravity = PopupGravity.BottomRight;
        _restoreActions.Add(() =>
        {
            contextMenu.Placement = originalPlacement;
            contextMenu.PlacementTarget = originalPlacementTarget;
            contextMenu.PlacementRect = originalPlacementRect;
            contextMenu.PlacementAnchor = originalPlacementAnchor;
            contextMenu.PlacementGravity = originalPlacementGravity;
        });
    }

    // parity-scaffolding: The headless backend must use its real OverlayPopupHost, but unlike a
    // desktop screen it constrains that host to the standalone owner. Give long product menus a
    // screen-sized viewport while retaining the component's measured size for the paired crop.
    private static void RequireOpenContextMenu(ContextMenu contextMenu)
    {
        // parity-scaffolding: Opening can cancel or close the product menu. Never override
        // that decision with a direct Open and record a state users cannot actually reach.
        if (!contextMenu.IsOpen)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The requested context menu declined to open in the current control state.");
        }
    }

    private void PrepareLongOverlayOwner(ContextMenu contextMenu)
    {
        if (_topLevel is not Window captureWindow)
        {
            return;
        }

        contextMenu.Measure(Size.Infinity);
        if (contextMenu.DesiredSize.Height <= captureWindow.Bounds.Height)
        {
            return;
        }

        double originalWindowHeight = captureWindow.Height;
        double originalMenuMaxHeight = contextMenu.MaxHeight;
        double originalWidth = _root.Width;
        double originalHeight = _root.Height;
        HorizontalAlignment originalHorizontalAlignment = _root.HorizontalAlignment;
        VerticalAlignment originalVerticalAlignment = _root.VerticalAlignment;
        _root.Width = _root.Bounds.Width;
        _root.Height = _root.Bounds.Height;
        _root.HorizontalAlignment = HorizontalAlignment.Left;
        _root.VerticalAlignment = VerticalAlignment.Top;
        captureWindow.Height = Math.Max(originalWindowHeight, 900);
        contextMenu.MaxHeight = 900;
        Dispatcher.UIThread.RunJobs();
        _restoreActions.Add(() =>
        {
            captureWindow.Height = originalWindowHeight;
            contextMenu.MaxHeight = originalMenuMaxHeight;
            _root.Width = originalWidth;
            _root.Height = originalHeight;
            _root.HorizontalAlignment = originalHorizontalAlignment;
            _root.VerticalAlignment = originalVerticalAlignment;
        });
    }

    private static FlyoutBase? GetFlyout(Control control)
        => control switch
        {
            Button button => button.Flyout,
            SplitButton splitButton => splitButton.Flyout,
            _ => null
        };

    private void TrackExternalTopLevels(Control popupOwner)
    {
        TrackPopupHost(popupOwner);

        if (popupOwner is ItemsControl itemsControl)
        {
            foreach (Control subItem in EnumerateMenuItems(itemsControl))
            {
                TrackTopLevel(TopLevel.GetTopLevel(subItem));
            }
        }

        Control[] controls = EnumerateLogicalControls(popupOwner)
            .Concat(popupOwner.GetVisualDescendants().OfType<Control>())
            .ToArray();
        foreach (Control control in controls)
        {
            TrackTopLevel(TopLevel.GetTopLevel(control));
            if (control is Popup popup)
            {
                TrackPopup(popup);
            }
        }

        if (_externalTopLevels.Count == 0)
        {
            if (_popupSurfaceRoots.Count == 0)
            {
                throw new AvaloniaCaptureStateUnsupportedException(
                    "The requested popup opened without a capturable popup host.");
            }
        }

        static IEnumerable<Control> EnumerateMenuItems(ItemsControl owner)
        {
            foreach (Control item in owner.Items.OfType<Control>())
            {
                yield return item;
                if (item is not ItemsControl childItemsControl)
                {
                    continue;
                }

                foreach (Control descendant in EnumerateMenuItems(childItemsControl))
                {
                    yield return descendant;
                }
            }
        }
    }

    // parity-scaffolding: Avalonia exposes popup placement publicly but keeps the created
    // IPopupHost internal; the capture harness needs that actual host, never a fabricated surface.
    private void TrackPopupHost(Control popupOwner)
    {
        FieldInfo? popupField = null;
        for (Type? type = popupOwner.GetType(); type is not null && popupField is null; type = type.BaseType)
        {
            popupField = type.GetField("_popup", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        }

        if (popupField?.GetValue(popupOwner) is not Popup popup)
        {
            return;
        }

        TrackPopup(popup);
    }

    private void TrackPopup(Popup popup)
    {
        PropertyInfo? hostProperty = typeof(Popup).GetProperty("Host", BindingFlags.Instance | BindingFlags.NonPublic);
        object? popupHost = hostProperty?.GetValue(popup);
        if (popupHost is TopLevel popupTopLevel)
        {
            TrackTopLevel(popupTopLevel);
        }
        else if (popupHost is Control popupSurfaceRoot
                 && !_popupSurfaceRoots.Contains(popupSurfaceRoot, ReferenceEqualityComparer.Instance))
        {
            _popupSurfaceRoots.Add(popupSurfaceRoot);
        }

        if (popup.Child is Control child)
        {
            TrackTopLevel(TopLevel.GetTopLevel(child));
        }
    }

    private void TrackTopLevel(TopLevel? topLevel)
    {
        if (topLevel is not null
            && !ReferenceEquals(topLevel, _topLevel)
            && !_externalTopLevels.Contains(topLevel, ReferenceEqualityComparer.Instance))
        {
            _externalTopLevels.Add(topLevel);
        }
    }

    private void OpenAutoComplete(EditNetSpell editNetSpell)
    {
        string previousText = editNetSpell.Text;
        int previousCaretIndex = editNetSpell.CaretIndex;
        EditNetSpellTestSupport.Accessor accessor = editNetSpell.GetSpellTestAccessor();

        editNetSpell.Text = "Br";
        editNetSpell.CaretIndex = editNetSpell.Text.Length;
        accessor.ShowAutoCompleteForCapture(
        [
            new AutoCompleteWord("BranchParser"),
            new AutoCompleteWord("BranchPolicy"),
        ]);
        Dispatcher.UIThread.RunJobs();
        if (!accessor.IsAutoCompleteVisible)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The native autocomplete list did not open.");
        }

        _restoreActions.Add(() =>
        {
            accessor.CloseAutoComplete();
            editNetSpell.Text = previousText;
            editNetSpell.CaretIndex = Math.Min(previousCaretIndex, editNetSpell.Text.Length);
        });
    }

    private void Press(object target)
    {
        Control control = RequireVisibleControl(target, "pressed");
        Point point = GetCenter(control);
        _topLevel.MouseMove(point, RawInputModifiers.None);
        _topLevel.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        _restoreActions.Add(() =>
        {
            Point outside = new(-1, -1);
            _topLevel.MouseUp(outside, MouseButton.Left, RawInputModifiers.None);
            if (_topLevel.IsVisible)
            {
                _topLevel.MouseMove(outside, RawInputModifiers.None);
            }
        });
    }

    private static Control RequireVisibleControl(object target, string stateName)
    {
        if (target is not Control { IsVisible: true } control || control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
        {
            throw new AvaloniaCaptureStateUnsupportedException($"The {stateName} state requires a visible Control with layout bounds.");
        }

        return control;
    }

    private Point GetCenter(Control control)
    {
        Point localCenter = new(control.Bounds.Width / 2, control.Bounds.Height / 2);
        return control.TranslatePoint(localCenter, _topLevel)
            ?? throw new AvaloniaCaptureStateUnsupportedException("The requested Control cannot be translated to headless coordinates.");
    }
}

internal sealed class AvaloniaCaptureStateUnsupportedException(string message) : Exception(message);
