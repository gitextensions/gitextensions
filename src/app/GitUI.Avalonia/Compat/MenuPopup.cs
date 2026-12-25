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
    internal static IDisposable? HandleEscapeFromOwner(Control owner, Control popupContent, Func<bool> dismiss)
    {
        if (TopLevel.GetTopLevel(owner) is not { } root)
        {
            return null;
        }

        // Transient menus preserve the owner's focus. Handle Escape there while
        // leaving keyboard input inside the popup to its own menu presenter.
        root.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        return Disposable.Create(() => root.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown));

        void OnKeyDown(object? sender, KeyEventArgs args)
        {
            if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None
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
