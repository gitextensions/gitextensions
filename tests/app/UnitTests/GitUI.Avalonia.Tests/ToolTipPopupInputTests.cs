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
