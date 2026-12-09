using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using GitExtensions.Platform;
using GitExtensions.Platform.Desktop;

namespace GitUI.Compat;

// Framework constraint: the original Windows API Code Pack taskbar types require the Windows desktop
// framework, so the port supplies the same small surface over the Windows shell, the macOS Dock and
// Linux launchers.
internal sealed class TaskbarManager
{
#pragma warning disable CA1416 // AppPlatform invokes each native shell factory only on its supported operating system.
    private static ITaskbarShell _shell = AppPlatform.CreateTaskbarIntegration<ITaskbarShell>(
        static () => new WindowsTaskbarShell(),
        static () => new MacDockShell(),
        static () => new LinuxLauncherShell(),
        static () => new UnsupportedTaskbarShell());
#pragma warning restore CA1416
    private string? _applicationId;

    private TaskbarManager()
    {
    }

    internal static TaskbarManager Instance { get; } = new();

    internal static bool IsPlatformSupported => _shell.IsPlatformSupported;

    internal static ITaskbarShell Shell => _shell;

    /// <summary>
    /// Gets whether the application shows a main window the taskbar can follow. On Windows this is the
    /// original <c>EnvUtils.RunningOnWindowsWithMainWindow</c> check.
    /// </summary>
    internal static bool RunningWithMainWindow => _shell.HasMainWindow;

    internal string? ApplicationId
    {
        get => _applicationId;
        set
        {
            _applicationId = value;
            if (value is not null)
            {
                _shell.SetApplicationId(value);
            }
        }
    }

    internal ThumbnailToolBarManager ThumbnailToolBars { get; } = new();

    /// <summary>
    /// Gets the window that owns the taskbar button, like the Code Pack's OwnerHandle.
    /// </summary>
    internal static nint OwnerHandle => _shell.GetOwnerHandle();

    internal void SetProgressState(TaskbarProgressBarState state) => _shell.SetProgressState(OwnerHandle, state);

    internal void SetProgressValue(int currentValue, int maximumValue)
        => _shell.SetProgressValue(OwnerHandle, Convert.ToUInt64(currentValue), Convert.ToUInt64(maximumValue));

    internal void SetOverlayIcon(TaskbarIcon? icon, string accessibilityText)
        => RunWithTaskbar(() => _shell.SetOverlayIcon(OwnerHandle, icon, accessibilityText));

    internal static void RunWithTaskbar(Action action)
    {
        const int TaskbarNotImplemented = unchecked((int)0x80004001);

        try
        {
            action();
        }
        catch (ShellException ex) when (ex.HResult == TaskbarNotImplemented)
        {
            // Windows returns E_NOTIMPL when the desktop has no taskbar.
        }
    }

    // parity-scaffolding: replaces only the native shell boundary, never the taskbar state above it.
    internal readonly struct TestAccessor
    {
        internal static ITaskbarShell Shell
        {
            get => _shell;
            set => _shell = value;
        }
    }
}

internal sealed class ThumbnailToolBarManager
{
    private const uint CommandMessage = 0x0111;
    private const int ThumbnailButtonClicked = 0x1800;

    private uint _nextButtonId = 1;

    /// <summary>
    /// Raises the click of the thumbnail button a WM_COMMAND message names. The shell reports a click
    /// with THBN_CLICKED in the high word and the button id in the low word.
    /// </summary>
    internal static bool DispatchClick(IReadOnlyList<ThumbnailToolBarButton> buttons, uint message, nint wordParameter)
    {
        if (message != CommandMessage || ((int)((long)wordParameter >> 16) & 0xffff) != ThumbnailButtonClicked)
        {
            return false;
        }

        uint id = (uint)((long)wordParameter & 0xffff);
        if (buttons.FirstOrDefault(button => button.Id == id) is not { } clicked)
        {
            return false;
        }

        clicked.OnClick();
        return true;
    }

    internal void AddButtons(nint windowHandle, params ThumbnailToolBarButton[] buttons)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        if (windowHandle == 0)
        {
            throw new ArgumentException("The window handle must be nonzero.", nameof(windowHandle));
        }

        foreach (ThumbnailToolBarButton button in buttons)
        {
            button.Id = _nextButtonId++;
            button.WindowHandle = windowHandle;
        }

        TaskbarManager.Shell.AddButtons(windowHandle, buttons);
        foreach (ThumbnailToolBarButton button in buttons)
        {
            button.AddedToTaskbar = true;
        }
    }
}

