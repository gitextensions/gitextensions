using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Diagnostics;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class ToolTipPopupInputTests
{
    [AvaloniaTest]
    [TestCase(null)]
    [TestCase("")]
    [TestCase(" \t\r\n")]
    public void ToolTip_should_suppress_blank_text_and_allow_a_later_nonblank_tip(string? text)
    {
        Button target = new() { Content = "Submodules", Width = 120, Height = 24 };
        ToolTip.SetTip(target, text);
        ToolTip.SetShowDelay(target, 0);
        Window window = new() { Content = target, Width = 360, Height = 240 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Point point = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
            target.IsPointerOver.Should().BeTrue();
            ToolTip.GetIsOpen(target).Should().BeFalse();

            window.MouseMove(default);
            ToolTip.SetTip(target, "Go to superproject");
            window.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
            ToolTip.GetIsOpen(target).Should().BeTrue();

            ToolTip.SetTip(target, text);
            Dispatcher.UIThread.RunJobs();
            ToolTip.GetIsOpen(target).Should().BeFalse();

            ToolTip.SetIsOpen(target, true);
            Dispatcher.UIThread.RunJobs();
            ToolTip.GetIsOpen(target).Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void ToolTip_should_recheck_explicit_tooltip_content_on_each_open(string? text)
    {
        Button target = new() { Content = "Target" };
        ToolTip tip = new() { Content = text };
        ToolTip.SetTip(target, tip);
        Window window = new() { Content = target, Width = 360, Height = 240 };
        try
        {
            window.Show();
            ToolTip.SetIsOpen(target, true);
            ToolTip.GetIsOpen(target).Should().BeFalse();

            tip.Content = new TextBlock { Text = "Content" };
            ToolTip.SetIsOpen(target, true);
            ToolTip.GetIsOpen(target).Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task Context_menu_should_cancel_a_pending_hint_and_retire_a_visible_hint_on_the_next_row()
    {
        MenuItem first = new() { Header = "First" };
        MenuItem second = new() { Header = "Second" };
        ToolTip.SetTip(first, "First command");
        ContextMenu menu = new() { Items = { first, second } };
        Button target = new() { Content = "Commands", Width = 160, Height = 32, ContextMenu = menu };
        Window window = new() { Content = target, Width = 360, Height = 240 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Point point = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();

            menu.IsOpen.Should().BeTrue();
            ToolTip.GetHorizontalOffset(first).Should().Be(1);
            ToolTip.GetVerticalOffset(first).Should().Be(32);
            ToolTip.SetShowDelay(first, 30);
            Hover(first);
            Hover(second);
            await Task.Delay(120);
            Dispatcher.UIThread.RunJobs();
            ToolTip.GetIsOpen(first).Should().BeFalse();
            ToolTip.SetShowDelay(first, 0);
            Hover(first);
            ToolTip.GetIsOpen(first).Should().BeTrue();
            Hover(second);
            ToolTip.GetIsOpen(first).Should().BeFalse();
            ToolTip.GetIsOpen(second).Should().BeFalse();
        }
        finally
        {
            menu.Close();
            window.Close();
        }

        return;

        static void Hover(MenuItem item)
        {
            TopLevel popup = TopLevel.GetTopLevel(item) ?? throw new AssertionException("Expected an open context menu.");
            popup.MouseMove(item.TranslatePoint(new Rect(item.Bounds.Size).Center, popup)!.Value);
            Dispatcher.UIThread.RunJobs();
            item.IsPointerOver.Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void ToolTip_should_pass_overlay_input_to_the_control_underneath(bool explicitTip)
    {
        Button source = new() { Width = 140, Height = 30, Content = "Source" };
        Button target = new() { Width = 140, Height = 30, Content = "Target" };
        Canvas.SetLeft(source, 30);
        Canvas.SetTop(source, 20);
        Canvas.SetLeft(target, 30);
        Canvas.SetTop(target, 50);
        ToolTip.SetTip(source, explicitTip
            ? new ToolTip { Content = "Pass pointer input through the visible tooltip" }
            : "Pass pointer input through the visible tooltip");
        ToolTip.SetShouldUseOverlayLayer(source, true);
        ToolTip.SetPlacement(source, PlacementMode.BottomEdgeAlignedLeft);
        ToolTip.SetVerticalOffset(source, 0);
        ToolTip.SetShowDelay(source, 0);
        ToolTip.SetTip(target, "Target tooltip");
        ToolTip.SetShowDelay(target, 0);
        ToolTip.SetBetweenShowDelay(target, 0);
        Canvas content = new() { Children = { source, target } };
        Window window = new() { Width = 500, Height = 220, Content = content };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.MouseMove(new Point(65, 37));
            Dispatcher.UIThread.RunJobs();

            ToolTip.GetIsOpen(source).Should().BeTrue();
            ToolTip tip = (ToolTip)source.GetValue(ToolTipDiagnostics.ToolTipProperty)!;
            OverlayPopupHost popup = tip.GetVisualAncestors().OfType<OverlayPopupHost>().Single();
            popup.IsVisible.Should().BeTrue();
            Point tipCenter = tip.TranslatePoint(new Rect(tip.Bounds.Size).Center, window)!.Value;
            Rect targetBounds = new(target.TranslatePoint(default, window)!.Value, target.Bounds.Size);
            targetBounds.Contains(tipCenter).Should().BeTrue();

            window.MouseMove(tipCenter);
            Dispatcher.UIThread.RunJobs();

            target.IsPointerOver.Should().BeTrue();
            ToolTip.GetIsOpen(source).Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }
}
