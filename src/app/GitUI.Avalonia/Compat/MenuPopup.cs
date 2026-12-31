using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace GitUI.Compat;

internal static class MenuPopup
{
    internal static bool TryInvokeShortcut(MenuItem item, KeyEventArgs args, Action? updateStatus = null)
    {
        // InputGesture displays a closed menu's ShortcutKeys but does not register an accelerator.
        if (args.Handled || item.InputGesture?.Matches(args) != true)
        {
            return false;
        }

        updateStatus?.Invoke();
        if (!item.IsVisible || !item.IsEffectivelyEnabled)
        {
            return false;
        }

        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        return true;
    }

    internal static void SelectSubMenuItem(MenuFlyout menu, MenuItem parent, string header)
    {
        // Avalonia keeps separate selections in the flyout presenter and the nested menu.
        if (menu.IsOpen && menu.Popup.Child is MenuFlyoutPresenter presenter)
        {
            // Opening may have populated and resized the parent after the flyout's first layout.
            presenter.UpdateLayout();
            presenter.SelectedItem = parent;
            parent.IsSubMenuOpen = true;
            MenuItem child = parent.Items.OfType<MenuItem>().First(item => Equals(item.Header, header));
            parent.SelectedItem = child;
            child.Focus(NavigationMethod.Directional);
        }
    }

    // ToolStrip dismisses the current dropdown on Alt down, before a title mnemonic arrives.
    internal static bool IsAltPress(KeyEventArgs args)
        => args.Key is Key.LeftAlt or Key.RightAlt && args.KeyModifiers is KeyModifiers.Alt or KeyModifiers.None;

    internal static IDisposable? HandleDismissalFromOwner(Control owner, Control popupContent, Func<bool> dismiss)
    {
        if (TopLevel.GetTopLevel(owner) is not { } root)
        {
            return null;
        }

        // Transient menus preserve the owner's focus. Handle Escape and Alt there while
        // leaving keyboard input inside the popup to its own menu presenter.
        root.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        return Disposable.Create(() => root.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown));

        void OnKeyDown(object? sender, KeyEventArgs args)
        {
            if ((IsAltPress(args) || (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None))
                && args.Source is Visual source && ReferenceEquals(TopLevel.GetTopLevel(source), root)
                && !source.GetSelfAndVisualAncestors().Contains(popupContent) && dismiss())
            {
                args.Handled = true;
            }
        }
    }

    internal static void InvokeAfterClose(Action close, Action command)
    {
        // Avalonia raises Click before the popup has finished dismissing.
        close();
        Dispatcher.UIThread.Post(command);
    }
}