internal sealed class ThumbnailToolBarButton : IDisposable
{
    private TaskbarIcon? _icon;
    private bool _enabled = true;

    internal ThumbnailToolBarButton(TaskbarIcon icon, string tooltip)
    {
        _icon = icon;
        Tooltip = tooltip;
    }

    internal event EventHandler<ThumbnailButtonClickedEventArgs>? Click;

    internal string Tooltip { get; }

    internal TaskbarIcon? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            Update();
        }
    }

    internal bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled != value)
            {
                _enabled = value;
                Update();
            }
        }
    }

    internal uint Id { get; set; }

    internal nint WindowHandle { get; set; }

    internal bool AddedToTaskbar { get; set; }

    public void Dispose()
    {
        _icon?.Dispose();
        AddedToTaskbar = false;
    }

    internal void OnClick() => Click?.Invoke(this, new ThumbnailButtonClickedEventArgs(WindowHandle, this));

    private void Update()
    {
        if (AddedToTaskbar)
        {
            TaskbarManager.Shell.UpdateButton(WindowHandle, this);
        }
    }
}

/// <summary>
/// Describes a click on a thumbnail toolbar button.
/// </summary>
public sealed class ThumbnailButtonClickedEventArgs : EventArgs
{
    internal ThumbnailButtonClickedEventArgs(nint windowHandle, ThumbnailToolBarButton thumbnailButton)
    {
        WindowHandle = windowHandle;
        ThumbnailButton = thumbnailButton;
    }

    /// <summary>Gets the handle of the window whose thumbnail toolbar was clicked.</summary>
    public nint WindowHandle { get; }

    internal ThumbnailToolBarButton ThumbnailButton { get; }
}

/// <summary>
/// The taskbar progress states, with the Windows TBPFLAG values.
/// </summary>
internal sealed class JumpList
{
    private JumpList()
    {
    }

    internal JumpListKnownCategoryType KnownCategoryToDisplay { get; set; }

    internal static JumpList CreateJumpList() => new();

    internal static void AddToRecent(string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        TaskbarManager.Shell.AddToRecent(destination);
    }

    // The port never adds user tasks, so every committed list already has an empty task list.
    internal void ClearAllUserTasks()
    {
    }

    internal void Refresh() => TaskbarManager.Shell.RefreshJumpList(TaskbarManager.Instance.ApplicationId, KnownCategoryToDisplay);
}

/// <summary>
/// An icon for the Windows taskbar, created from a rendered bitmap. The native handle is created
/// on first use and destroyed with the icon.
/// </summary>
internal sealed class TaskbarIcon : IDisposable
{
    private nint _handle;

    private TaskbarIcon(byte[] pngData, int size)
    {
        PngData = pngData;
        Size = size;
    }

    internal byte[] PngData { get; }

    internal int Size { get; }

    internal bool IsDisposed { get; private set; }

    public void Dispose()
    {
        if (_handle != 0)
        {
            TaskbarManager.Shell.DestroyIcon(_handle);
            _handle = 0;
        }

        IsDisposed = true;
    }

    internal static TaskbarIcon FromBitmap(RenderTargetBitmap bitmap)
    {
        using MemoryStream stream = new();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return new TaskbarIcon(stream.ToArray(), bitmap.PixelSize.Width);
    }

    internal nint GetHandle()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_handle == 0)
        {
            _handle = TaskbarManager.Shell.CreateIcon(PngData, Size);
        }

        return _handle;
    }
}

/// <summary>
/// The native boundary behind the taskbar types. The Windows shell, the macOS Dock and Linux launchers
/// implement it; other platforms report no support, so callers keep their original IsPlatformSupported guards.
/// </summary>
internal interface ITaskbarShell
{
    bool IsPlatformSupported { get; }

    bool HasMainWindow { get; }

    nint GetOwnerHandle();

    void SetApplicationId(string applicationId);

    void AddButtons(nint windowHandle, IReadOnlyList<ThumbnailToolBarButton> buttons);

    void UpdateButton(nint windowHandle, ThumbnailToolBarButton button);

    void RefreshJumpList(string? applicationId, JumpListKnownCategoryType knownCategory);

    void AddToRecent(string path);

    nint CreateIcon(byte[] pngData, int size);

    void DestroyIcon(nint icon);

    void SetProgressState(nint windowHandle, TaskbarProgressBarState state);

