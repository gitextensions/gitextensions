using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using GitExtensions.Platform;
using GitExtensions.Platform.Desktop;

namespace GitUI.Compat;

/// <summary>Resolves the owning windows and handles for WinForms-shaped application operations.</summary>
public static class ApplicationForms
{
    // parity-scaffolding: substitutes only native window handles in a headless host.
    private static Func<TopLevel, nint>? _handleForTesting;

    // parity-scaffolding: substitutes only the native foreground-window query in a headless host.
    private static Func<nint>? _activeWindowForTesting;

    private static readonly ConditionalWeakTable<TopLevel, StrongBox<nint>> StandInHandles = new();
    private static readonly ConditionalWeakTable<IPointer, IPointer> Pointers = new();
    private static readonly List<Window> OpenWindows = [];
    private static long _lastStandInHandle;

    static ApplicationForms()
    {
        TextBoxWordBreakExtensions.EnableProperWordBoundaries();

        // WinForms suppresses empty tooltip text, including summaries populated at runtime.
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((control, e) =>
        {
            if (IsEmptyToolTip(control))
            {
                e.Cancel = true;
            }
        });
        ToolTip.TipProperty.Changed.AddClassHandler<Control>((control, _) =>
        {
            if (ToolTip.GetIsOpen(control) && IsEmptyToolTip(control))
            {
                control.SetCurrentValue(ToolTip.IsOpenProperty, false);
            }
        });
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((_, e) => Pointers.AddOrUpdate(e.Pointer, e.Pointer),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (!OpenWindows.Contains(window))
            {
                OpenWindows.Add(window);
            }
        });
        Window.WindowClosedEvent.AddClassHandler<Window>((window, _) =>
        {
            OpenWindows.Remove(window);
        });
    }

    // Register before any windows are shown, including in a host without a desktop lifetime.
    internal static void TrackWindows()
    {
    }

    internal static void ReleasePointerCaptures(IReadOnlyCollection<Window> blockedWindows)
    {
        foreach (IPointer pointer in Pointers.Select(entry => entry.Key).ToArray())
        {
            if (pointer.Captured is Visual captured && FindTopLevel(captured) is Window window && blockedWindows.Contains(window))
            {
                pointer.Capture(null);
            }
        }
    }

    /// <summary>
    /// Gets the application's window that is currently active, like WinForms <c>Form.ActiveForm</c>.
    /// Windows can retain the thread’s active window during deactivation. Only the foreground
    /// window distinguishes an owned dialog from a switch to another application.
    /// </summary>
    internal static Window? ActiveForm
    {
        get
        {
            IEnumerable<Window> windows = GetWindows();
            if (_activeWindowForTesting is null && !AppPlatform.IsWindows)
            {
                return windows.FirstOrDefault(window => window.IsActive);
            }

            nint activeWindow = _activeWindowForTesting?.Invoke() ?? WindowsDesktopMessages.GetForegroundWindow();
            return activeWindow == 0
                ? null
                : windows.FirstOrDefault(window => GetHandle(window) == activeWindow);
        }
    }

    /// <summary>
    /// Gets the first shown window of the application, which stands for the WinForms main window.
    /// </summary>
    internal static Window? FindShownWindow() => GetWindows().FirstOrDefault(window => window.IsVisible);

    /// <summary>
    /// Gets the application's window with the given native handle, or <see langword="null"/>.
    /// </summary>
    internal static Window? FindWindow(nint windowHandle)
        => windowHandle == 0 ? null : GetWindows().FirstOrDefault(window => GetHandle(window) == windowHandle);

    /// <summary>Finds the top level that owns the visual, including visuals inside native popups.</summary>
    public static TopLevel? FindTopLevel(Visual? visual)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(visual);
        while (topLevel is PopupRoot popup)
        {
            topLevel = popup.ParentTopLevel;
        }

        return topLevel;
    }

    /// <summary>
    /// Gets the native window handle, like WinForms <c>Form.Handle</c>. A WinForms form always has a
    /// handle, so where the platform gives windows none (Wayland, the headless host) each window gets a
    /// stable negative stand-in that no native handle uses.
    /// </summary>
    internal static nint GetHandle(TopLevel window)
    {
        if (_handleForTesting is not null)
        {
            return _handleForTesting(window);
        }

        return window.TryGetPlatformHandle() is { Handle: not 0 } handle
            ? handle.Handle
            : StandInHandles.GetValue(window, static _ => new StrongBox<nint>((nint)Interlocked.Decrement(ref _lastStandInHandle))).Value;
    }

    internal static IEnumerable<Window> GetWindows()
        => Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows.Concat(OpenWindows).Distinct()
            : OpenWindows;

    private static bool IsEmptyToolTip(Control control)
    {
        object? content = ToolTip.GetTip(control);
        if (content is ToolTip tip)
        {
            content = tip.Content;
        }

        return content is null || (content is string text && string.IsNullOrWhiteSpace(text));
    }

    // parity-scaffolding: replaces only native window handles and the native foreground-window query.
    internal readonly struct TestAccessor
    {
        internal static Func<TopLevel, nint>? Handle
        {
            get => _handleForTesting;
            set => _handleForTesting = value;
        }

        internal static Func<nint>? ActiveWindow
        {
            get => _activeWindowForTesting;
            set => _activeWindowForTesting = value;
        }
    }
}
