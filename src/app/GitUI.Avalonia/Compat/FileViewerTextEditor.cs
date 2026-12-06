using Avalonia.Controls.Primitives;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Exposes the original file viewer's scroll extent through AvaloniaEdit's logical scrolling.
/// </summary>
internal sealed class FileViewerTextEditor : ThemeAwareTextEditor
{
    public FileViewerTextEditor()
        : base(new FileViewerTextArea())
    {
    }

    private sealed class FileViewerTextArea : TextArea, ILogicalScrollable
    {
        private (FontFamily Family, FontStyle Style, FontWeight Weight, double Size, double Scale) _sourceFont;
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
                    if (OperatingSystem.IsWindows())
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

        private double GetSourceLineHeight(double scale)
        {
            var font = (FontFamily, FontStyle, FontWeight, FontSize, scale);
            if (_sourceFont != font)
            {
                _sourceFont = font;
                double textRendererHeight = WinFormsTextMeasurer.MeasureTextRenderer(this, "_", scale).Height * scale;
                _sourceLineHeight = Math.Max(textRendererHeight, WinFormsGraphicsTextMeasurer.GetFontHeight(this, scale)) + 1;
            }

            return _sourceLineHeight;
        }
    }
}
