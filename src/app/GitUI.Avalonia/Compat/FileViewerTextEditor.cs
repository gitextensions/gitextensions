using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using GitExtensions.Platform;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Preserves the original file viewer's line layout and scroll extent in AvaloniaEdit.
/// </summary>
internal sealed class FileViewerTextEditor : ThemeAwareTextEditor
{
    public FileViewerTextEditor()
        : base(new FileViewerTextArea())
    {
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var margins = TextArea.LeftMargins;
        if (margins.OfType<LineNumberMargin>().FirstOrDefault() is { } margin && margin is not FileViewerLineNumberMargin)
        {
            // Preserve AvaloniaEdit's line selection while using the original gutter allocation.
            int index = margins.IndexOf(margin);
            FileViewerLineNumberMargin sourceMargin = new() { MinWidthInDigits = 1 };
            sourceMargin.Bind(TextBlock.ForegroundProperty, this.GetObservable(LineNumbersForegroundProperty));
            margins[index] = sourceMargin;
            if (index + 1 < margins.Count && DottedLineMargin.IsDottedLineMargin(margins[index + 1]))
            {
                margins.RemoveAt(index + 1);
            }
        }

        return base.MeasureOverride(availableSize);
    }

    // ICSharpCode.TextEditor.FontContainer rounds its base font to device pixels before measuring.
    private static double GetSourceFontSize(double fontSize, double scale)
        => Math.Max(1, Math.Round(fontSize * scale));

    private sealed class FileViewerLineNumberMargin : LineNumberMargin
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            base.MeasureOverride(availableSize);
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            double fontSize = GetSourceFontSize(EmSize, scale);
            double letterWidth = WinFormsTextMeasurer.MeasureSize(Typeface.FontFamily, FontStyle.Normal, FontWeight.Normal, fontSize, "x").Width;
            double spaceWidth = WinFormsTextMeasurer.MeasureSize(Typeface.FontFamily, FontStyle.Normal, FontWeight.Normal, fontSize, " ").Width;
            int cellWidth = Math.Max(1, (int)Math.Round(Math.Max(letterWidth, spaceWidth)));
            int width = (cellWidth * ((2 * MaxLineNumberLength) + 1)) / 2;
            return new Size(width / scale, 0);
        }

        public override void Render(DrawingContext context)
        {
            if (TextView is not { VisualLinesValid: true } view)
            {
                return;
            }

            // The whole gutter selects a line, including the space outside the number's ink.
            context.FillRectangle(Brushes.Transparent, new Avalonia.Rect(Bounds.Size));
            IBrush? foreground = GetValue(TextBlock.ForegroundProperty);
            foreach (VisualLine line in view.VisualLines)
            {
                FormattedText number = new(line.FirstDocumentLine.LineNumber.ToString(CultureInfo.CurrentCulture),
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface, EmSize, foreground);
                double y = line.GetTextLineVisualYPosition(line.TextLines[0], VisualYPosition.TextTop) - view.VerticalOffset;
                context.DrawText(number, new Avalonia.Point(0, y));
            }
        }
    }

    private sealed class FileViewerTextArea : TextArea, ILogicalScrollable
    {
        private const double LineHeightPrecision = 0.000001;

        private (FontFamily Family, double Size) _sourceFont;
        private double _sourceLineHeight;

        private event EventHandler? ScrollInvalidated;

        public FileViewerTextArea()
        {
            // The presenter reads the extent from the event sender, so forward invalidations
            // from AvaloniaEdit's TextView through this TextArea as well as exposing the extent.
            ((ILogicalScrollable)TextView).ScrollInvalidated += (_, e) => ScrollInvalidated?.Invoke(this, e);
        }

        event EventHandler? ILogicalScrollable.ScrollInvalidated
        {
            add => ScrollInvalidated += value;
            remove => ScrollInvalidated -= value;
        }

        protected override Type StyleKeyOverride => typeof(TextArea);

        Size IScrollable.Extent
        {
            get
            {
                IScrollable view = TextView;
                double lineHeight = TextView.DefaultLineHeight;
                double viewportHeight = view.Viewport.Height;
                if (!Options.AllowScrollBelowDocument || lineHeight <= 0 || viewportHeight <= 0)
                {
                    return view.Extent;
                }

                // DocumentHeight excludes folded lines. The WinForms TextArea adds two-thirds
                // of its visible line count to the document before the scrollbar subtracts a page.
                double height = TextView.DocumentHeight;
                if (height > viewportHeight)
                {
                    double pageHeight = viewportHeight;
                    double pageLineHeight = lineHeight;
                    double inclusiveMaximum = 0;
                    if (AppPlatform.IsWindows)
                    {
                        // The native scrollbar maximum is inclusive and measured in device pixels.
                        double scale = WinFormsTextMeasurer.GetRenderScaling(this);
                        pageHeight = Math.Round(viewportHeight * scale);
                        pageLineHeight = GetSourceLineHeight(scale);
                        inclusiveMaximum = 1;
                    }

                    int visibleLines = 1 + (int)(pageHeight / pageLineHeight);
                    double retainedLines = ((pageHeight - inclusiveMaximum) / pageLineHeight) - (visibleLines * 2 / 3);

                    // WinForms draws its first visible line from the top of the viewport.
                    height += viewportHeight - (Math.Ceiling(retainedLines) * lineHeight);
                }

                return view.Extent.WithHeight(Math.Min(view.Extent.Height, height));
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            double sourceLineHeight = GetSourceLineHeight(scale) / scale;
            double lineHeight = TextView.DefaultLineHeight;
            if (Math.Abs(sourceLineHeight - lineHeight) > LineHeightPrecision)
            {
                // Use the source editor's device-pixel spacing for both the visual rows and scroll extent.
                Options.LineHeightFactor *= sourceLineHeight / lineHeight;
            }

            return base.MeasureOverride(availableSize);
        }

        private double GetSourceLineHeight(double scale)
        {
            double fontSize = GetSourceFontSize(FontSize, scale);
            var font = (FontFamily, fontSize);
            if (_sourceFont != font)
            {
                _sourceFont = font;
                double textRendererHeight = WinFormsTextMeasurer.MeasureSize(
                    FontFamily, FontStyle.Normal, FontWeight.Normal, fontSize, "_", useTextRendererPadding: true).Height;
                int graphicsHeight = WinFormsGraphicsTextMeasurer.GetFontHeight(FontFamily, FontStyle.Normal, FontWeight.Normal, fontSize);
                _sourceLineHeight = Math.Max(textRendererHeight, graphicsHeight) + 1;
            }

            return _sourceLineHeight;
        }
    }
}
