using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace GitUI.Compat;

internal sealed class LinuxCaptionDragPanel : Panel
{
    protected override Type StyleKeyOverride => typeof(Panel);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Pointer.Type != PointerType.Touch)
        {
            return;
        }

        // The decoration layer and its Window are siblings under Avalonia's visual root.
        if (this.GetSelfAndVisualAncestors().Last().GetVisualChildren().OfType<Window>().FirstOrDefault() is not { } window)
        {
            return;
        }

        // Wayland's TitleBar role consumes the press to start moving before it can count
        // clicks. Use the ordinary pointer route and delegate the actual move to Avalonia.
        if (e.ClickCount == 2 && window.CanMaximize)
        {
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else
        {
            window.BeginMoveDrag(e);
        }

        e.Handled = true;
    }
}
