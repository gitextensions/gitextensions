using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI.Compat;
using SkiaSharp;

namespace GitExtensionsTests;

[TestFixture]
public sealed class StandardTextBoxInteractionTests
{
    [AvaloniaTest]
    [TestCase(1.0, false)]
    [TestCase(1.25, true)]
    [TestCase(1.5, true)]
    public void Single_line_edit_should_keep_its_client_fill_and_physical_rim_through_pointer_and_keyboard_focus(double scale, bool dark)
    {
        TextBox text = new() { Margin = new Thickness(8), Height = 28, Text = "main" };
        Button other = new() { Content = "Other" };
        Window window = new()
        {
            Width = 240,
            Height = 96,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Content = new StackPanel { Children = { text, other } },
        };
        try
        {
            window.SetRenderScaling(scale);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            other.Focus().Should().BeTrue();
            Point outside = new(2, 2);
            Point inside = text.TranslatePoint(new Point(24, 12), window)!.Value;
            Color fill = text.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
            SKColor client = new(fill.R, fill.G, fill.B);
            SKColor rim = new(0xEC, 0xEC, 0xEC);
            SKColor normal = new(0xFE, 0xFE, 0xFE);
            SKColor hover = new(0xFA, 0xFA, 0xFA);
            SKColor neutral = new(0x83, 0x83, 0x83);
            SKColor accent = new(0x00, 0x67, 0xC0);
            window.MouseMove(outside);
            CheckFrame("idle", normal, focused: false);
            window.MouseMove(inside);
            text.IsPointerOver.Should().BeTrue();
            CheckFrame("hover", hover, focused: false);
            window.MouseDown(inside, MouseButton.Left);
            try
            {
                CheckFrame("press", SKColors.White, focused: true);
            }
            finally
            {
                window.MouseUp(inside, MouseButton.Left);
            }

            window.MouseMove(outside);
            text.IsPointerOver.Should().BeFalse();
            CheckFrame("pointer focus after leave", SKColors.White, focused: true);
            text.SelectAll();
            text.SelectedText.Should().Be("main");
            text.SelectionBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse("#0078D7"));
            text.SelectionForegroundBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Colors.White);
            other.Focus().Should().BeTrue();
            CheckFrame("blur", normal, focused: false);
            text.SelectedText.Should().Be("main");
            text.Focus(NavigationMethod.Tab).Should().BeTrue();
            CheckFrame("keyboard focus", SKColors.White, focused: true);

            void CheckFrame(string state, SKColor inner, bool focused)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                text.IsFocused.Should().Be(focused, state);
                using WriteableBitmap frame = window.CaptureRenderedFrame()
                    ?? throw new InvalidOperationException("The single-line edit did not render.");
                using MemoryStream stream = new();
                frame.Save(stream, PngBitmapEncoderOptions.Default);
                stream.Position = 0;
                using SKBitmap pixels = SKBitmap.Decode(stream)
                    ?? throw new InvalidOperationException("The edit frame could not be decoded.");
                PixelPoint top = PixelPoint.FromPoint(text.TranslatePoint(default, window)!.Value, scale);
                int width = (int)Math.Round(text.Bounds.Width * scale);
                int height = (int)Math.Round(text.Bounds.Height * scale);
                int x = top.X + (width / 2);
                int y = top.Y + (height / 2);
                int bottom = top.Y + height - 1;
                pixels.GetPixel(x, top.Y).Should().Be(rim, state);
                pixels.GetPixel(x, top.Y + 1).Should().Be(inner, state);
                pixels.GetPixel(top.X, y).Should().Be(rim, state);
                pixels.GetPixel(top.X + 1, y).Should().Be(inner, state);
                pixels.GetPixel(x, y).Should().Be(client, state);
                pixels.GetPixel(x, bottom).Should().Be(focused ? accent : neutral, state);
                pixels.GetPixel(x, bottom - 1).Should().Be(focused ? accent : inner, state);
                pixels.GetPixel(x, bottom - 2).Should().Be(client, state);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Embedded_specialized_and_inactive_edits_should_keep_their_own_frames()
    {
        TextBox edit = new();
        StackPanel panel = new()
        {
            Children =
            {
                new ComboBox { IsEditable = true },
                new NumericUpDown(),
                new TextBox { AcceptsReturn = true, IsReadOnly = true },
                new TextBox { BorderThickness = default },
                new TextBox { Classes = { "gitextensions-native-edit" } },
                new TextBox { IsReadOnly = true },
                edit,
            },
        };
        Window window = new() { Content = panel, Width = 240, Height = 260 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            NativeSingleLineEditChrome frame = panel.GetVisualDescendants().OfType<NativeSingleLineEditChrome>().Should().ContainSingle().Which;
            frame.FindAncestorOfType<TextBox>().Should().BeSameAs(edit);
            frame.IsHitTestVisible.Should().BeFalse();
            edit.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            panel.GetVisualDescendants().OfType<NativeSingleLineEditChrome>().Should().BeEmpty();
            edit.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            panel.GetVisualDescendants().OfType<NativeSingleLineEditChrome>().Should().ContainSingle();
        }
        finally
        {
            window.Close();
        }
    }
}
