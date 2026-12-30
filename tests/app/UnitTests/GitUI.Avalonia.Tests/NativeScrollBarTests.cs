using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace GitExtensionsTests;

[TestFixture]
public sealed class NativeScrollBarTests
{
    [AvaloniaTest]
    public void Fixed_edit_scrollbar_should_show_its_arrows_when_the_page_fits()
    {
        TextBox edit = new() { Text = "Commit is not signed", IsReadOnly = true, AcceptsReturn = true };
        ScrollViewer.SetVerticalScrollBarVisibility(edit, ScrollBarVisibility.Visible);
        Window window = new() { Width = 300, Height = 220, Content = edit };
        try
        {
            window.Show();
            window.MouseMove(new Point(8, 8));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ScrollBar bar = edit.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.Orientation == Orientation.Vertical);
            bar.IsEffectivelyVisible.Should().BeTrue();
            bar.Maximum.Should().Be(0);
            PathIcon[] arrows = bar.GetVisualDescendants().OfType<PathIcon>().ToArray();
            arrows.Should().HaveCount(2);
            arrows.Should().OnlyContain(arrow => arrow.IsEffectivelyVisible && arrow.Opacity == 1);

            edit.Text = string.Join(Environment.NewLine, Enumerable.Repeat("line", 50));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            bar.Maximum.Should().BePositive();
            arrows.Should().OnlyContain(arrow => arrow.Opacity == 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Fixed_edit_arrows_should_use_the_inactive_brush_while_the_text_fits([Values] bool dark)
    {
        TextBox edit = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Classes = { "gitextensions-scroll-both" } };
        Window window = new()
        {
            Width = 300,
            Height = 200,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Content = edit,
        };
        try
        {
            window.Show();
            Point outside = new(8, 8);
            Move(outside);
            ScrollBar[] bars = edit.GetVisualDescendants().OfType<ScrollBar>().Where(bar => bar.IsEffectivelyVisible).ToArray();
            bars.Select(bar => bar.Orientation).Should().BeEquivalentTo([Orientation.Vertical, Orientation.Horizontal]);
            bars.Should().OnlyContain(bar => !bar.AllowAutoHide && bar.Minimum == 0 && bar.Maximum == 0);
            PathIcon[] arrows = bars.SelectMany(bar => bar.GetVisualDescendants().OfType<PathIcon>()).ToArray();
            arrows.Should().HaveCount(4);
            Color inactive = Color.Parse(dark ? "#505050" : "#A4A4A4");
            CheckArrows(inactive, 1);

            edit.IsEnabled = false;
            foreach (PathIcon arrow in arrows)
            {
                Move(arrow.TranslatePoint(new Point(arrow.Bounds.Width / 2, arrow.Bounds.Height / 2), window)!.Value);
                arrow.IsEffectivelyEnabled.Should().BeFalse();
                CheckArrows(inactive, 1);
            }

            Move(outside);
            edit.Resources["GitExtensionsNativeScrollBarNoRangeArrowBrush"] = Brushes.Magenta;
            Dispatcher.UIThread.RunJobs();
            CheckArrows(Colors.Magenta, 1);
            edit.IsEnabled = true;
            edit.Text = string.Join(Environment.NewLine, Enumerable.Repeat(new string('W', 100), 50));
            Move(outside);
            bars.Should().OnlyContain(bar => bar.Maximum > 0);
            CheckArrows(Color.Parse(dark ? "#959595" : "#858585"), 0);

            edit.Text = string.Empty;
            Move(outside);
            bars.Should().OnlyContain(bar => bar.Maximum == 0);
            CheckArrows(Colors.Magenta, 1);

            void CheckArrows(Color expected, double opacity)
            {
                foreach (PathIcon icon in arrows)
                {
                    icon.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(expected);
                    icon.Opacity.Should().Be(opacity);
                }
            }
        }
        finally
        {
            window.Close();
        }

        void Move(Point point)
        {
            window.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaTest]
    public void Fixed_track_should_reveal_both_arrows_and_highlight_only_the_hovered_end([Values] bool vertical, [Values] bool dark)
    {
        ScrollBar bar = new()
        {
            Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
            HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
            VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Center,
            AllowAutoHide = false,
            Maximum = 100,
            ViewportSize = 20,
            Value = 50,
        };
        Window window = new()
        {
            Width = 240,
            Height = 240,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Content = new Grid { Children = { bar } },
        };
        try
        {
            window.Show();
            Move(new Point(8, 8));
            Color normal = Color.Parse(dark ? "#959595" : "#858585");
            Color hot = Color.Parse(dark ? "#CDCDCD" : "#666666");
            RepeatButton start = Button("PART_LineUpButton");
            RepeatButton end = Button("PART_LineDownButton");
            Thumb thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
            Border indicator = thumb.GetVisualDescendants().OfType<Border>().Single();
            Rect thumbBounds = thumb.Bounds;
            Rect startBounds = start.Bounds;
            Rect endBounds = end.Bounds;
            (vertical ? startBounds.Height : startBounds.Width).Should().Be(17);
            (vertical ? endBounds.Height : endBounds.Width).Should().Be(17);
            CheckTrack(false);
            Move(Center(thumb));
            thumb.IsPointerOver.Should().BeTrue();
            CheckTrack(true);
            Move(Center(Button("PART_PageDownButton")));
            CheckTrack(true);
            CheckArrow(start, active: false);
            CheckArrow(end, active: false);

            foreach (RepeatButton target in new[] { start, end })
            {
                Move(Center(target));
                target.IsPointerOver.Should().BeTrue();
                CheckTrack(true);
                CheckArrow(start, target == start);
                CheckArrow(end, target == end);
                target.ClickMode.Should().Be(ClickMode.Press);
            }

            Move(new Point(8, 8));
            CheckTrack(false);
            bar.Value.Should().Be(50);
            Move(Center(start));
            window.MouseDown(Center(start), MouseButton.Left);
            try
            {
                Dispatcher.UIThread.RunJobs();
                start.IsPressed.Should().BeTrue();
                CheckArrow(start, active: false);
            }
            finally
            {
                window.MouseUp(Center(start), MouseButton.Left);
            }

            bar.Resources["GitExtensionsNativeScrollBarArrowHoverBrush"] = Brushes.Magenta;
            Move(Center(end));
            Arrow(end).Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Colors.Magenta);
            bar.AllowAutoHide = true;
            Dispatcher.UIThread.RunJobs();
            Arrow(end).Foreground.Should().NotBeSameAs(Brushes.Magenta);

            void CheckTrack(bool entered)
            {
                bar.IsPointerOver.Should().Be(entered);
                (vertical ? bar.Bounds.Width : bar.Bounds.Height).Should().Be(17);
                (vertical ? indicator.Bounds.Width : indicator.Bounds.Height).Should().Be(entered ? 6 : 2);
                indicator.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(normal);
                Arrow(start).Opacity.Should().Be(entered ? 1 : 0);
                Arrow(end).Opacity.Should().Be(entered ? 1 : 0);
                start.Bounds.Should().Be(startBounds);
                end.Bounds.Should().Be(endBounds);
                thumb.Bounds.Should().Be(thumbBounds);
            }

            void CheckArrow(RepeatButton button, bool active)
            {
                PathIcon arrow = Arrow(button);
                arrow.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(active ? hot : normal);
                Matrix transform = arrow.RenderTransform?.Value ?? Matrix.Identity;
                transform.M11.Should().Be(active ? 1.25 : 1);
                transform.M22.Should().Be(active ? 1.25 : 1);
            }
        }
        finally
        {
            window.Close();
        }

        RepeatButton Button(string name) => bar.GetVisualDescendants().OfType<RepeatButton>().Single(button => button.Name == name);

        static PathIcon Arrow(RepeatButton button) => button.GetVisualDescendants().OfType<PathIcon>().Single();

        Point Center(Control part) => part.TranslatePoint(new Point(part.Bounds.Width / 2, part.Bounds.Height / 2), window)!.Value;

        void Move(Point point)
        {
            window.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }
}
