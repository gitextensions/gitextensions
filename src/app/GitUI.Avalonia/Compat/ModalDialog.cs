using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
/// Provides the thread-wide input blocking that WinForms applies to a modal message loop.
/// </summary>
internal sealed class ModalDialog : IDisposable
{
    private static readonly List<ModalDialog> Scopes = [];
    private static readonly Dictionary<Window, (AvaloniaModalInput Input, int Count)> BlockedWindows = [];

    private readonly List<Window> _blocked = [];
    private readonly Window? _dialog;
    private readonly Window? _returnTo;

    static ModalDialog()
    {
        Window.OwnerProperty.Changed.Subscribe(change =>
        {
            // Avalonia recomputes native enablement when a child is assigned or removed.
            KeepBlocked(change.GetOldValue<WindowBase?>());
            KeepBlocked(change.GetNewValue<WindowBase?>());
        });
    }

    private ModalDialog(Window? dialog, Window? returnTo)
    {
        _dialog = dialog;
        _returnTo = returnTo;

        Scopes.Add(this);
        try
        {
            foreach (Window window in ApplicationForms.GetWindows().Where(window => window.IsVisible && window != dialog).ToArray())
            {
                if (!BlockedWindows.TryGetValue(window, out var block))
                {
                    // A menu command can enter a modal loop before Avalonia dismisses the popup.
                    // Close it here, after the command has read its activation modifiers.
                    foreach (Popup popup in window.OpenedPopups.ToArray())
                    {
                        if (popup.PlacementTarget is MenuItem item)
                        {
                            item.FindLogicalAncestorOfType<WinFormsControls.MenuStrip>()?.Close();
                        }
                    }

                    block = (new AvaloniaModalInput(window, ActivateModal), 0);
                }

                BlockedWindows[window] = (block.Input, block.Count + 1);
                _blocked.Add(window);
                block.Input.BlockNativeInput();
            }

            // A Click can enter this modal loop before Avalonia finishes releasing the owner's pointer.
            ApplicationForms.ReleasePointerCaptures(_blocked);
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
        Window? window = GetOwnerWindow(owner, desktop);
        return window is { IsVisible: true, PlatformImpl: not null } ? window : null;
    }

    private static Window? GetOwnerWindow(WinFormsShims.IWin32Window? owner, IClassicDesktopStyleApplicationLifetime? desktop)
        => owner switch
        {
            Window direct => direct,
            Visual visual => ApplicationForms.FindTopLevel(visual) as Window,
            null => ActiveWindow ?? FindActiveWindow()
                ?? (desktop ?? Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow,
            _ => ApplicationForms.FindWindow(owner.Handle),
        };

    internal static async Task<TResult?> ShowAsync<TResult>(Window dialog, Window? owner)
    {
        using ModalDialog scope = new(dialog, owner ?? FindActiveWindow());
        if (owner is not null && owner != dialog)
        {
            TResult? result = await dialog.ShowDialog<TResult>(owner);
            return owner.PlatformImpl is null ? default : result;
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

    internal static TResult Show<TResult>(
        WinFormsShims.IWin32Window? owner,
        Func<Window?, Task<TResult>> show,
        TResult canceled,
        IClassicDesktopStyleApplicationLifetime? desktop = null,
        Window? dialog = null)
    {
        Window? ownerWindow = null;
        TResult result = DispatcherPump.Wait(ShowWithOwnerAsync);

        // Close all can close the owner in the same dispatcher turn that accepted the prompt.
        return ownerWindow is { PlatformImpl: null } ? canceled : result;

        Task<TResult> ShowWithOwnerAsync()
        {
            ownerWindow = GetOwnerWindow(owner, desktop);
            if (owner is not null && ownerWindow is { PlatformImpl: null })
            {
                return Task.FromResult(canceled);
            }

            if (ownerWindow is { IsVisible: false } || ownerWindow == dialog)
            {
                ownerWindow = null;
            }

            return show(ownerWindow);
        }
    }

    internal static ModalDialog? ForPicker(TopLevel? owner)
        => Application.Current is null ? null : new(dialog: null, owner as Window ?? FindActiveWindow());

    public void Dispose()
    {
        bool wasCurrent = Scopes.LastOrDefault() == this;
        if (!Scopes.Remove(this))
        {
            return;
        }

        foreach (Window window in _blocked)
        {
            var block = BlockedWindows[window];
            if (block.Count == 1)
            {
                BlockedWindows.Remove(window);
                block.Input.Dispose();
            }
            else
            {
                BlockedWindows[window] = (block.Input, block.Count - 1);
                block.Input.BlockNativeInput();
            }
        }

        if (wasCurrent && _returnTo is { IsVisible: true, IsEffectivelyEnabled: true, PlatformImpl: not null }
            && !BlockedWindows.ContainsKey(_returnTo))
        {
            // The backend's activation callback restores the window's saved focus scope.
            _returnTo.Activate();
        }
    }

    private static void ActivateModal() => Scopes.LastOrDefault()?._dialog?.Activate();

    private static Window? FindActiveWindow()
        => ApplicationForms.GetWindows().LastOrDefault(window => window.IsVisible && window.IsActive);

    private static void KeepBlocked(WindowBase? owner)
    {
        if (owner is Window window && BlockedWindows.TryGetValue(window, out var block))
        {
            block.Input.BlockNativeInput();
        }
    }
}