    void SetProgressValue(nint windowHandle, ulong completed, ulong total);

    void SetOverlayIcon(nint windowHandle, TaskbarIcon? icon, string description);
}

internal sealed class UnsupportedTaskbarShell : ITaskbarShell
{
    public bool IsPlatformSupported => false;

    public bool HasMainWindow => false;

    public nint GetOwnerHandle() => throw new PlatformNotSupportedException();

    public void SetApplicationId(string applicationId) => throw new PlatformNotSupportedException();

    public void AddButtons(nint windowHandle, IReadOnlyList<ThumbnailToolBarButton> buttons) => throw new PlatformNotSupportedException();

    public void UpdateButton(nint windowHandle, ThumbnailToolBarButton button) => throw new PlatformNotSupportedException();

    public void RefreshJumpList(string? applicationId, JumpListKnownCategoryType knownCategory) => throw new PlatformNotSupportedException();

    public void AddToRecent(string path) => throw new PlatformNotSupportedException();

    public nint CreateIcon(byte[] pngData, int size) => throw new PlatformNotSupportedException();

    public void DestroyIcon(nint icon) => throw new PlatformNotSupportedException();

    public void SetProgressState(nint windowHandle, TaskbarProgressBarState state) => throw new PlatformNotSupportedException();

    public void SetProgressValue(nint windowHandle, ulong completed, ulong total) => throw new PlatformNotSupportedException();

    public void SetOverlayIcon(nint windowHandle, TaskbarIcon? icon, string description) => throw new PlatformNotSupportedException();
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsTaskbarShell : ITaskbarShell
{
    private readonly WindowsTaskbarNative _native = new();
    private readonly Dictionary<nint, List<ThumbnailToolBarButton>> _buttonsByWindow = [];

    public bool IsPlatformSupported => _native.IsPlatformSupported;

    public bool HasMainWindow => _native.HasMainWindow;

    public nint GetOwnerHandle() => _native.GetOwnerHandle();

    public void SetApplicationId(string applicationId) => _native.SetApplicationId(applicationId);

    public void AddButtons(nint windowHandle, IReadOnlyList<ThumbnailToolBarButton> buttons)
    {
        _native.AddButtons(windowHandle, buttons.Select(ToNative).ToArray());
        _buttonsByWindow[windowHandle] = [.. buttons];
        HookWindow(windowHandle);
    }

    public void UpdateButton(nint windowHandle, ThumbnailToolBarButton button)
        => _native.UpdateButton(windowHandle, ToNative(button));

    public void RefreshJumpList(string? applicationId, JumpListKnownCategoryType knownCategory)
        => _native.RefreshJumpList(applicationId, knownCategory);

    public void AddToRecent(string path) => _native.AddToRecent(path);

    public nint CreateIcon(byte[] pngData, int size) => _native.CreateIcon(pngData, size);

    public void DestroyIcon(nint icon) => _native.DestroyIcon(icon);

    public void SetProgressState(nint windowHandle, TaskbarProgressBarState state)
        => _native.SetProgressState(windowHandle, state);

    public void SetProgressValue(nint windowHandle, ulong completed, ulong total)
        => _native.SetProgressValue(windowHandle, completed, total);

    public void SetOverlayIcon(nint windowHandle, TaskbarIcon? icon, string description)
        => _native.SetOverlayIcon(windowHandle, icon?.GetHandle() ?? 0, description);

    private static WindowsTaskbarButton ToNative(ThumbnailToolBarButton button)
        => new(button.Id, button.Icon?.GetHandle() ?? 0, button.Enabled, button.Tooltip);

    private void HookWindow(nint windowHandle)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop
            || desktop.Windows.FirstOrDefault(window => ApplicationForms.GetHandle(window) == windowHandle) is not { } window)
        {
            return;
        }

        Win32Properties.CustomWndProcHookCallback callback = (nint handle, uint message, nint wordParameter, nint longParameter, ref bool handled) =>
        {
            if (_buttonsByWindow.TryGetValue(handle, out List<ThumbnailToolBarButton>? buttons)
                && ThumbnailToolBarManager.DispatchClick(buttons, message, wordParameter))
            {
                handled = true;
            }

            return 0;
        };

        Win32Properties.AddWndProcHookCallback(window, callback);
        window.Closed += (_, _) =>
        {
            Win32Properties.RemoveWndProcHookCallback(window, callback);
            _buttonsByWindow.Remove(windowHandle);
        };
    }
}
