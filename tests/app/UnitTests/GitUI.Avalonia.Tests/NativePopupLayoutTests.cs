using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class NativePopupLayoutTests
{
    [AvaloniaTest]
    [TestCase("context menu", 1.0)]
    [TestCase("context menu", 1.25)]
    [TestCase("context menu", 1.5)]
    [TestCase("flyout", 1.25)]
    [TestCase("combo box", 1.25)]
    [TestCase("tooltip", 1.25)]
    public void Popup_should_round_the_native_host_measure(string surface, double scale)
    {
        const string Caption = "A long popup caption ending in gyp";
        ContextMenu menu = new() { Items = { new MenuItem { Header = Caption } } };
        MenuFlyout flyout = new() { Items = { new MenuItem { Header = Caption } } };
        Control target = surface switch
        {
            "context menu" => new Button { Content = "Open", ContextMenu = menu },
            "flyout" => new Button { Content = "Open", Flyout = flyout },
            "combo box" => new ComboBox { Items = { "Short", Caption }, SelectedIndex = 0 },
            _ => new Button { Content = "Hover" },
        };
        if (surface == "tooltip")
        {
            ToolTip.SetTip(target, Caption);
            ToolTip.SetShowDelay(target, 0);
        }

        target.Width = 160;
        target.Height = 32;
        Window window = new() { Width = 360, Height = 240, Content = new StackPanel { Children = { target } } };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            window.UpdateLayout();
            Point point = target.TranslatePoint(new Point(target.Bounds.Width - 8, target.Bounds.Height / 2), window)!.Value;
            object backend = window.PlatformImpl!;
            FieldInfo field = backend.GetType().GetField("_options", BindingFlags.Instance | BindingFlags.NonPublic)!;
            AvaloniaHeadlessPlatformOptions options = (AvaloniaHeadlessPlatformOptions)field.GetValue(backend)!;
            bool previous = options.OverlayPopups;
            try
            {
                options.OverlayPopups = false;
                if (surface == "tooltip")
                {
                    window.MouseMove(point);
                }
                else
                {
                    MouseButton button = surface == "context menu" ? MouseButton.Right : MouseButton.Left;
                    window.MouseDown(point, button);
                    window.MouseUp(point, button);
                }

                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                options.OverlayPopups = previous;
            }

            Popup popup = window.OpenedPopups.Single();
            TopLevel.GetTopLevel(popup.Child).Should().BeOfType<PopupRoot>();
            PopupRoot host = (PopupRoot)TopLevel.GetTopLevel(popup.Child)!;
            host.SetRenderScaling(scale);
            host.UpdateLayout();
            window.UseLayoutRounding.Should().BeFalse();
            host.UseLayoutRounding.Should().BeTrue();
            (host.DesiredSize.Width * scale).Should().BeApproximately(Math.Round(host.DesiredSize.Width * scale), 0.00001);
            (host.DesiredSize.Height * scale).Should().BeApproximately(Math.Round(host.DesiredSize.Height * scale), 0.00001);
        }
        finally
        {
            window.Close();
        }
    }
}
