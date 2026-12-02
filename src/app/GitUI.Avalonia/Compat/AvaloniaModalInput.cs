using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform;

namespace GitUI.Compat;

// Avalonia 12.1 hides these backend input members from the reference assemblies.
internal sealed class AvaloniaModalInput : IDisposable
{
    private static readonly Action<RawInputEventArgs> RejectInput = BlockInput;

    private readonly Window _window;
    private readonly Action? _inputWhenDisabled;
    private readonly List<(ITopLevelImpl Platform, Action<RawInputEventArgs>? Input)> _platforms = [];

    internal AvaloniaModalInput(Window window, Action activateModal)
    {
        _window = window;
        foreach (ITopLevelImpl platform in GetInputPlatforms(window).Distinct())
        {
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

    internal static async Task<(string Parent, IAsyncDisposable? Lease)> AcquirePortalParentAsync(TopLevel owner)
    {
        if (owner is not Window { IsVisible: true, PlatformImpl: { } platform })
        {
            return (string.Empty, null);
        }

        if (GetX11PortalParent(owner.TryGetPlatformHandle()) is string x11)
        {
            return (x11, null);
        }

        if (platform.GetType().FullName != "Avalonia.Wayland.WindowImpl")
        {
            return (string.Empty, null);
        }

        // Avalonia's portal backend keeps the xdg-foreign export alive while the chooser is open.
        (MethodInfo acquire, PropertyInfo result, PropertyInfo handle) = GetWaylandPortalContract(platform.GetType());
        Task export = (Task)acquire.Invoke(platform, null)!;
        await export;
        return result.GetValue(export) is IAsyncDisposable lease
            ? ((string)handle.GetValue(lease)!, lease)
            : (string.Empty, null);
    }

    internal static string? GetX11PortalParent(IPlatformHandle? platformHandle)
        => platformHandle is { HandleDescriptor: "XID", Handle: not 0 } xid ? $"x11:{(nuint)xid.Handle:x}" : null;

    internal static (MethodInfo Acquire, PropertyInfo Result, PropertyInfo Handle) GetWaylandPortalContract(Type windowType)
    {
        const string methodName = "AcquirePortalParentLeaseAsync";
        MethodInfo acquire = windowType.GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)
            ?? throw new MissingMethodException(windowType.FullName, methodName);
        Type returnType = acquire.ReturnType;
        PropertyInfo result = returnType.GetProperty(nameof(Task<object>.Result))
            ?? throw new MissingMemberException(returnType.FullName, nameof(Task<object>.Result));
        PropertyInfo handle = result.PropertyType.GetProperty("Handle")
            ?? throw new MissingMemberException(result.PropertyType.FullName, "Handle");
        return (acquire, result, handle);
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

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Input")]
    private static extern Action<RawInputEventArgs>? ReadInput(ITopLevelImpl platform);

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
