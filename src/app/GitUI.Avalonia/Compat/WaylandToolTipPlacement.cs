using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Point = Avalonia.Point;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Places pointer tooltips in the Wayland surface's coordinate space.
/// </summary>
internal static class WaylandToolTipPlacement
{
    private static readonly ConditionalWeakTable<Control, PlacementValues> Values = new();
    private static readonly Lazy<bool> Installed = new(InstallCore);

    /// <summary>
    ///  Installs the shared pointer placement for the Wayland backend.
    /// </summary>
    internal static bool Install() => Installed.Value;

    private static bool InstallCore()
    {
        try
        {
            Probe(() => _ = GetLastPointerPosition(null!));
            Probe(() => _ = PointToClient(null!, default));
        }
        catch (Exception ex) when (ex is MissingMemberException or TypeLoadException)
        {
            Console.Error.WriteLine($"Wayland tooltip placement could not bind the Avalonia pointer conversion: {ex.Message}");
            return false;
        }

        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>(OnToolTipOpening);
        ToolTip.IsOpenProperty.Changed.AddClassHandler<Control>((control, _) =>
        {
            if (!ToolTip.GetIsOpen(control) && Values.TryGetValue(control, out PlacementValues? values))
            {
                Values.Remove(control);
                values.Dispose();
            }
        });
        return true;

        static void Probe(Action accessor)
        {
            try
            {
                accessor();
            }
            catch (NullReferenceException)
            {
                // The CLR resolved the pinned member before trying to use the receiver.
            }
        }
    }

    private static void OnToolTipOpening(Control control, CancelRoutedEventArgs args)
    {
        if (args.Cancel || ToolTip.GetPlacement(control) != PlacementMode.Pointer
            || TopLevel.GetTopLevel(control) is not { PlatformImpl: { } platform } topLevel
            || GetLastPointerPosition(topLevel) is not { } position)
        {
            return;
        }

        // TopLevel's visual conversion subtracts the client-side frame. The Wayland
        // positioner needs buffer coordinates and subtracts the xdg geometry origin itself.
        Point anchor = PointToClient(platform, position);
        IDisposable? callback = control.SetValue(
            ToolTip.CustomPopupPlacementCallbackProperty,
            placement =>
            {
                placement.AnchorRectangle = new Rect(anchor, new Size(1, 1));
                placement.Anchor = PopupAnchor.TopLeft;
                placement.Gravity = PopupGravity.BottomRight;
                if (placement.Offset.Y > 0)
                {
                    // Wayland applies the offset after flipping. Put the cursor gap in the
                    // anchor rectangle so either edge leaves the popup clear of the pointer.
                    double gap = placement.Offset.Y;
                    placement.AnchorRectangle = new Rect(anchor.X, anchor.Y - gap, 1, 2 * gap);
                    placement.Anchor = PopupAnchor.BottomLeft;
                    placement.Offset = new Point(placement.Offset.X, 0);
                }
            },
            BindingPriority.Animation);
        IDisposable? mode = control.SetValue(ToolTip.PlacementProperty, PlacementMode.Custom, BindingPriority.Animation);
        Values.Add(control, new PlacementValues(mode, callback));
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_LastPointerPosition")]
    private static extern PixelPoint? GetLastPointerPosition(TopLevel topLevel);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PointToClient")]
    private static extern Point PointToClient(ITopLevelImpl platform, PixelPoint position);

    private sealed class PlacementValues(IDisposable? mode, IDisposable? callback) : IDisposable
    {
        public void Dispose()
        {
            mode?.Dispose();
            callback?.Dispose();
        }
    }
}
