using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace GitUI.Compat;

/// <summary>
///  Shares the original MultiSelectTreeView range selection between the native file presenters.
/// </summary>
internal sealed class FileRangeSelection
{
    private readonly ItemsControl _view;
    private object? _anchor;
    private (IPointer Pointer, object Item)? _deferredClick;
    private Gesture? _gesture;

    internal FileRangeSelection(ItemsControl view)
    {
        _view = view;
        if (view is TreeView tree)
        {
            tree.AddHandler(InputElement.KeyDownEvent, OnTreeRangeKeyDown, RoutingStrategies.Tunnel);
        }
    }

    private SelectionMode Mode => _view is TreeView tree ? tree.SelectionMode : ((ListBox)_view).SelectionMode;

    private IList? SelectedItems => _view is TreeView tree ? tree.SelectedItems : ((ListBox)_view).SelectedItems;

    private void OnTreeRangeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Shift || e.Key is not (Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            || !Mode.HasFlag(SelectionMode.Multiple) || GetRow(e.Source as Visual) is not TreeViewItem caret)
        {
            return;
        }

        TreeViewItem[] rows = [.. GetRows(_view).Select(row => row.Row).OfType<TreeViewItem>()
            .Where(row => row.IsEffectivelyVisible && row.IsEffectivelyEnabled)];
        int current = Array.IndexOf(rows, caret);
        if (current < 0)
        {
            return;
        }

        int next = e.Key switch
        {
            Key.Home => 0,
            Key.End => rows.Length - 1,
            Key.Up => Math.Max(0, current - 1),
            Key.Down => Math.Min(rows.Length - 1, current + 1),
            Key.PageUp => Math.Max(0, current - GetPageStep(caret)),
            _ => Math.Min(rows.Length - 1, current + GetPageStep(caret)),
        };
        if (next != current)
        {
            // Avalonia's TreeView loses Shift while moving focus. Its focus handler can extend the original range when Shift is retained.
            TreeViewItem target = rows[next];
            target.Focus(NavigationMethod.Directional, e.KeyModifiers);
            GetRowHeader(target)?.BringIntoView();
        }

