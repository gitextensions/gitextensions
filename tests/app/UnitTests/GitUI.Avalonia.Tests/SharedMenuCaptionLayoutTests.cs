using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ContextMenuStrip = GitUI.Compat.WinFormsControls.ContextMenuStrip;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SharedMenuCaptionLayoutTests
{
    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void Menu_should_leave_room_between_the_full_caption_and_shortcut(double scale)
    {
        const string Header = "Open this revision _with... (temp file)";
        const string DisplayedHeader = "Open this revision with... (temp file)";
        MenuItem item = new() { Header = Header, InputGesture = new KeyGesture(Key.F3, KeyModifiers.Control | KeyModifiers.Shift) };
        ContextMenuStrip menu = new()
        {
            Items =
            {
                new MenuItem { Header = "Open working directory file with...", InputGesture = new KeyGesture(Key.F4, KeyModifiers.Control | KeyModifiers.Shift) },
                item,
                new MenuItem { Header = "Copy AI prompt with selected diffs to clipboard (_Q)" },
            },
        };
        Button target = new() { Content = "Diff list", ContextMenu = menu, Width = 160, Height = 32 };
        Window window = new() { Content = target, Width = 1000, Height = 300 };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            window.UpdateLayout();
            Point location = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseDown(location, MouseButton.Right);
            window.MouseUp(location, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            menu.IsOpen.Should().BeTrue();

            ContentPresenter caption = item.GetVisualDescendants().OfType<ContentPresenter>().Single(control => control.Name == "PART_HeaderPresenter");
            AccessText text = caption.GetVisualDescendants().OfType<AccessText>().Single();
            TextBlock gesture = item.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "PART_InputGestureText");
            FormattedText fullCaption = new(DisplayedHeader, CultureInfo.CurrentUICulture, text.FlowDirection,
                new Typeface(text.FontFamily, text.FontStyle, text.FontWeight), text.FontSize, foreground: null);
            double textLeft = text.TranslatePoint(default, item)!.Value.X;
            double gestureLeft = gesture.TranslatePoint(default, item)!.Value.X;

            (gestureLeft - textLeft - fullCaption.Width).Should().BeGreaterThanOrEqualTo(2,
                "the full source caption and shortcut need a visible gap");
        }
        finally
        {
            window.Close();
        }
    }
}
