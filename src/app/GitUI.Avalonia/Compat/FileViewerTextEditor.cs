using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using GitUI.Editor.Diff;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Preserves the original file viewer's line layout and scroll extent in AvaloniaEdit.
/// </summary>
internal sealed class FileViewerTextEditor : ThemeAwareTextEditor
{
    private bool _markSelectedLine = true;
    private bool _trackingVerticalThumb;
    private double _wheelDelta;
    private double? _pinchStart;
    private bool _secondaryTouch;

    public FileViewerTextEditor()
        : base(new FileViewerTextArea())
    {
        Options.AllowScrollBelowDocument = true;
        AddHandler(Thumb.DragStartedEvent, (_, e) =>
        {
            _trackingVerticalThumb = e.Source is Thumb thumb && thumb.FindAncestorOfType<ScrollBar>()?.Orientation == Orientation.Vertical;
        }, handledEventsToo: true);
        AddHandler(Thumb.DragCompletedEvent, (_, _) =>
        {
            _trackingVerticalThumb = false;
            UpdateVerticalScrollBar();
        }, handledEventsToo: true);
        TextArea.GestureRecognizers.Add(new PinchGestureRecognizer());

        // The pinch recognizer captures both releases. Avalonia's pending hold still belongs to the last press.
        TextArea.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Pointer.Type == PointerType.Touch)
            {
                _secondaryTouch = !e.Pointer.IsPrimary;
            }
        }, RoutingStrategies.Tunnel);
        TextArea.Holding += (_, e) =>
        {
            if (_secondaryTouch && e.PointerType == PointerType.Touch && e.HoldingState == HoldingState.Started)
            {
                e.Handled = true;
            }
        };

        TextArea.AddHandler(PinchEvent, OnPinch);
        TextArea.AddHandler(PinchEndedEvent, (_, _) => _pinchStart = null);
        TextArea.AddHandler(PointerTouchPadGestureMagnifyEvent, OnMagnify);
    }

    internal void DontMarkSelectedLine()
    {
        // AvaloniaEdit can recreate its ordinary margin when the viewer switches between files and patches.
        _markSelectedLine = false;
        InvalidateLineNumberMargin();
    }

    internal static bool IsCurrentLine(AvaloniaEdit.TextEditor editor, int number)
        => editor is not FileViewerTextEditor { _markSelectedLine: false } && number == editor.TextArea.Caret.Line;

    internal void InvalidateLineNumberMargin()
    {
        foreach (Control margin in TextArea.LeftMargins)
        {
            if (margin is FileViewerLineNumberMargin or DiffViewerLineNumberControl)
            {
                margin.InvalidateVisual();
            }
        }
    }

    internal bool IsAtBottom
        => VerticalScrollBarVisibility == ScrollBarVisibility.Hidden
            || (TextArea.FindAncestorOfType<ScrollViewer>() is { } scroll && scroll.Offset.Y >= scroll.ScrollBarMaximum.Y);

    internal void UpdateVerticalScrollBar()
    {
        TextView view = TextArea.TextView;
        if (view.Bounds.Height <= 0 || view.DefaultLineHeight <= 0 || HorizontalScrollBarVisibility == ScrollBarVisibility.Hidden)
        {
            return;
        }

        // The original keeps its logical range even when the thumb is hidden at the top of a short file.
        double scale = WinFormsTextMeasurer.GetRenderScaling(this);
        bool visible = _trackingVerticalThumb || view.VerticalOffset > 0
            || (Document.LineCount * Math.Round(view.DefaultLineHeight * scale)) >= Math.Round(view.Bounds.Height * scale);
        VerticalScrollBarVisibility = visible ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
    }

    internal void HandleMouseWheel(PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0)
        {
            return;
        }

        // Accumulate high-resolution deltas as in ICSharpCode.TextEditor.Util.MouseWheelHandler.
        const int WheelDelta = 120;
        _wheelDelta += e.Delta.Y * WheelDelta;
        int linesPerClick = Math.Max(NativeTreeScrollAdapter.GetWheelScrollLines(), 1);
        int distance = (int)(_wheelDelta * linesPerClick / WheelDelta);
        _wheelDelta %= Math.Max(1, WheelDelta / linesPerClick);
        e.Handled = true;
        if (distance == 0)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            SetZoom(AvaloniaFontSettings.ToPoints(FontSize) + Math.Sign(distance));
        }
        else if (TextArea.FindAncestorOfType<ScrollViewer>() is { } scroll)
        {
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            double top = scroll.Offset.Y - (distance * TextArea.TextView.DefaultLineHeight);
            SetVerticalOffset(scroll, Math.Round(top * scale) / scale);
        }
    }

    internal static void SetVerticalOffset(ScrollViewer scrollViewer, double top)
    {
        // AvaloniaEdit includes the previous row at its exact bottom edge.
        scrollViewer.Offset = new Vector(scrollViewer.Offset.X, top > 0 ? Math.BitIncrement(top) : 0);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontSizeProperty || change.Property == FontFamilyProperty
            || change.Property == FontWeightProperty || change.Property == FontStyleProperty)
        {
            // With no visible line numbers there need not be a margin resize to trigger row measurement.
            TextArea.InvalidateMeasure();
            foreach (Control margin in TextArea.LeftMargins)
            {
                margin.InvalidateMeasure();
                margin.InvalidateVisual();
            }
        }
    }

    private void OnPinch(object? sender, PinchEventArgs e)
    {
        // A pinch scale is relative to the initial distance between both contacts.
        _pinchStart ??= AvaloniaFontSettings.ToPoints(FontSize);
        SetZoom(_pinchStart.Value * e.Scale);
        e.Handled = true;
    }

    private void OnMagnify(object? sender, PointerDeltaEventArgs e)
    {
        // Avalonia exposes native trackpad magnification as a relative delta.
        SetZoom(AvaloniaFontSettings.ToPoints(FontSize) * (1 + e.Delta.Y));
        e.Handled = true;
    }

    private void SetZoom(double points)
    {
        FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels((float)Math.Max(6, points));
        FontStyle = FontStyle.Normal;
        FontWeight = FontWeight.Normal;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var margins = TextArea.LeftMargins;
        if (margins.OfType<LineNumberMargin>().FirstOrDefault() is { } margin && margin is not FileViewerLineNumberMargin)
        {
            // Preserve AvaloniaEdit's line selection while using the original gutter allocation.
            int index = margins.IndexOf(margin);
            margins[index] = new FileViewerLineNumberMargin(this) { MinWidthInDigits = 1 };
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

    internal static int GetWideSpaceWidth(FontFamily family, double size, double scale)
    {
        double fontSize = GetSourceFontSize(size, scale);
        if (family == FontFamily.Default)
        {
            // The default family is an Avalonia alias. GDI cannot resolve it to the same font.
            Typeface typeface = new(family);
            double width = Math.Max(Measure("x"), Measure(" "));
            return Math.Max(1, (int)Math.Round(width, MidpointRounding.AwayFromZero));

            double Measure(string text) => new FormattedText(
                text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, fontSize, foreground: null).Width;
        }

        double letterWidth = WinFormsTextMeasurer.MeasureSize(family, FontStyle.Normal, FontWeight.Normal, fontSize, "x").Width;
        double spaceWidth = WinFormsTextMeasurer.MeasureSize(family, FontStyle.Normal, FontWeight.Normal, fontSize, " ").Width;
        return Math.Max(1, (int)Math.Round(Math.Max(letterWidth, spaceWidth)));
    }

    private sealed class FileViewerLineNumberMargin(FileViewerTextEditor editor) : LineNumberMargin
    {
        static FileViewerLineNumberMargin()
            => AffectsRender<FileViewerLineNumberMargin>(IsEffectivelyEnabledProperty);

        protected override Size MeasureOverride(Size availableSize)
        {
            base.MeasureOverride(availableSize);
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            int cellWidth = GetWideSpaceWidth(Typeface.FontFamily, EmSize, scale);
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
            (IBrush background, IBrush numberBrush, IBrush selectedBrush) = DiffBrushes.GetLineNumbers(this);
            context.FillRectangle(background, new Avalonia.Rect(Bounds.Size));
            foreach (VisualLine line in view.VisualLines)
            {
                int lineNumber = line.FirstDocumentLine.LineNumber;
                bool current = IsCurrentLine(editor, lineNumber);
                Typeface typeface = current ? new Typeface(Typeface.FontFamily, Typeface.Style, FontWeight.Bold) : Typeface;
                FormattedText number = new(lineNumber.ToString(CultureInfo.CurrentCulture),
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, EmSize, current ? selectedBrush : numberBrush);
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
            : base(new FileViewerTextView())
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
                double scale = WinFormsTextMeasurer.GetRenderScaling(this);
                double pageHeight = Math.Round(view.Viewport.Height * scale);
                double lineHeight = Math.Round(TextView.DefaultLineHeight * scale);
                if (!Options.AllowScrollBelowDocument || pageHeight <= 0 || lineHeight <= 0)
                {
                    return view.Extent;
                }

                // MaxVScrollValue includes two thirds of a page in addition to the unfolded rows.
                // The native maximum is inclusive, so the last device pixel is reachable as well.
                int visibleLineCount = 1 + (int)(pageHeight / lineHeight);
                double extra = ((visibleLineCount * 2 / 3) * lineHeight) + 1;
                if (view.Extent.Width > view.Viewport.Width
                    && this.FindAncestorOfType<ScrollViewer>()?.HorizontalScrollBarVisibility == ScrollBarVisibility.Hidden)
                {
                    // With the text area docked over both bars the original still subtracts the
                    // horizontal bar from LargeChange, while VisibleLineCount uses the full height.
                    const double HorizontalScrollBarHeight = 17;
                    extra += Math.Round(HorizontalScrollBarHeight * scale);
                }

                return view.Extent.WithHeight(TextView.DocumentHeight + (extra / scale));
            }
        }

        Size ILogicalScrollable.ScrollSize
            => ((ILogicalScrollable)TextView).ScrollSize.WithHeight(TextView.DefaultLineHeight);

        Size ILogicalScrollable.PageScrollSize
            => ((ILogicalScrollable)TextView).PageScrollSize.WithHeight(((IScrollable)TextView).Viewport.Height);

        protected override Size MeasureOverride(Size availableSize)
        {
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            double sourceLineHeight = GetSourceLineHeight(scale) / scale;
            double lineHeight = TextView.DefaultLineHeight;
            if (Math.Abs(sourceLineHeight - lineHeight) > LineHeightPrecision)
            {
                // Use the source editor's device-pixel spacing for both the visual rows and scroll extent.
                Options.LineHeightFactor *= sourceLineHeight / lineHeight;
                foreach (Control margin in LeftMargins)
                {
                    margin.InvalidateMeasure();
                }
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

    private sealed class FileViewerTextView : TextView
    {
        protected override Type StyleKeyOverride => typeof(TextView);

        protected override Size ArrangeOverride(Size finalSize)
        {
            // AvaloniaEdit limits blank space to the document's own height on short documents.
            // Arrange the text layers within that extent while retaining the real viewport for scrolling.
            double remaining = ((IScrollable)this).Extent.Height - VerticalOffset;
            if (Options.AllowScrollBelowDocument && VerticalOffset > 0 && remaining < finalSize.Height)
            {
                base.ArrangeOverride(finalSize.WithHeight(Math.Max(0, remaining)));
                return finalSize;
            }

            return base.ArrangeOverride(finalSize);
        }
    }
}