        e.Handled = true;
    }

    private int GetPageStep(TreeViewItem caret)
    {
        if (_view.FindDescendantOfType<ScrollContentPresenter>() is not { Bounds.Height: > 0 } viewport
            || GetRowHeader(caret) is not { Bounds.Height: > 0 } header)
        {
            return 0;
        }

        // The source TreeView advances one page with one fully visible item of overlap.
        return Math.Max(0, (int)(viewport.Bounds.Height / header.Bounds.Height) - 1);
    }

    /// <summary>Classifies the press before the native control can change selection.</summary>
    internal bool Begin(PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse
            || e.GetCurrentPoint(_view).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
        {
            return false;
        }

        End();
        if (e.Source is not Visual source
            || source.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null
            || GetRow(source) is not { DataContext: { } item } row
            || SelectedItems is not { } selected)
        {
            return false;
        }

        KeyModifiers modifiers = e.KeyModifiers;
        if (source.FindAncestorOfType<ToggleButton>(includeSelf: true) is { } toggle)
        {
            // MultiSelectTreeView.OnMouseDown also hit-tests the node under the expander.
            // Keep the chevron's own toggle, without starting a range or a file drag.
            if (toggle is NativeTreeExpander { IsEffectivelyEnabled: true } && modifiers == KeyModifiers.None
                && _view is TreeView tree && row is TreeViewItem { IsSelected: false })
            {
                tree.SelectedItem = item;
                row.Focus(NavigationMethod.Pointer);
            }

            return false;
        }

        const KeyModifiers addModifiers = KeyModifiers.Control | KeyModifiers.Meta;
        if ((modifiers & ~(addModifiers | KeyModifiers.Shift)) != KeyModifiers.None)
        {
            return selected.Count > 0;
        }

        if (!Mode.HasFlag(SelectionMode.Multiple))
        {
            return true;
        }

        if (modifiers == KeyModifiers.None && selected.Contains(item))
        {
            if (selected.Count > 1)
            {
                // Native presenters collapse an existing group on press. The source defers that action until release.
                _deferredClick = (e.Pointer, item);
                row.Focus(NavigationMethod.Pointer);
                e.Handled = true;
            }

            return true;
        }

        object anchor = modifiers.HasFlag(KeyModifiers.Shift)
            ? _anchor ?? GetRow(TopLevel.GetTopLevel(_view)?.FocusManager?.GetFocusedElement() as Visual)?.DataContext ?? item
            : item;
        _anchor = anchor;
        _gesture = new Gesture(e.Pointer, item, anchor, (modifiers & addModifiers) != KeyModifiers.None ? [.. selected.Cast<object>()] : []);
        return false;
    }

    /// <summary>Cancels the deferred click when the pointer starts a file drop.</summary>
    internal void BeginFileDrop() => _deferredClick = null;

    /// <summary>Records the framework's ordinary single-press selection for drag backtracking.</summary>
    /// <returns>The tree row that retained the native caret when Ctrl-click removed it from the selection.</returns>
    internal object? ConfirmPress()
    {
        if (_gesture is { PressSelection: null } gesture && SelectedItems is { } selected)
        {
            gesture.PressSelection = [.. selected.Cast<object>()];
            if (_view is TreeView && gesture.BaseSelection.Contains(gesture.PressedItem)
                && !gesture.PressSelection.Contains(gesture.PressedItem))
            {
                return gesture.PressedItem;
            }
        }

        return null;
    }

    /// <summary>Extends the native selection over visible items while the original pointer remains held.</summary>
    internal void Move(PointerEventArgs e)
    {
        if (_gesture is not { PressSelection: { } pressSelection } gesture || e.Pointer != gesture.Pointer)
        {
            return;
        }

        if (!e.GetCurrentPoint(_view).Properties.IsLeftButtonPressed || !_view.IsEffectivelyVisible)
        {
            End();
            return;
        }

        if (SelectedItems is not { } selected
            || _view.FindDescendantOfType<ScrollContentPresenter>() is not { } viewport)
        {
            return;
        }

        List<(object Item, Control? Row)> rows = [.. GetRows(_view)];
        int pressedIndex = rows.FindIndex(row => ReferenceEquals(row.Item, gesture.PressedItem));
        if (pressedIndex < 0)
        {
            End();
            return;
        }

        double pointerY = e.GetPosition(viewport).Y;
        int targetIndex = GetTargetIndex(rows, viewport, pointerY);
        if (targetIndex < 0 || (targetIndex == pressedIndex && !gesture.Dragging))
        {
            return;
        }

        if (!gesture.Dragging)
        {
            gesture.Pointer.Capture(_view);
            gesture.Dragging = true;
        }

        int anchorIndex = rows.FindIndex(row => ReferenceEquals(row.Item, gesture.Anchor));
        if (anchorIndex < 0)
        {
            anchorIndex = pressedIndex;
        }

        int first = Math.Min(anchorIndex, targetIndex);
        int last = Math.Max(anchorIndex, targetIndex);
        HashSet<object> target = targetIndex == pressedIndex
            ? [.. pressSelection]
            : [.. gesture.BaseSelection, .. rows.Skip(first).Take(last - first + 1).Select(row => row.Item)];
        foreach (object item in selected.Cast<object>().Where(item => !target.Contains(item)).ToArray())
        {
            selected.Remove(item);
        }

        foreach (object item in target.Where(item => !selected.Contains(item)))
        {
            selected.Add(item);
        }

        if (rows[targetIndex].Row is { } targetRow)
        {
            targetRow.Focus(NavigationMethod.Pointer);
            if (pointerY < 0 || pointerY >= viewport.Bounds.Height)
            {
                GetRowHeader(targetRow)?.BringIntoView();
            }
        }
        else if (_view is ListBox list)
        {
            list.ScrollIntoView(rows[targetIndex].Item);
        }

        e.Handled = true;
    }

    /// <summary>Applies the original single-click selection when no drag started.</summary>
    internal void Release(PointerReleasedEventArgs e)
    {
        if (_deferredClick is { } click && click.Pointer == e.Pointer && SelectedItems is { } selected)
        {
            _anchor = click.Item;
            foreach (object other in selected.Cast<object>().Where(item => !ReferenceEquals(item, click.Item)).ToArray())
            {
                selected.Remove(other);
            }
        }

        End();
    }

    /// <summary>Ends the gesture and releases capture acquired for range selection.</summary>
    internal void End()
    {
        _deferredClick = null;
        Gesture? gesture = _gesture;
        _gesture = null;
        if (gesture is { Dragging: true } && gesture.Pointer.Captured == _view)
        {
            gesture.Pointer.Capture(null);
        }
    }

    private Control? GetRow(Visual? source)
        => _view is TreeView
            ? source?.FindAncestorOfType<TreeViewItem>(includeSelf: true)
            : source?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    private static Control? GetRowHeader(Control? row)
        => row is TreeViewItem
            ? row.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(border => border.Name == "PART_LayoutRoot" && border.TemplatedParent == row)
            : row;

    private static IEnumerable<(object Item, Control? Row)> GetRows(ItemsControl items)
    {
        for (int i = 0; i < items.Items.Count; i++)
        {
            Control? row = items.ContainerFromIndex(i);
            if (items.Items[i] is not { } item)
            {
                continue;
            }

            yield return (item, row);
            if (row is TreeViewItem { IsExpanded: true } parent)
            {
                foreach (var child in GetRows(parent))
                {
                    yield return child;
                }
            }
        }
    }

    private static int GetTargetIndex(List<(object Item, Control? Row)> rows, ScrollContentPresenter viewport, double y)
    {
        int first = -1;
        int last = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            Control? header = GetRowHeader(rows[i].Row);
            if (header?.TranslatePoint(default, viewport) is not { } position)
            {
                continue;
            }

            double bottom = position.Y + header.Bounds.Height;
            if (bottom <= 0 || position.Y >= viewport.Bounds.Height)
            {
                continue;
            }

            if (y >= position.Y && y < bottom)
            {
                return i;
            }

            if (first < 0)
            {
                first = i;
            }

            last = i;
        }

        if (y < 0 && first >= 0)
        {
            return Math.Max(0, first - 1);
        }

        if (y >= viewport.Bounds.Height && last >= 0)
        {
            return Math.Min(rows.Count - 1, last + 1);
        }

        return last == rows.Count - 1 ? last : -1;
    }

    private sealed record Gesture(IPointer Pointer, object PressedItem, object Anchor, object[] BaseSelection)
    {
        public bool Dragging { get; set; }

        public object[]? PressSelection { get; set; }
    }
}
