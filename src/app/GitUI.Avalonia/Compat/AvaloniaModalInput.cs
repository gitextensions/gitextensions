using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform;

namespace GitUI.Compat;

// Avalonia 12.2 hides these backend input members from the reference assemblies.
internal sealed class AvaloniaModalInput : IDisposable
{
    private const string WaylandWindowBase = "Avalonia.Wayland.WindowBaseImpl, Avalonia.Wayland";
    private const string WaylandInputSink = "Avalonia.Wayland.WindowBaseImpl+Sink, Avalonia.Wayland";
    private static readonly Action<RawInputEventArgs> RejectInput = BlockInput;
    private static readonly Lazy<bool> WaylandBindingsAvailable = new(CheckWaylandBindings);

    private readonly Window _window;
    private readonly Action? _inputWhenDisabled;
    private readonly List<(ITopLevelImpl Platform, Action<RawInputEventArgs>? Input)> _platforms = [];

    internal AvaloniaModalInput(Window window, Action activateModal)
    {
        _window = window;
        foreach (ITopLevelImpl platform in GetInputPlatforms(window).Distinct())
        {
            // Wayland can skip key-up and leave cleanup once this modal disables the owner.
            // Stop the backend's repeat before it can replay the opening shortcut on dismissal.
            if ((platform.GetType().FullName is "Avalonia.Wayland.WindowImpl" or "Avalonia.Wayland.PopupImpl")
                && InitializeWaylandBindings()
                && GetWaylandInputSink(platform) is { } sink)
            {
                StopWaylandKeyRepeat(sink);
            }

            Action<RawInputEventArgs>? input = ReadInput(platform);
            _platforms.Add((platform, input));
            WriteInput(platform, RejectInput);
        }

        if (window.PlatformImpl is { } native)
        {
            _inputWhenDisabled = ReadDisabledInputHandler(native);
            WriteDisabledInputHandler(native, activateModal);
        }
    }

    /// <summary>Checks the optional Wayland repeat hook before opening any windows.</summary>
    internal static bool InitializeWaylandBindings() => WaylandBindingsAvailable.Value;

    internal void BlockNativeInput()
    {
        if (_window.PlatformImpl is { } platform)
        {
            SetEnabled(platform, false);
        }
    }

    public void Dispose()
    {
        foreach ((ITopLevelImpl platform, Action<RawInputEventArgs>? input) in _platforms)
        {
            // The presentation source removes its input callback on close.
            if (ReadInput(platform) == RejectInput)
            {
                WriteInput(platform, input);
            }
        }

        if (_window.PlatformImpl is { } native)
        {
            WriteDisabledInputHandler(native, _inputWhenDisabled);
            SetEnabled(native, !_window.OwnedWindows.Any(window => window.IsDialog));
        }
    }

    private static IEnumerable<ITopLevelImpl> GetInputPlatforms(Window window)
    {
        if (window.PlatformImpl is { } platform)
        {
            yield return platform;
        }

        foreach (Popup popup in window.OpenedPopups)
        {
            foreach (ITopLevelImpl popupPlatform in GetPopupPlatforms(popup))
            {
                yield return popupPlatform;
            }
        }
    }

    private static IEnumerable<ITopLevelImpl> GetPopupPlatforms(Popup popup)
    {
        // Overlay popups use the window's callback. A native popup has its own.
        if (TopLevel.GetTopLevel(popup.Child) is PopupRoot { PlatformImpl: { } platform })
        {
            yield return platform;
        }

        foreach (Popup child in popup.OpenedPopups)
        {
            foreach (ITopLevelImpl childPlatform in GetPopupPlatforms(child))
            {
                yield return childPlatform;
            }
        }
    }

    private static void BlockInput(RawInputEventArgs input)
    {
        SetHandled(input, true);
        if (input is RawDragEvent drag)
        {
            SetDragEffects(drag, DragDropEffects.None);
        }
    }

    private static bool CheckWaylandBindings()
    {
        try
        {
            // Invoke the actual accessors so the runtime checks the target types and method signatures.
            // A null receiver lets the binding run without a Wayland connection or a native window.
            Probe(() => _ = GetWaylandInputSink(null));
            Probe(() => StopWaylandKeyRepeat(null));
            return true;
        }
        catch (Exception e) when (e is MissingMemberException or TypeLoadException or AmbiguousMatchException or FileNotFoundException or FileLoadException)
        {
            Trace.TraceWarning("The Avalonia Wayland key-repeat hook is unavailable: {0}", e.Message);
            return false;
        }

        static void Probe(Action accessor)
        {
            try
            {
                accessor();
            }
            catch (NullReferenceException)
            {
                // The accessor bound successfully and the backend attempted to use its receiver.
            }
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Input")]
    private static extern Action<RawInputEventArgs>? ReadInput(ITopLevelImpl platform);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_CurrentSink")]
    [return: UnsafeAccessorType(WaylandInputSink)]
    private static extern object? GetWaylandInputSink([UnsafeAccessorType(WaylandWindowBase)] object? platform);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StopKeyRepeat")]
    private static extern void StopWaylandKeyRepeat([UnsafeAccessorType(WaylandInputSink)] object? sink);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Input")]
    private static extern void WriteInput(ITopLevelImpl platform, Action<RawInputEventArgs>? input);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Handled")]
    private static extern void SetHandled(RawInputEventArgs input, bool handled);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Effects")]
    private static extern void SetDragEffects(RawDragEvent input, DragDropEffects effects);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetEnabled")]
    private static extern void SetEnabled(IWindowImpl platform, bool enabled);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_GotInputWhenDisabled")]
    private static extern Action? ReadDisabledInputHandler(IWindowImpl platform);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_GotInputWhenDisabled")]
    private static extern void WriteDisabledInputHandler(IWindowImpl platform, Action? handler);
}
