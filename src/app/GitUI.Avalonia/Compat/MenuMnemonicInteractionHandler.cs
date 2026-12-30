using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace GitUI.Compat;

/// <summary>
///  Supplies ToolStrip character mnemonics while retaining native menu activation and navigation.
/// </summary>
internal sealed class MenuMnemonicInteractionHandler(bool isContextMenu)
    : ToolStripMenuInteractionHandler(isContextMenu), IMenuInteractionHandler
{
    private MenuBase? _menu;
    private IDisposable? _disabledSelection;
    private KeyModifiers _modifiers;
    private string? _handledText;
    private TopLevel? _titleInputRoot;
    private IPointer? _pressedTitlePointer;

    void IMenuInteractionHandler.Attach(MenuBase menu)
    {
        _menu = menu;
        _modifiers = KeyModifiers.None;
        _handledText = null;
        menu.AddHandler(InputElement.KeyDownEvent, PreviewKeyDown, RoutingStrategies.Tunnel);
        menu.AddHandler(InputElement.KeyUpEvent, PreviewKeyUp, RoutingStrategies.Tunnel);
        menu.AddHandler(InputElement.TextInputEvent, PreviewTextInput, RoutingStrategies.Tunnel);
        menu.AddHandler(MenuItem.SubmenuOpenedEvent, OnSubmenuOpened);
        if (menu is ContextMenu or MenuFlyoutPresenter)
        {
            _disabledSelection = WinFormsToolStripMenuSizer.TrackDisabledRows(menu, menu);
        }

        if (menu is Menu && TopLevel.GetTopLevel(menu) is { } root)
        {
            _titleInputRoot = root;
            menu.AddHandler(InputElement.PointerPressedEvent, PreviewTitlePressed, RoutingStrategies.Tunnel);
            menu.AddHandler(InputElement.PointerReleasedEvent, PreviewTitleReleased, RoutingStrategies.Tunnel);
            menu.AddHandler(MenuBase.ClosedEvent, ResetTitlePress);
            root.AddHandler(InputElement.PointerReleasedEvent, PreviewTitleReleased, RoutingStrategies.Tunnel);
        }

        Attach(menu);
    }

    void IMenuInteractionHandler.Detach(MenuBase menu)
    {
        menu.RemoveHandler(InputElement.KeyDownEvent, PreviewKeyDown);
        menu.RemoveHandler(InputElement.KeyUpEvent, PreviewKeyUp);
        menu.RemoveHandler(InputElement.TextInputEvent, PreviewTextInput);
        menu.RemoveHandler(MenuItem.SubmenuOpenedEvent, OnSubmenuOpened);
        _disabledSelection?.Dispose();
        _disabledSelection = null;
        if (_titleInputRoot is { } root)
        {
            root.RemoveHandler(InputElement.PointerReleasedEvent, PreviewTitleReleased);
            menu.RemoveHandler(InputElement.PointerPressedEvent, PreviewTitlePressed);
            menu.RemoveHandler(InputElement.PointerReleasedEvent, PreviewTitleReleased);
            menu.RemoveHandler(MenuBase.ClosedEvent, ResetTitlePress);
            _titleInputRoot = null;
            _pressedTitlePointer = null;
        }

        Detach(menu);
        _menu = null;
        _modifiers = KeyModifiers.None;
        _handledText = null;
    }

    // Transient toolbar menus retain focus on a control outside the presenter.
    internal IDisposable TrackOwnerInput(TopLevel root, MenuFlyoutPresenter presenter, Func<bool> isActive)
    {
        _modifiers = KeyModifiers.None;
        _handledText = null;
        root.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        root.AddHandler(InputElement.KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
        root.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
        return Disposable.Create(() =>
        {
            root.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            root.RemoveHandler(InputElement.KeyUpEvent, OnKeyUp);
            root.RemoveHandler(InputElement.TextInputEvent, OnTextInput);
        });

        bool FromOwner(RoutedEventArgs args)
            => ReferenceEquals(_menu, presenter) && presenter.IsEffectivelyVisible && isActive()
                && args.Source is Visual source && ReferenceEquals(TopLevel.GetTopLevel(source), root)
                && GetMenuItem(source) is null
                && !source.GetSelfAndVisualAncestors().Any(item => item is MenuBase or MenuItem);

        void OnKeyDown(object? sender, KeyEventArgs args)
        {
            if (args.Key is not (Key.Escape or Key.LeftAlt or Key.RightAlt) && FromOwner(args))
            {
                ProcessKeyDown(args, presenter);
            }
        }

        void OnKeyUp(object? sender, KeyEventArgs args)
        {
            if (FromOwner(args))
            {
                PreviewKeyUp(sender, args);
            }
        }

        void OnTextInput(object? sender, TextInputEventArgs args)
        {
            if (FromOwner(args))
            {
                ProcessTextInput(args, presenter, consumeUnmatched: true);
            }
        }
    }

    private static void OnSubmenuOpened(object? sender, RoutedEventArgs e)
    {
        // A submenu's rows render in its popup, outside the menu title's hit-test area.
        if (e.Source is MenuItem { IsSubMenuOpen: true } owner
            && owner.GetVisualDescendants().OfType<Popup>().FirstOrDefault(popup => ReferenceEquals(popup.TemplatedParent, owner))?.Child is { } surface)
        {
            _ = WinFormsToolStripMenuSizer.TrackDisabledRows(owner, surface);
        }
    }

    private void PreviewTitlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse && e.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
            && e.Source is Visual source
            && source.GetSelfAndVisualAncestors().OfType<MenuItem>().FirstOrDefault() is { IsTopLevel: true, HasSubMenu: true } title
            && ReferenceEquals(title.Parent, _menu))
        {
            _pressedTitlePointer = e.Pointer;
        }
    }

    private void PreviewTitleReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _pressedTitlePointer) || e.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }

        _pressedTitlePointer = null;

        // X11 and Wayland deliver the button release to the title's window even over a native popup.
        if (_menu is not Menu { IsOpen: true, SelectedItem: MenuItem { IsSubMenuOpen: true } title } menu
            || e.Source is not ILogical source || ReferenceEquals(menu, source) || menu.IsLogicalAncestorOf(source))
        {
            return;
        }

        Popup? popup = title.GetVisualDescendants().OfType<Popup>().FirstOrDefault(item => item.IsOpen);
        if (popup?.Child is { } surface
            && surface.InputHitTest(e.GetPosition(surface)) is Visual hit
            && TopLevel.GetTopLevel(surface) is { } popupRoot
            && hit.GetSelfAndVisualAncestors().OfType<MenuItem>().FirstOrDefault() is { IsEffectivelyEnabled: true, HasSubMenu: false } command)
        {
            PointerPoint point = e.GetCurrentPoint(popupRoot);
            PointerReleasedEventArgs release = new(command, e.Pointer, popupRoot, point.Position, e.Timestamp,
                point.Properties, e.KeyModifiers, e.InitialPressMouseButton);
            command.RaiseEvent(release);
            e.Handled = release.Handled;
        }
    }

    private void ResetTitlePress(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(e.Source, _menu))
        {
            _pressedTitlePointer = null;
        }
    }

    private void PreviewKeyDown(object? sender, KeyEventArgs e)
        => ProcessKeyDown(e, e.Source);

    private void ProcessKeyDown(KeyEventArgs e, object? mnemonicSource)
    {
        _modifiers = e.KeyModifiers;
        _handledText = null;
        if (_menu is ContextMenu or MenuFlyoutPresenter && MenuPopup.IsAltPress(e))
        {
            _menu.Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && GetMenuItem(e.Source) is { IsTopLevel: false, IsSubMenuOpen: true } owner)
        {
            // Pointer expansion can leave focus on the submenu owner. ToolStrip closes the
            // active dropdown and restores that owner's selection on the previous level.
            owner.SetCurrentValue(MenuItem.IsSubMenuOpenProperty, false);
            owner.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)
            && e.KeySymbol is { Length: 1 } text && ProcessMnemonic(mnemonicSource, text[0]))
        {
            _handledText = text;
            e.Handled = true;
        }
    }

    private void PreviewKeyUp(object? sender, KeyEventArgs e)
    {
        _modifiers = e.KeyModifiers;
        _handledText = null;
    }

    private void PreviewTextInput(object? sender, TextInputEventArgs e)
        => ProcessTextInput(e, e.Source, consumeUnmatched: false);

    private void ProcessTextInput(TextInputEventArgs e, object? mnemonicSource, bool consumeUnmatched)
    {
        if (e.Text is not { Length: 1 } text)
        {
            return;
        }

        if (string.Equals(_handledText, text, StringComparison.Ordinal))
        {
            _handledText = null;
            e.Handled = true;
            return;
        }

        _handledText = null;

        // WinForms keeps ordinary character input in an open transient menu even if no row matches.
        e.Handled = ProcessMnemonic(mnemonicSource, text[0])
            || (consumeUnmatched && !char.IsControl(text[0]) && (_modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0);
    }

    internal void ActivateAccessKey(MenuItem item)
        => AccessKeyPressed(_menu, new RoutedEventArgs { Source = item });

    private static MenuItem? GetMenuItem(object? source)
        => source as MenuItem
            ?? (source as StyledElement)?.GetLogicalAncestors().OfType<MenuItem>().FirstOrDefault();

    private bool ProcessMnemonic(object? source, char character)
    {
        bool isOpen = _menu is MenuFlyoutPresenter
            ? _menu.FindLogicalAncestorOfType<Popup>()?.IsOpen == true
            : _menu?.IsOpen == true;
        if (!isOpen || char.IsControl(character)
            || (_modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0
            || source is TextBox
            || (source is StyledElement element && element.GetLogicalAncestors().OfType<TextBox>().Any()))
        {
            return false;
        }

        MenuItem? sourceItem = GetMenuItem(source);
        SelectingItemsControl level = sourceItem is { IsSubMenuOpen: true }
            ? sourceItem
            : sourceItem?.Parent as SelectingItemsControl ?? _menu!;
        while (level.SelectedItem is MenuItem { IsSubMenuOpen: true } open)
        {
            level = open;
        }

        (MenuItem Item, string Text)[] candidates = level.Items.OfType<MenuItem>()
            .Where(item => item.IsEffectivelyVisible && item.IsEffectivelyEnabled
                && item.Header is string { Length: > 0 })
            .Select(item => (item, AvaloniaTranslationUtils.ToWinFormsMnemonics((string)item.Header!)))
            .ToArray();
        MenuItem[] matches = candidates.Where(candidate => ToolStripMnemonic.IsMnemonic(character, candidate.Text))
            .Select(candidate => candidate.Item).ToArray();
        if (matches.Length == 0)
        {
            matches = candidates.Where(candidate => ToolStripMnemonic.IsPseudoMnemonic(character, candidate.Text))
                .Select(candidate => candidate.Item).ToArray();
            if (matches.Length == 0)
            {
                return false;
            }
        }

        if (matches.Length == 1)
        {
            // The framework owns checking, Click, submenu focus and dismissal.
            ActivateAccessKey(matches[0]);
        }
        else
        {
            int current = Array.IndexOf(matches, level.SelectedItem as MenuItem);
            MenuItem next = matches[(current + 1) % matches.Length];
            level.SelectedItem = next;
            next.Focus(NavigationMethod.Tab);
        }

        return true;
    }
}
