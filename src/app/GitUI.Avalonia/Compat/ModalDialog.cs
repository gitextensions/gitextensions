using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Platform;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
/// Provides the thread-wide input blocking that WinForms applies to a modal message loop.
/// </summary>
internal sealed class ModalDialog : IDisposable
{
    private static readonly List<ModalDialog> Scopes = [];
    private static readonly Dictionary<Window, BlockedWindow> BlockedWindows = [];

    private readonly Window? _dialog;
    private readonly Window? _returnTo;
    private readonly IInputElement? _focused;

    private ModalDialog(Window? dialog, Window? returnTo)
    {
        _dialog = dialog;
        _returnTo = returnTo;
        if (returnTo?.FocusManager?.GetFocusedElement() is Visual focused && TopLevel.GetTopLevel(focused) == returnTo)
        {
            _focused = focused as IInputElement;
        }

        Scopes.Add(this);
        try
        {
            UpdateBlockedWindows();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static Window? ActiveWindow => Scopes.LastOrDefault(scope => scope._dialog?.IsVisible == true)?._dialog;

    internal static Window? ResolveOwner(WinFormsShims.IWin32Window? owner, IClassicDesktopStyleApplicationLifetime? desktop = null)
    {
        Window? window = owner switch
        {
            Window direct => direct,
            Visual visual => TopLevel.GetTopLevel(visual) as Window,
            null => ActiveWindow ?? FindActiveWindow()
                ?? (desktop ?? Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow,
            _ => ApplicationForms.FindWindow(owner.Handle),
        };

        return window is { IsVisible: true, PlatformImpl: not null } ? window : null;
    }

    internal static async Task<TResult?> ShowAsync<TResult>(Window dialog, Window? owner)
    {
        using ModalDialog scope = new(dialog, owner ?? FindActiveWindow());
        if (owner is not null && owner != dialog)
        {
            return await dialog.ShowDialog<TResult>(owner);
        }

        // Avalonia requires a visible owner for ShowDialog, including during startup.
        TaskCompletionSource closed = new();
        dialog.Closed += OnClosed;
        try
        {
            dialog.Show();
            await closed.Task;
            return default;
        }
        finally
        {
            dialog.Closed -= OnClosed;
        }

        void OnClosed(object? sender, EventArgs e) => closed.TrySetResult();
    }

    internal static ModalDialog? ForPicker(TopLevel? owner = null)
        => Application.Current is null ? null : new(dialog: null, owner as Window ?? FindActiveWindow());

    internal static void WindowOpened(Window window)
    {
        if (Scopes.Count > 0 && window != Scopes[^1]._dialog)
        {
            Block(window);
        }
    }

    internal static void WindowClosed(Window window)
    {
        if (BlockedWindows.Remove(window, out BlockedWindow? blocked))
        {
            blocked.Dispose();
        }
    }

    public void Dispose()
    {
        bool wasCurrent = Scopes.LastOrDefault() == this;
        if (!Scopes.Remove(this) || !wasCurrent)
        {
            return;
        }

        UpdateBlockedWindows();
        if (_returnTo is { IsVisible: true, IsEffectivelyEnabled: true, PlatformImpl: not null } && !BlockedWindows.ContainsKey(_returnTo))
        {
            _returnTo.Activate();
            _focused?.Focus();
        }
    }

    private static Window? FindActiveWindow()
        => ApplicationForms.GetWindows().LastOrDefault(window => window.IsVisible && window.IsActive);

    private static void UpdateBlockedWindows()
    {
        ModalDialog? scope = Scopes.LastOrDefault();
        foreach (Window window in BlockedWindows.Keys.ToArray())
        {
            if (scope is null || window == scope._dialog)
            {
                WindowClosed(window);
            }
        }

        if (scope is not null)
        {
            foreach (Window window in ApplicationForms.GetWindows().Where(window => window.IsVisible && window != scope._dialog))
            {
                Block(window);
            }
        }
    }

    private static void Block(Window window)
    {
        if (!BlockedWindows.ContainsKey(window))
        {
            BlockedWindows.Add(window, new BlockedWindow(window));
        }

        // Avalonia can re-enable a native owner when an inner dialog closes.
        if (window.PlatformImpl is { } platform)
        {
            SetNativeEnabled(platform, false);
        }
    }

    // Avalonia exposes native window input blocking only to the framework's own dialog implementation.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetEnabled")]
    private static extern void SetNativeEnabled(IWindowImpl platform, bool enabled);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_GotInputWhenDisabled")]
    private static extern Action? GetDisabledInputHandler(IWindowImpl platform);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_GotInputWhenDisabled")]
    private static extern void SetDisabledInputHandler(IWindowImpl platform, Action? handler);

    private sealed class BlockedWindow : IDisposable
    {
        private readonly Window _window;
        private readonly IDisposable? _enabled;
        private readonly Action? _gotInputWhenDisabled;

        internal BlockedWindow(Window window)
        {
            _window = window;
            _enabled = window.SetValue(InputElement.IsEnabledProperty, false, BindingPriority.Animation);
            if (window.PlatformImpl is { } platform)
            {
                _gotInputWhenDisabled = GetDisabledInputHandler(platform);
                SetDisabledInputHandler(platform, static () => Scopes.LastOrDefault()?._dialog?.Activate());
            }
        }

        public void Dispose()
        {
            if (_window.PlatformImpl is { } platform)
            {
                SetDisabledInputHandler(platform, _gotInputWhenDisabled);
                SetNativeEnabled(platform, !_window.OwnedWindows.Any(window => window.IsDialog));
            }

            _enabled?.Dispose();
        }
    }
}
