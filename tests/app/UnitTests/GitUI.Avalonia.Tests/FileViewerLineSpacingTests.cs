using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using GitUI.Compat;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FileViewerLineSpacingTests
{
    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void FileViewer_should_use_source_line_spacing_for_the_body_and_margin(double scale)
    {
        FileViewerTextEditor editor = new()
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 40.0 / 3,
            Text = "alpha\nbeta\ngamma",
            ShowLineNumbers = true,
        };
        Window window = new() { Content = editor, Width = 360, Height = 180 };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            window.UpdateLayout();
            TextView view = editor.TextArea.TextView;
            double roundedSize = Math.Round(editor.FontSize * scale);
            double textHeight = WinFormsTextMeasurer.MeasureSize(
                editor.FontFamily, FontStyle.Normal, FontWeight.Normal, roundedSize, "_", useTextRendererPadding: true).Height;
            int graphicsHeight = WinFormsGraphicsTextMeasurer.GetFontHeight(editor.FontFamily, FontStyle.Normal, FontWeight.Normal, roundedSize);
            double expected = Math.Max(textHeight, graphicsHeight) + 1;

            (view.DefaultLineHeight * scale).Should().BeApproximately(expected, 0.00001);
            double rowSpan = view.GetVisualTopByDocumentLine(3) - view.GetVisualTopByDocumentLine(1);
            (rowSpan * scale).Should().BeApproximately(expected * 2, 0.00001);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(1.0, 3, false)]
    [TestCase(1.25, 10, false)]
    [TestCase(1.5, 101, false)]
    [TestCase(1.0, 3, true)]
    [TestCase(1.25, 10, true)]
    [TestCase(1.5, 101, true)]
    public void FileViewer_should_size_the_source_number_gutter_and_preserve_line_selection(double scale, int lineCount, bool bundled)
    {
        FileViewerTextEditor editor = new()
        {
            FontFamily = bundled ? AvaloniaFontSettings.MonoFamily : new FontFamily("Consolas"),
            FontSize = 40.0 / 3,
            Text = string.Join('\n', Enumerable.Repeat("select this line", lineCount)),
            ShowLineNumbers = true,
        };
        Window window = new() { Content = editor, Width = 360, Height = 180 };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            window.UpdateLayout();
            LineNumberMargin margin = editor.TextArea.LeftMargins.OfType<LineNumberMargin>().Single();
            double roundedSize = Math.Round(editor.FontSize * scale);
            double letterWidth = WinFormsTextMeasurer.MeasureSize(editor.FontFamily, FontStyle.Normal, FontWeight.Normal, roundedSize, "x").Width;
            double spaceWidth = WinFormsTextMeasurer.MeasureSize(editor.FontFamily, FontStyle.Normal, FontWeight.Normal, roundedSize, " ").Width;
            int cellWidth = (int)Math.Round(Math.Max(letterWidth, spaceWidth));
            int expectedWidth = (cellWidth * ((2 * lineCount.ToString(CultureInfo.InvariantCulture).Length) + 1)) / 2;

            (margin.Bounds.Width * scale).Should().BeApproximately(expectedWidth, 0.00001);
            editor.TextArea.LeftMargins.Should().NotContain(control => DottedLineMargin.IsDottedLineMargin(control));
            Point row = margin.TranslatePoint(new Point(2, 5), window)!.Value;
            window.MouseDown(row, MouseButton.Left);
            window.MouseUp(row, MouseButton.Left);
            editor.TextArea.Selection.IsEmpty.Should().BeFalse();

            editor.ShowLineNumbers = false;
            window.UpdateLayout();
            editor.TextArea.LeftMargins.OfType<LineNumberMargin>().Should().BeEmpty();
            editor.ShowLineNumbers = true;
            window.UpdateLayout();
            editor.TextArea.LeftMargins.OfType<LineNumberMargin>().Should().ContainSingle();
        }
        finally
        {
            window.Close();
        }
    }
}
