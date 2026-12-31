using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;

namespace GitUI.Compat;

/// <summary>
/// Keeps a WinForms single-line tab strip scrollable when its headers do not fit.
/// </summary>
public sealed class NativeTabStrip : Grid
{
    private ScrollViewer _scroll = null!;
    private ItemsPresenter _headers = null!;
    private Panel _buttons = null!;
    private RepeatButton _left = null!;
    private RepeatButton _right = null!;

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        _scroll = (ScrollViewer)Children[0];
        _headers = (ItemsPresenter)_scroll.Content!;
        _buttons = (Panel)Children[1];
        _left = (RepeatButton)_buttons.Children[0];
        _right = (RepeatButton)_buttons.Children[1];
        _left.Click += ScrollLeft;
        _right.Click += ScrollRight;
        _scroll.ScrollChanged += UpdateButtons;
        SizeChanged += UpdateButtons;
        UpdateButtons(this, e);
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        _left.Click -= ScrollLeft;
        _right.Click -= ScrollRight;
        _scroll.ScrollChanged -= UpdateButtons;
        SizeChanged -= UpdateButtons;

        base.OnUnloaded(e);
    }

    private void ScrollLeft(object? sender, RoutedEventArgs e)
    {
        double offset = _scroll.Offset.X;
        double previous = _headers.Panel?.Children
            .Where(header => header.Bounds.X < offset - 1)
            .Select(header => header.Bounds.X)
            .LastOrDefault() ?? 0;
        _scroll.Offset = new Vector(previous, 0);
    }

    private void ScrollRight(object? sender, RoutedEventArgs e)
    {
        double offset = _scroll.Offset.X;
        double limit = Math.Max(0, _scroll.Extent.Width - _scroll.Viewport.Width);
        double next = _headers.Panel?.Children
            .Where(header => header.Bounds.X > offset + 1)
            .Select(header => header.Bounds.X)
            .FirstOrDefault(limit) ?? limit;
        _scroll.Offset = new Vector(Math.Min(next, limit), 0);
    }

    private void UpdateButtons(object? sender, RoutedEventArgs e)
    {
        // Compare against the entire strip, so reserving room for the arrows cannot keep
        // them visible after there is enough room to show every tab.
        _buttons.IsVisible = _scroll.Extent.Width > Bounds.Width;
        _left.IsEnabled = _scroll.Offset.X > 0;
        _right.IsEnabled = _scroll.Offset.X + _scroll.Viewport.Width < _scroll.Extent.Width;
    }
}
