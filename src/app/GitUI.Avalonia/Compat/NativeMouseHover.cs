using System.Runtime.InteropServices;
using GitExtensions.Platform;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Shares the system mouse hover metrics used by WinForms controls and ToolStrip tooltips.
/// </summary>
internal static class NativeMouseHover
{
    private const uint GetMouseHoverWidth = 0x0062;
    private const uint GetMouseHoverHeight = 0x0064;
    private const uint GetMouseHoverTime = 0x0066;

    /// <summary>
    ///  Gets the mouse hover delay in milliseconds.
    /// </summary>
    public static int Delay => (int)GetHoverSetting(GetMouseHoverTime, 400);

    internal static Size TrackingSize => new(GetHoverSetting(GetMouseHoverWidth, 4), GetHoverSetting(GetMouseHoverHeight, 4));

    private static uint GetHoverSetting(uint setting, uint fallback)
        => AppPlatform.IsWindows && SystemParametersInfo(setting, 0, out uint value, 0) && value > 0
            ? value : fallback;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out uint value, uint flags);
}
